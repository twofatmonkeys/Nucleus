using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using TFM.Nucleus.Abstractions.Interfaces;

namespace TFM.Nucleus.Tests
{
    /// <summary>An order whose lines each point at a target: references below a single root.</summary>
    public class LbOrder : CoreObject<LbOrder>
    {
        [DatabaseColumn] public string? Name { get => GetValue<string>(); set => SetValue(value); }

        public NucleusChildCollection<LbLine, LbOrder> Lines => GetChildCollection<LbLine, LbOrder>();
    }

    public class LbLine : CoreChildObject<LbLine, LbOrder>
    {
        [LinkedObject]
        [DatabaseColumn]
        public CmLinkTarget? Target { get => GetValue<CmLinkTarget>(); set => SetValue(value); }
    }

    /// <summary>
    /// What a reference holds and how its first read is served: <c>GetLinkedID</c> reads the ID
    /// without loading; the rows of one load read a reference together, in one batch, sharing one
    /// instance per ID; <see cref="NucleusOptions.LazyLinkReads"/> reports a lazy read on several
    /// rows; and <c>LoadLinkAsync</c> loads on the asynchronous path. No database.
    /// </summary>
    public class LinkedObjectBatchTests
    {
        /// <summary>A stack's loader: counts one-at-a-time and batched reads, and answers from a fixed set of targets.</summary>
        private sealed class StackLoader(LinkReadGuard? guard = null, bool fromMemory = false) : ILinkedObjectLoader, ILinkReadGuarded
        {
            private int _single;
            private int _batched;
            public Dictionary<Guid, CmLinkTarget> Targets { get; } = [];
            public int Single => Volatile.Read(ref _single);
            public int Batched => Volatile.Read(ref _batched);
            public List<IReadOnlyCollection<Guid>> Batches { get; } = [];

            public LinkReadGuard? LinkReads => guard;

            public bool AnswersFromMemory(Type type) => fromMemory;

            public ICoreObject? LoadLinkedObject(Type type, Guid id)
            {
                Interlocked.Increment(ref _single);
                return Targets.TryGetValue(id, out var target) ? target : null;
            }

            public IReadOnlyDictionary<Guid, ICoreObject> LoadLinkedObjects(Type type, IReadOnlyCollection<Guid> ids)
            {
                Interlocked.Increment(ref _batched);
                lock (Batches)
                    Batches.Add([.. ids]);
                var found = new Dictionary<Guid, ICoreObject>();
                foreach (var id in ids)
                    if (Targets.TryGetValue(id, out var target))
                        found[id] = target;
                return found;
            }

            public Task<IReadOnlyDictionary<Guid, ICoreObject>> LoadLinkedObjectsAsync(Type type, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
                Task.FromResult(LoadLinkedObjects(type, ids));

            public CmLinkTarget Add(Guid id)
            {
                var target = ObjectSchema<CmLinkTarget>.BuildObjectViaReflection(new Dictionary<string, object?> { ["ID"] = id, ["Name"] = "target" });
                Targets[id] = target;
                return target;
            }
        }

        private sealed class ListLogger : ILogger
        {
            public List<(LogLevel Level, string Message)> Entries { get; } = [];
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                Entries.Add((logLevel, formatter(state, exception)));
        }

        /// <summary>A source as a load leaves it: stored, with its link held as an ID (or nothing).</summary>
        private static CmLinkSource Stored(Guid? targetId) =>
            ObjectSchema<CmLinkSource>.BuildObjectViaReflection(
                new Dictionary<string, object?> { ["ID"] = Guid.NewGuid(), ["Name"] = "source", ["Target"] = targetId });

        /// <summary>The rows of one load, bound to the loader a load binds them to.</summary>
        private static List<CmLinkSource> Load(ILinkedObjectLoader stack, params Guid?[] targetIds)
        {
            var rows = targetIds.Select(Stored).ToList();
            var loader = LinkLoadBatch.For(stack, ObjectSchema.Get<CmLinkSource>(), rows.Count, linkedResults: false)!;
            (loader as LinkLoadBatch)?.SetRows(rows);
            foreach (var row in rows)
                ((ICoreObject)row).BindLinkedObjectLoader(loader);
            return rows;
        }

        // ---- GetLinkedID ---------------------------------------------------------------------------

        [Fact]
        public void GetLinkedID_ReadsTheStoredID_WithoutLoading()
        {
            var id = Guid.NewGuid();
            var stack = new StackLoader();
            var source = Load(stack, id)[0];

            Assert.Equal(id, source.GetLinkedID(nameof(CmLinkSource.Target)));
            Assert.Equal(id, source.GetLinkedID(s => s.Target));
            Assert.Equal(0, stack.Single + stack.Batched);
        }

        [Fact]
        public void GetLinkedID_ReadsTheEntitysID_OnceLoaded_OrAssigned()
        {
            var stack = new StackLoader();
            var id = Guid.NewGuid();
            stack.Add(id);
            var source = Load(stack, id)[0];
            Assert.NotNull(source.Target);

            Assert.Equal(id, source.GetLinkedID(s => s.Target));

            var other = new CmLinkTarget();
            source.Target = other;
            Assert.Equal(other.ID, source.GetLinkedID(s => s.Target));
            source.Target = null;
            Assert.Null(source.GetLinkedID(s => s.Target));
        }

        [Fact]
        public void GetRequiredLinkedID_ReadsTheHeldID_OrTheEntitysID_AndThrowsOnNothing()
        {
            var id = Guid.NewGuid();
            var stack = new StackLoader();
            var source = Load(stack, id)[0];

            Assert.Equal(id, source.GetRequiredLinkedID(s => s.Target));
            Assert.Equal(id, source.GetRequiredLinkedID(nameof(CmLinkSource.Target)));
            Assert.Equal(0, stack.Single + stack.Batched);

            var other = new CmLinkTarget();
            source.Target = other;
            Assert.Equal(other.ID, source.GetRequiredLinkedID(s => s.Target));

            source.Target = null;
            var ex = Assert.Throws<InvalidOperationException>(() => source.GetRequiredLinkedID(s => s.Target));
            Assert.Contains("CmLinkSource.Target", ex.Message);
            Assert.Throws<ArgumentException>(() => source.GetRequiredLinkedID("NotAReference"));
        }

        [Fact]
        public void GetLinkedID_IsNull_ForNothingHeld_OrAnEmptyID()
        {
            Assert.Null(Stored(null).GetLinkedID(s => s.Target));
            Assert.Null(Stored(Guid.Empty).GetLinkedID(s => s.Target));
            Assert.Null(new CmLinkSource().GetLinkedID(s => s.Target));
        }

        [Fact]
        public void GetLinkedID_OfAPropertyThatIsNotAReference_Throws()
        {
            var ex = Assert.Throws<ArgumentException>(() => Stored(null).GetLinkedID(nameof(CmLinkSource.Name)));

            Assert.Contains("CmLinkSource.Name", ex.Message);
        }

        // ---- The batch -----------------------------------------------------------------------------

        [Fact]
        public void TheFirstRead_OnOneRow_ReadsEveryRowsReference_InOneBatch()
        {
            var stack = new StackLoader();
            Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid();
            stack.Add(a);
            stack.Add(b);
            stack.Add(c);
            var rows = Load(stack, a, b, a, c, null);

            Assert.Equal(a, rows[0].Target!.ID);
            var targets = rows.Select(r => r.Target).ToList();

            Assert.Equal(1, stack.Batched);
            Assert.Equal(0, stack.Single);
            Assert.Equal(new[] { a, b, c }.Order(), stack.Batches[0].Order());
            Assert.Same(targets[0], targets[2]);
            Assert.Null(targets[4]);
        }

        [Fact]
        public void RowsHoldingTheSameID_ShareOneInstance()
        {
            var stack = new StackLoader();
            var id = Guid.NewGuid();
            stack.Add(id);
            var rows = Load(stack, id, id, id);

            Assert.Same(rows[0].Target, rows[1].Target);
            Assert.Same(rows[1].Target, rows[2].Target);
        }

        [Fact]
        public void ALoadOfOneRow_ReadsTheReferenceOnItsOwn()
        {
            var stack = new StackLoader();
            var id = Guid.NewGuid();
            stack.Add(id);
            var rows = Load(stack, id);

            Assert.NotNull(rows[0].Target);
            Assert.Equal(1, stack.Single);
            Assert.Equal(0, stack.Batched);
        }

        [Fact]
        public void AReferenceOnlyOneRowHolds_IsReadOnItsOwn()
        {
            var stack = new StackLoader();
            var id = Guid.NewGuid();
            stack.Add(id);
            var rows = Load(stack, id, null, null);

            Assert.NotNull(rows[0].Target);
            Assert.Equal(1, stack.Single);
            Assert.Equal(0, stack.Batched);
        }

        [Fact]
        public void ARowTheBatchDidNotFind_ReadsAsNull_ThenIsLookedForAgain()
        {
            var stack = new StackLoader();
            Guid found = Guid.NewGuid(), gone = Guid.NewGuid();
            stack.Add(found);
            var rows = Load(stack, found, gone);

            Assert.Null(rows[1].Target);
            Assert.Equal(1, stack.Batched);
            Assert.Equal(0, stack.Single);

            Assert.Null(rows[1].Target);
            Assert.Equal(1, stack.Single);
        }

        [Fact]
        public void ARowTheBatchDidNotFind_IsLookedForOnItsOwn_AndTheBatchIsNotReadAgain()
        {
            var stack = new StackLoader();
            Guid first = Guid.NewGuid(), gone = Guid.NewGuid(), unread = Guid.NewGuid();
            stack.Add(first);
            stack.Add(unread);
            var rows = Load(stack, first, gone, unread);

            Assert.Null(rows[1].Target);
            Assert.Null(rows[1].Target);
            Assert.Equal(unread, rows[2].Target!.ID);

            Assert.Equal(1, stack.Batched);
            Assert.Equal(1, stack.Single);
        }

        [Fact]
        public async Task ReadsOnSeveralRowsAtOnce_BatchOnce_AndShareInstances()
        {
            var stack = new StackLoader();
            var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
            ids.ForEach(id => stack.Add(id));
            var rows = Load(stack, [.. ids.Concat(ids).Cast<Guid?>()]);

            var reads = await Task.WhenAll(rows.Select(r => Task.Run(() => r.Target)));
            // The batch holds the load weakly: the rows are in use, so their container is kept.
            GC.KeepAlive(rows);

            Assert.Equal(1, stack.Batched);
            Assert.Equal(0, stack.Single);
            for (var i = 0; i < ids.Count; i++)
                Assert.Same(reads[i], reads[i + ids.Count]);
        }

        [Fact]
        public void AReadThroughTheBatch_LeavesTheRowsUnchanged()
        {
            var stack = new StackLoader();
            var id = Guid.NewGuid();
            stack.Add(id);
            var rows = Load(stack, id, id);

            Assert.NotNull(rows[1].Target);

            Assert.All(rows, r => Assert.Empty(((ICoreObject)r).ChangedProperties));
        }

        // ---- Memory: the batch keeps no row ------------------------------------------------------

        /// <summary>One row of a load kept, a weak reference to another, and nothing else holding the load.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (CmLinkSource Kept, WeakReference<CmLinkSource> Other) KeepOneRow(StackLoader stack, Guid id, bool readFirst)
        {
            var rows = Load(stack, id, id, id);
            if (readFirst)
                Assert.NotNull(rows[0].Target);
            return (rows[0], new WeakReference<CmLinkSource>(rows[1]));
        }

        private static void Collect()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        [Fact]
        public void ARowKeptBeforeAnyRead_DoesNotKeepTheRestOfItsLoad()
        {
            var stack = new StackLoader();
            var (kept, other) = KeepOneRow(stack, stack.Add(Guid.NewGuid()).ID, readFirst: false);

            Collect();

            Assert.False(other.TryGetTarget(out _));
            GC.KeepAlive(kept);
        }

        [Fact]
        public void ARowKeptAfterARead_DoesNotKeepTheRestOfItsLoad()
        {
            var stack = new StackLoader();
            var (kept, other) = KeepOneRow(stack, stack.Add(Guid.NewGuid()).ID, readFirst: true);

            Collect();

            Assert.False(other.TryGetTarget(out _));
            Assert.Equal(1, stack.Batched);
            GC.KeepAlive(kept);
        }

        /// <summary>
        /// An order with three lines each holding a target, bound as a load of the order binds them,
        /// with the load's container already let go, as a LoadByID lets it go.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static LbOrder LoadedOrderWithoutItsContainer(StackLoader stack, Guid a, Guid b)
        {
            var order = new LbOrder { Name = "bananas" };
            foreach (var id in new[] { a, b, a })
            {
                var line = new LbLine();
                ((ICoreObject)line).BindValue(nameof(LbLine.Target), id);
                order.Lines.Add(line);
            }
            ((ICoreObject)order).CommitChanges();
            var container = new List<LbOrder> { order };
            var loader = LinkLoadBatch.For(stack, ObjectSchema.Get<LbOrder>(), container.Count, linkedResults: true)!;
            Assert.IsType<LinkLoadBatch>(loader).SetRows(container);
            foreach (var line in order.Lines)
                ((ICoreObject)line).BindLinkedObjectLoader(loader);
            ((ICoreObject)order).BindLinkedObjectLoader(loader);
            return order;
        }

        [Fact]
        public void ALoadWhoseContainerIsGone_StillReadsTheRowsTheRootHolds_Together()
        {
            var stack = new StackLoader();
            Guid a = Guid.NewGuid(), b = Guid.NewGuid();
            stack.Add(a);
            stack.Add(b);
            var order = LoadedOrderWithoutItsContainer(stack, a, b);
            Collect();

            var targets = order.Lines.Select(l => l.Target).ToList();

            Assert.Equal(1, stack.Batched);
            Assert.Equal(0, stack.Single);
            Assert.Same(targets[0], targets[2]);
            Assert.Equal(b, targets[1]!.ID);
        }

        // ---- The policy ----------------------------------------------------------------------------

        [Fact]
        public void Warn_LogsOncePerTypeAndProperty_AndStillReads()
        {
            var logger = new ListLogger();
            var guard = new LinkReadGuard(LazyLinkReadPolicy.Warn, logger);
            var stack = new StackLoader(guard);
            var id = Guid.NewGuid();
            stack.Add(id);

            Assert.NotNull(Load(stack, id, id)[0].Target);
            Assert.NotNull(Load(stack, id, id)[0].Target);

            var warning = Assert.Single(logger.Entries);
            Assert.Equal(LogLevel.Warning, warning.Level);
            Assert.Contains("CmLinkSource.Target", warning.Message);
            Assert.Contains("Include", warning.Message);
        }

        [Fact]
        public void Throw_RefusesTheRead_NamingTheTypeAndProperty()
        {
            var stack = new StackLoader(new LinkReadGuard(LazyLinkReadPolicy.Throw, null));
            var id = Guid.NewGuid();
            stack.Add(id);
            var rows = Load(stack, id, id, id);

            var ex = Assert.Throws<LinkNotIncludedException>(() => rows[0].Target);

            Assert.Equal(typeof(CmLinkSource), ex.EntityType);
            Assert.Equal(nameof(CmLinkSource.Target), ex.PropertyName);
            Assert.Equal(3, ex.Rows);
            Assert.Equal(0, stack.Single + stack.Batched);
        }

        [Fact]
        public void Throw_LetsAReadOnALoadOfOneRow()
        {
            var stack = new StackLoader(new LinkReadGuard(LazyLinkReadPolicy.Throw, null));
            var id = Guid.NewGuid();
            stack.Add(id);

            Assert.NotNull(Load(stack, id)[0].Target);
        }

        [Fact]
        public void Allow_SaysNothing()
        {
            var logger = new ListLogger();
            var stack = new StackLoader(new LinkReadGuard(LazyLinkReadPolicy.Allow, logger));
            var id = Guid.NewGuid();
            stack.Add(id);

            Assert.NotNull(Load(stack, id, id)[0].Target);
            Assert.Empty(logger.Entries);
        }

        [Fact]
        public void AReferenceReadFromMemory_IsNeverReported()
        {
            var stack = new StackLoader(new LinkReadGuard(LazyLinkReadPolicy.Throw, null), fromMemory: true);
            var id = Guid.NewGuid();
            stack.Add(id);

            Assert.NotNull(Load(stack, id, id)[0].Target);
        }

        // ---- LoadLinkAsync -------------------------------------------------------------------------

        [Fact]
        public async Task LoadLinkAsync_KeepsTheEntity_SoTheNextReadRunsNoLoad()
        {
            var stack = new StackLoader();
            var id = Guid.NewGuid();
            stack.Add(id);
            var source = Load(stack, id)[0];

            var target = await source.LoadLinkAsync(s => s.Target, TestContext.Current.CancellationToken);

            Assert.Equal(id, target!.ID);
            Assert.Same(target, source.Target);
            Assert.Equal(1, stack.Batched);
            Assert.Equal(0, stack.Single);
            Assert.Empty(((ICoreObject)source).ChangedProperties);
        }

        [Fact]
        public async Task LoadLinkAsync_OnARowOfALoad_ReadsEveryRow_AndIsNeverReported()
        {
            var stack = new StackLoader(new LinkReadGuard(LazyLinkReadPolicy.Throw, null));
            Guid a = Guid.NewGuid(), b = Guid.NewGuid();
            stack.Add(a);
            stack.Add(b);
            var rows = Load(stack, a, b, a);

            await rows[0].LoadLinkAsync(s => s.Target, TestContext.Current.CancellationToken);

            Assert.Equal(1, stack.Batched);
            Assert.Equal(b, rows[1].Target!.ID);
            Assert.Same(rows[0].Target, rows[2].Target);
            Assert.Equal(1, stack.Batched);
        }

        [Fact]
        public async Task LoadLinkAsync_OfAReferenceHeld_ReadsNothing()
        {
            var source = Load(new StackLoader(), Guid.NewGuid())[0];
            var assigned = new CmLinkTarget();
            source.Target = assigned;

            Assert.Same(assigned, await source.LoadLinkAsync(s => s.Target, TestContext.Current.CancellationToken));
            Assert.Null(await Stored(null).LoadLinkAsync(s => s.Target, TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task LoadLinkAsync_OverAList_ReadsOnceForEachLoader_AndSharesInstances()
        {
            var first = new StackLoader();
            var second = new StackLoader();
            Guid a = Guid.NewGuid(), b = Guid.NewGuid();
            first.Add(a);
            first.Add(b);
            second.Add(a);
            var rows = new List<CmLinkSource> { Stored(a), Stored(b), Stored(a), Stored(a), Stored(null) };
            foreach (var row in rows.Take(3))
                ((ICoreObject)row).BindLinkedObjectLoader(first);
            ((ICoreObject)rows[3]).BindLinkedObjectLoader(second);

            await rows.LoadLinkAsync(s => s.Target, TestContext.Current.CancellationToken);

            Assert.Equal(1, first.Batched);
            Assert.Equal(1, second.Batched);
            Assert.Same(rows[0].Target, rows[2].Target);
            Assert.Equal(b, rows[1].Target!.ID);
            Assert.NotSame(rows[0].Target, rows[3].Target);
            Assert.Null(rows[4].Target);
            Assert.Equal(0, first.Single + second.Single);
        }

        [Fact]
        public async Task LoadLinkAsync_NamingSomethingOtherThanAReference_Throws()
        {
            var source = Stored(null);

            await Assert.ThrowsAsync<ArgumentException>(() => source.LoadLinkAsync(s => s.Target!.Back, TestContext.Current.CancellationToken));
        }
    }
}
