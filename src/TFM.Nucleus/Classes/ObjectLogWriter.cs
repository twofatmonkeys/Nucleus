using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using TFM.Nucleus.Data;

namespace TFM.Nucleus
{
    /// <summary>
    /// The object log: entries built on the caller's thread are queued, and one background loop
    /// writes them in batches through the manager. Enqueueing never waits, a full queue sheds new
    /// entries, and no failure of the log reaches the operation that made the change.
    /// </summary>
    internal sealed class ObjectLogWriter : IObjectLog, IObjectLogSink, IDisposable, IAsyncDisposable
    {
        internal const int Capacity = 10_000;
        internal const int BatchSize = 500;
        private const int WriteAttempts = 3;
        private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan WarningInterval = TimeSpan.FromMinutes(1);

        private readonly bool _switchedOn;
        private readonly Func<IUserProvider?> _users;
        private readonly string? _appName;
        private readonly string? _appVersion;
        private readonly ILogger? _logger;
        private readonly Channel<ObjectLogDraft> _queue =
            Channel.CreateBounded<ObjectLogDraft>(new BoundedChannelOptions(Capacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        private readonly CancellationTokenSource _stopping = new();
        private IObjectDataManager? _manager;
        private Task? _loop;
        private int _started;
        private int _disposed;
        private int _unavailable;
        private long _enqueued;
        private long _processed;
        private long _dropped;
        private TaskCompletionSource _progress = NewSignal();
        private long _lastDropWarning;
        private long _lastFailureWarning;
        private int _userWarned;

        public ObjectLogWriter(NucleusOptions options, Func<IUserProvider?> users, ILogger? logger)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(users);
            _switchedOn = options.EnableObjectLog;
            _users = users;
            _appName = options.AppName;
            _appVersion = options.AppVersion;
            _logger = logger;
        }

        /// <inheritdoc cref="IObjectLog.IsEnabled"/>
        public bool IsEnabled =>
            _switchedOn && _manager != null && Volatile.Read(ref _disposed) == 0 && Volatile.Read(ref _unavailable) == 0;

        Type IObjectLogSink.EntryType => typeof(NucleusObjectLogging);

        /// <summary>How many entries a full queue has dropped.</summary>
        internal long Dropped => Interlocked.Read(ref _dropped);

        /// <inheritdoc cref="IObjectLogSink.Attach"/>
        public void Attach(IObjectDataManager manager)
        {
            ArgumentNullException.ThrowIfNull(manager);
            Interlocked.CompareExchange(ref _manager, manager, null);
        }

        void IObjectLogSink.StoreUnavailable(string reason)
        {
            if (Interlocked.Exchange(ref _unavailable, 1) == 0)
                _logger?.LogWarning("The object log is off: {reason}", reason);
        }

        #region Capture

        IReadOnlyList<IObjectLogEntry>? IObjectLogSink.CaptureSave(IEnumerable<ICoreObject?> roots) =>
            Capture((roots, _logger), static (entries, s) => ObjectLogCapture.AddSave(entries, s.roots, s._logger));

        IReadOnlyList<IObjectLogEntry>? IObjectLogSink.CaptureDeleted(IReadOnlyList<ICoreObject> objects) =>
            Capture((objects, _logger), static (entries, s) => ObjectLogCapture.AddDeleted(entries, s.objects, s._logger));

        IReadOnlyList<IObjectLogEntry>? IObjectLogSink.CaptureDeleted(IObjectSchema schema, IReadOnlyList<Guid> ids, int affected) =>
            Capture((schema, ids, affected), static (entries, s) => ObjectLogCapture.AddDeleted(entries, s.schema, s.ids, s.affected));

        /// <summary>
        /// Builds the entries, then stamps them with who and when, so an operation that logs
        /// nothing never asks who is signed in. Never throws: the change has committed, and
        /// failing to describe it must not fail the operation.
        /// </summary>
        private List<ObjectLogDraft>? Capture<TState>(TState state, Action<List<ObjectLogDraft>, TState> build)
        {
            if (!IsEnabled)
                return null;
            try
            {
                List<ObjectLogDraft> entries = [];
                build(entries, state);
                if (entries.Count == 0)
                    return null;
                ObjectLogCapture.Apply(entries, Stamp());
                return entries;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Unable to build object log entries. {error}", ex.Message);
                return null;
            }
        }

        /// <summary>Who is making the change, read now, on the caller's thread. A failing user provider gives no user.</summary>
        private ObjectLogStamp Stamp()
        {
            IUser? user = null;
            string? ipAddress = null;
            try
            {
                user = _users()?.Get();
                ipAddress = user?.IpAddress;
            }
            catch (Exception ex)
            {
                if (Interlocked.Exchange(ref _userWarned, 1) == 0)
                    _logger?.LogWarning(ex, "The user provider failed, so object log entries are written without a user. {error}", ex.Message);
            }
            return new ObjectLogStamp(DateTimeOffset.Now, user?.ID, user?.DisplayName, ipAddress, _appName, _appVersion);
        }

        #endregion

        #region Queue

        void IObjectLogSink.Enqueue(IReadOnlyList<IObjectLogEntry>? entries)
        {
            if (entries is not { Count: > 0 } || Volatile.Read(ref _disposed) != 0)
                return;
            foreach (var entry in entries)
                if (entry is ObjectLogDraft draft)
                    Enqueue(draft);
            EnsureLoop();
        }

        private void Enqueue(ObjectLogDraft entry)
        {
            if (_queue.Writer.TryWrite(entry))
                Interlocked.Increment(ref _enqueued);
            else
                ShedOne();
        }

        /// <inheritdoc/>
        public void Write(string entry, params ICoreObject?[] links)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (!IsEnabled)
                return;
            try
            {
                List<ObjectLogDraft> note = [ObjectLogCapture.Note(entry, links ?? [])];
                ObjectLogCapture.Apply(note, Stamp());
                Enqueue(note[0]);
                EnsureLoop();
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Unable to write an object log note. {error}", ex.Message);
            }
        }

        private void ShedOne()
        {
            var dropped = Interlocked.Increment(ref _dropped);
            if (TimeToWarn(ref _lastDropWarning))
                _logger?.LogWarning("The object log queue is full ({capacity} entries), so new entries are dropped: {dropped} so far. The database is slower than the changes being logged, or unavailable.",
                    Capacity, dropped);
        }

        private void EnsureLoop()
        {
            if (Interlocked.CompareExchange(ref _started, 1, 0) == 0)
                _loop = Task.Run(RunAsync);
        }

        private async Task RunAsync()
        {
            var reader = _queue.Reader;
            List<ObjectLogDraft> batch = new(BatchSize);
            try
            {
                while (await reader.WaitToReadAsync().ConfigureAwait(false))
                {
                    while (batch.Count < BatchSize && reader.TryRead(out var entry))
                        batch.Add(entry);
                    if (batch.Count == 0)
                        continue;
                    await WriteBatchAsync(batch).ConfigureAwait(false);
                    Interlocked.Add(ref _processed, batch.Count);
                    batch.Clear();
                    SignalProgress();
                }
            }
            catch (Exception ex)
            {
                // Only a fault in the loop itself gets here; a failed write is handled below.
                _logger?.LogError(ex, "The object log writer stopped. {error}", ex.Message);
            }
            finally
            {
                // Whatever could not be written counts as handled, so no flush waits for it forever.
                Interlocked.Exchange(ref _processed, Interlocked.Read(ref _enqueued));
                SignalProgress();
            }
        }

        /// <summary>
        /// Writes a batch in one save. A failure worth repeating (<see cref="DatabaseException.IsTransient"/>)
        /// is tried again after a pause, up to <see cref="WriteAttempts"/> times; any other failure
        /// drops the batch with an error, at most one a minute.
        /// </summary>
        private async Task WriteBatchAsync(List<ObjectLogDraft> batch)
        {
            if (Volatile.Read(ref _unavailable) != 0 || _manager is not { } manager)
                return;
            // Built here, on the writer's thread, not by the save that made the change.
            List<NucleusObjectLogging> entities = new(batch.Count);
            foreach (var draft in batch)
                entities.Add(draft.ToEntity());
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    // A failed save leaves its objects unsaved, so another attempt writes the same entities.
                    await manager.SaveAsync<NucleusObjectLogging>(entities, _stopping.Token).ConfigureAwait(false);
                    return;
                }
                catch (DatabaseException ex) when (ex.IsTransient && attempt < WriteAttempts && !_stopping.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt * attempt), _stopping.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        WriteFailed(batch.Count, ex);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    WriteFailed(batch.Count, ex);
                    return;
                }
            }
        }

        private void WriteFailed(int count, Exception ex)
        {
            if (TimeToWarn(ref _lastFailureWarning))
                _logger?.LogError(ex, "Unable to write {count} object log entries; they are dropped. {error}", count, ex.Message);
        }

        /// <summary>True at most once per <see cref="WarningInterval"/> for a given warning, so a lasting fault is reported, not repeated.</summary>
        private static bool TimeToWarn(ref long lastWarned)
        {
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref lastWarned);
            return (last == 0 || now - last >= WarningInterval.TotalMilliseconds)
                && Interlocked.CompareExchange(ref lastWarned, now, last) == last;
        }

        /// <inheritdoc/>
        public async Task FlushAsync(CancellationToken cancellationToken = default)
        {
            var target = Interlocked.Read(ref _enqueued);
            while (Interlocked.Read(ref _processed) < target)
            {
                var signal = Volatile.Read(ref _progress).Task;
                if (Interlocked.Read(ref _processed) >= target)
                    break;
                await signal.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        private void SignalProgress() => Interlocked.Exchange(ref _progress, NewSignal()).TrySetResult();

        private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        #endregion

        /// <inheritdoc/>
        public async Task<IReadOnlyList<NucleusObjectLogging>> LoadHistoryAsync(ICoreObject obj, int pageIndex = 0, int pageSize = 50,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(obj);
            ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
            var manager = _manager ?? throw new InvalidOperationException("The object log is not attached to a data manager.");
            if (obj.IsNew || Volatile.Read(ref _unavailable) != 0)
                return [];
            var id = obj.ID;
            // Matched by ID alone: an ID is never reused, and a link names the type the holder
            // declared, which can be a base of the object's own.
            HashSet<Guid> entryIds = [];
            await foreach (var row in manager.Rows<NucleusObjectLogLink>(link => link.LinkedObjectID == id)
                .Select(link => link.Parent)
                .StreamAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                var entryId = row.Get<Guid>(nameof(NucleusObjectLogLink.Parent));
                if (entryId != Guid.Empty)
                    entryIds.Add(entryId);
            }
            if (entryIds.Count == 0)
                return [];
            List<Guid> ids = [.. entryIds];
            return await manager.Get<NucleusObjectLogging>()
                .Where(entry => ids.Contains(entry.ID))
                .OrderByDescending(entry => entry.EntryTime)
                .Skip(pageIndex * pageSize)
                .Take(pageSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        /// <summary>Stops taking entries and writes what is queued, waiting at most <see cref="DrainTimeout"/>.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _queue.Writer.TryComplete();
            if (_loop is { } loop && !loop.Wait(DrainTimeout))
                _stopping.Cancel();
        }

        /// <inheritdoc cref="Dispose"/>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _queue.Writer.TryComplete();
            if (_loop is { } loop)
            {
                try
                {
                    await loop.WaitAsync(DrainTimeout).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    _stopping.Cancel();
                }
            }
        }

        public override string ToString() =>
            $"Object log: {(IsEnabled ? "on" : "off")}, {Interlocked.Read(ref _enqueued) - Interlocked.Read(ref _processed)} queued, {Interlocked.Read(ref _dropped)} dropped";
    }
}
