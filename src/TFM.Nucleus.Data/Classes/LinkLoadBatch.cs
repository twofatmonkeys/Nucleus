using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using TFM.Nucleus.Abstractions.Interfaces;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// A loader that applies <see cref="NucleusOptions.LazyLinkReads"/>: it tells a load's batch
    /// what to do when a reference the load did not include is first read on one of its rows.
    /// One per manager, and one per provider for the contexts a provider hands out itself.
    /// </summary>
    internal sealed class LinkReadGuard(LazyLinkReadPolicy policy, ILogger? logger)
    {
        private readonly ConcurrentDictionary<(Type, string), byte> _warned = [];

        public LazyLinkReadPolicy Policy { get; } = policy;

        /// <summary>
        /// Reports the read of <paramref name="link"/> on a load of <paramref name="rows"/> rows of
        /// <paramref name="holder"/> that hold it unread: a warning once per type and property, or
        /// <see cref="LinkNotIncludedException"/>, as the policy says.
        /// </summary>
        public void Check(Type holder, IPropertySchema link, int rows)
        {
            switch (Policy)
            {
                case LazyLinkReadPolicy.Throw:
                    throw new LinkNotIncludedException(holder, link.Name, rows);
                case LazyLinkReadPolicy.Warn when logger is not null && _warned.TryAdd((holder, link.Name), 0):
                    logger.LogWarning(
                        "{type}.{property} was read on a load of {rows} {type} rows that did not include it, so it was read for them in a query of its own. " +
                        "Include it in the load (Include(x => x.{property})) to read it in the load's round trip. Reported once.",
                        holder.Name, link.Name, rows, holder.Name, link.Name);
                    break;
            }
        }
    }

    /// <summary>A loader that knows the policy for the loads it is bound to.</summary>
    internal interface ILinkReadGuarded
    {
        /// <summary>The policy for a reference read lazily; null to read without one.</summary>
        LinkReadGuard? LinkReads { get; }

        /// <summary>True when the loader answers a read of <paramref name="type"/> from memory, so a lazy read costs no query.</summary>
        bool AnswersFromMemory(Type type) => false;
    }

    /// <summary>
    /// The loader bound to the rows of one load that holds references, in place of the stack's own:
    /// the first read of a <c>[LinkedObject]</c> (or a standalone child's parent) on any row reads
    /// it for every row of the same type in the load that holds it unread, in one query, and rows
    /// holding the same ID are given one instance, as an <c>Include</c> gives them. Everything else
    /// goes to the stack's loader. The rows are held until each of their types has had every
    /// reference read, then let go, so a row kept for long does not keep the rest of the load.
    /// </summary>
    /// <remarks>
    /// Lock order: a row's own lock (taken by the property read), then this batch's; the batch
    /// never takes a row's lock, because it reads the other rows' held IDs without changing them
    /// and each row takes its entity from the batch on its own read.
    /// </remarks>
    internal sealed class LinkLoadBatch : ILinkedObjectLoader, ILinkReadGuarded
    {
        private readonly ILinkedObjectLoader _inner;
        // Made on the first read the batch serves, so a load whose rows never read a reference
        // costs only the batch itself.
        private SemaphoreSlim? _gate;
        private System.Collections.IEnumerable? _roots;
        private Dictionary<Type, List<ICoreObject>>? _byType;
        private Dictionary<(Type Type, string Link), Dictionary<Guid, ICoreObject?>>? _read;

        private SemaphoreSlim Gate => LazyInitializer.EnsureInitialized(ref _gate, static () => new SemaphoreSlim(1, 1));

        private LinkLoadBatch(ILinkedObjectLoader inner) => _inner = inner;

        /// <summary>
        /// The loader to bind a load's rows to: a batch over them when they can hold references a
        /// batch would read together, else <paramref name="inner"/> itself. Asked of the type first,
        /// so a load of a type that can reach no reference allocates nothing.
        /// </summary>
        /// <param name="inner">The stack's loader; nothing is batched without one.</param>
        /// <param name="schema">The type of the load's rows.</param>
        /// <param name="rows">How many rows the load read.</param>
        /// <param name="linkedResults">True when the load read linked result sets (children, includes).</param>
        /// <param name="parentsHeld">
        /// True when the rows are children read into their parent's collection, which hold the
        /// parent itself, so a child's parent is no reference to read.
        /// </param>
        public static ILinkedObjectLoader? For(ILinkedObjectLoader? inner, IObjectSchema schema, int rows, bool linkedResults, bool parentsHeld = false)
        {
            if (inner is null || inner is LinkLoadBatch || rows == 0)
                return inner;
            var holdsReferences = schema.HasLinkedObjects || (schema.HasParentObject && !parentsHeld);
            return (holdsReferences && rows > 1) || (linkedResults && ReachesReferences(schema)) ? new LinkLoadBatch(inner) : inner;
        }

        private static readonly ConcurrentDictionary<Type, bool> _reachesReferences = [];

        /// <summary>
        /// Whether a load of the type can hold a reference anywhere in what it reads with its rows:
        /// on the rows, on their children at any depth, or on the members of a linked collection.
        /// Worked out once per type, so a load of a type whose graph holds none allocates no batch.
        /// </summary>
        internal static bool ReachesReferences(IObjectSchema schema) =>
            _reachesReferences.GetOrAdd(schema.Type, static (_, s) => Reaches(s, []), schema);

        private static bool Reaches(IObjectSchema schema, HashSet<Type> seen)
        {
            if (schema.HasLinkedObjects || schema.HasLinkedCollections)
                return true;
            if (!schema.HasNucleusChildCollections || !seen.Add(schema.Type))
                return false;
            foreach (var property in schema.NucleusChildCollectionProperties ?? [])
                if (property.Type.IsGenericType && Reaches(schema.GetObjectSchema(property.Type.GetGenericArguments()[0]), seen))
                    return true;
            return false;
        }

        /// <summary>
        /// The load's rows, set once they are bound: the batch finds the other rows of a type
        /// through them. Kept as given, not copied, and walked only on the first read it serves.
        /// </summary>
        public void SetRows(System.Collections.IEnumerable roots) => _roots = roots;

        LinkReadGuard? ILinkReadGuarded.LinkReads => (_inner as ILinkReadGuarded)?.LinkReads;

        bool ILinkReadGuarded.AnswersFromMemory(Type type) => _inner is ILinkReadGuarded guarded && guarded.AnswersFromMemory(type);

        public ICoreObject? LoadLinkedObject(Type type, Guid id) => _inner.LoadLinkedObject(type, id);

        public ICoreObject? LoadLinkedObject(ICoreObject holder, IPropertySchema link, Guid id)
        {
            Gate.Wait();
            try
            {
                switch (Read(holder, link, id, out var entity))
                {
                    case Answer.Found:
                        return entity;
                    case Answer.AlreadyRead:
                        return _inner.LoadLinkedObject(holder, link, id);
                }
                var held = HeldIds(holder, link);
                if (held.Rows < 2)
                    return _inner.LoadLinkedObject(holder, link, id);
                if (!link.IsParentObject && (_inner as ILinkReadGuarded)?.LinkReads is { } guard && !((ILinkReadGuarded)this).AnswersFromMemory(link.Type))
                    guard.Check(holder.GetType(), link, held.Rows);
                Keep(holder, link, _inner.LoadLinkedObjects(link.Type, held.Ids));
                if (Read(holder, link, id, out entity) == Answer.Found)
                    return entity;
            }
            finally
            {
                Gate.Release();
            }
            // Not found with the others (a row since deleted): read on its own, as without a batch.
            return _inner.LoadLinkedObject(holder, link, id);
        }

        public async Task<ICoreObject?> LoadLinkedObjectAsync(ICoreObject holder, IPropertySchema link, Guid id, CancellationToken cancellationToken = default)
        {
            await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                switch (Read(holder, link, id, out var entity))
                {
                    case Answer.Found:
                        return entity;
                    case Answer.AlreadyRead:
                        return await _inner.LoadLinkedObjectAsync(holder, link, id, cancellationToken).ConfigureAwait(false);
                }
                var held = HeldIds(holder, link);
                if (held.Rows < 2)
                    return await _inner.LoadLinkedObjectAsync(holder, link, id, cancellationToken).ConfigureAwait(false);
                // An explicit asynchronous read is the caller's choice, so the policy has nothing to say.
                Keep(holder, link, await _inner.LoadLinkedObjectsAsync(link.Type, held.Ids, cancellationToken).ConfigureAwait(false));
                if (Read(holder, link, id, out entity) == Answer.Found)
                    return entity;
            }
            finally
            {
                Gate.Release();
            }
            return await _inner.LoadLinkedObjectAsync(holder, link, id, cancellationToken).ConfigureAwait(false);
        }

        public IReadOnlyDictionary<Guid, ICoreObject> LoadLinkedObjects(Type type, IReadOnlyCollection<Guid> ids) => _inner.LoadLinkedObjects(type, ids);

        public Task<IReadOnlyDictionary<Guid, ICoreObject>> LoadLinkedObjectsAsync(Type type, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
            _inner.LoadLinkedObjectsAsync(type, ids, cancellationToken);

        public void LoadLinkedCollection(INucleusLinkedCollection collection) => _inner.LoadLinkedCollection(collection);

        public void LoadChildCollection(INucleusChildCollection collection) => _inner.LoadChildCollection(collection);

        public Task LoadChildCollectionAsync(INucleusChildCollection collection, CancellationToken cancellationToken = default) =>
            _inner.LoadChildCollectionAsync(collection, cancellationToken);

        public Task LoadLinkedCollectionAsync(INucleusLinkedCollection collection, CancellationToken cancellationToken = default) =>
            _inner.LoadLinkedCollectionAsync(collection, cancellationToken);

        private enum Answer
        {
            /// <summary>The batch has not read the property for the holder's type.</summary>
            NotRead,

            /// <summary>The batch read the property and has an answer for the ID, an entity or a miss.</summary>
            Found,

            /// <summary>
            /// The batch read the property and has nothing for the ID (a miss already answered, or
            /// an ID the holder came to hold since), so the row reads it on its own.
            /// </summary>
            AlreadyRead,
        }

        /// <summary>
        /// The entity the batch read for <paramref name="id"/>, when it has read the property for
        /// the holder's type. A miss is answered once, as null, then forgotten, so a later read
        /// looks for the row again on its own, as a read without a batch does, and never reads the
        /// property for the other rows a second time.
        /// </summary>
        private Answer Read(ICoreObject holder, IPropertySchema link, Guid id, out ICoreObject? entity)
        {
            entity = null;
            if (_read is null || !_read.TryGetValue((holder.GetType(), link.Name), out var entities))
                return Answer.NotRead;
            if (!entities.TryGetValue(id, out entity))
                return Answer.AlreadyRead;
            if (entity is null)
                entities.Remove(id);
            return Answer.Found;
        }

        /// <summary>Keeps what one read found for every ID it asked, and lets the rows go once their type has nothing left to read.</summary>
        private void Keep(ICoreObject holder, IPropertySchema link, IReadOnlyDictionary<Guid, ICoreObject> found)
        {
            var type = holder.GetType();
            var entities = new Dictionary<Guid, ICoreObject?>();
            foreach (var row in _byType![type])
                if (row.GetPropertyValue(link.Name) is Guid id && id != Guid.Empty)
                    entities[id] = found.TryGetValue(id, out var entity) ? entity : null;
            (_read ??= [])[(type, link.Name)] = entities;
            var schema = holder.ObjectSchema;
            var references = (schema.LinkedObjectProperties?.Length ?? 0) + (schema.HasParentObject ? 1 : 0);
            var done = 0;
            foreach (var key in _read.Keys)
                if (key.Type == type)
                    done++;
            if (done >= references)
                _byType.Remove(type);
        }

        /// <summary>The distinct IDs the rows of the holder's type hold unread in the property, and how many rows hold one.</summary>
        private (List<Guid> Ids, int Rows) HeldIds(ICoreObject holder, IPropertySchema link)
        {
            var type = holder.GetType();
            if (!(_byType ??= Group()).TryGetValue(type, out var rows))
                return ([], 0);
            var ids = new HashSet<Guid>();
            var holding = 0;
            foreach (var row in rows)
                if (row.GetPropertyValue(link.Name) is Guid id && id != Guid.Empty)
                {
                    ids.Add(id);
                    holding++;
                }
            return ([.. ids], holding);
        }

        /// <summary>
        /// Every object of the load by type: the rows, their loaded children and linked collection
        /// members at every depth, and the entities their included references hold. Walked once,
        /// on the first read the batch serves; the rows are let go after it.
        /// </summary>
        private Dictionary<Type, List<ICoreObject>> Group()
        {
            var byType = new Dictionary<Type, List<ICoreObject>>();
            var seen = new HashSet<ICoreObject>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<ICoreObject>();
            foreach (var root in _roots ?? Array.Empty<ICoreObject>())
                if (root is ICoreObject obj)
                    pending.Push(obj);
            _roots = null;
            while (pending.Count > 0)
            {
                var obj = pending.Pop();
                if (!seen.Add(obj))
                    continue;
                var type = obj.GetType();
                if (!byType.TryGetValue(type, out var list))
                    byType[type] = list = [];
                list.Add(obj);
                var schema = obj.ObjectSchema;
                if (schema.HasNucleusChildCollections)
                    foreach (var collection in obj.NucleusChildCollections)
                        if (collection.IsLoaded)
                            foreach (var child in collection.ChildObjects)
                                pending.Push(child);
                if (schema.HasLinkedCollections)
                    foreach (var collection in obj.NucleusLinkedCollections)
                        if (collection.IsLoaded)
                            foreach (var member in collection.Members)
                                pending.Push(member);
                if (schema.HasLinkedObjects)
                    foreach (var referenced in schema.GetLinkedObjects(obj))
                        pending.Push(referenced);
            }
            return byType;
        }
    }
}
