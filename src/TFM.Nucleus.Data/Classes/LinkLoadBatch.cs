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
    /// goes to the stack's loader. The batch never keeps a row: it holds the load's container
    /// weakly until its first read, then only the IDs the rows held, so a row the caller keeps does
    /// not keep the rest of the load.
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
        // costs only the batch and the weak reference to its rows.
        private SemaphoreSlim? _gate;
        // The load's rows, held weakly: a row the caller keeps holds the batch, and a strong
        // reference here would keep every other row of the load alive with it.
        private WeakReference<System.Collections.IEnumerable>? _roots;
        private bool _grouped;
        // What the rows held when the batch first served a read: the unloaded IDs per type and
        // property, and how many rows held one. IDs only, so no row is kept.
        private Dictionary<(Type Type, string Link), (HashSet<Guid> Ids, int Rows)>? _held;
        private Dictionary<(Type Type, string Link), Dictionary<Guid, ICoreObject?>>? _read;
        // The results the batch read, which hold the loads of those entities, so a reference they
        // hold in turn is read for all of them while the rows that point at them are in use.
        private List<IReadOnlyDictionary<Guid, ICoreObject>>? _results;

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
        /// through them on the first read it serves. Held weakly, so give the container the caller
        /// keeps (the load's collection, or the collection the rows were read into): once nothing
        /// holds it, the rows still in use read their references one at a time.
        /// </summary>
        public void SetRows(System.Collections.IEnumerable roots) => _roots = new WeakReference<System.Collections.IEnumerable>(roots);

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
                Keep(holder, link, held.Ids, _inner.LoadLinkedObjects(link.Type, held.Ids));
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
                Keep(holder, link, held.Ids, await _inner.LoadLinkedObjectsAsync(link.Type, held.Ids, cancellationToken).ConfigureAwait(false));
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

        /// <summary>Keeps what one read found for every ID it asked, and lets go of the IDs it no longer needs.</summary>
        private void Keep(ICoreObject holder, IPropertySchema link, IReadOnlyCollection<Guid> asked, IReadOnlyDictionary<Guid, ICoreObject> found)
        {
            var key = (holder.GetType(), link.Name);
            var entities = new Dictionary<Guid, ICoreObject?>(asked.Count);
            foreach (var id in asked)
                entities[id] = found.TryGetValue(id, out var entity) ? entity : null;
            (_read ??= [])[key] = entities;
            _held!.Remove(key);
            (_results ??= []).Add(found);
        }

        /// <summary>The distinct IDs the rows of the holder's type held unread in the property, and how many rows held one.</summary>
        private (IReadOnlyCollection<Guid> Ids, int Rows) HeldIds(ICoreObject holder, IPropertySchema link)
        {
            if (!_grouped)
            {
                _held = Group(holder);
                _grouped = true;
            }
            return _held!.TryGetValue((holder.GetType(), link.Name), out var held) ? (held.Ids, held.Rows) : ([], 0);
        }

        /// <summary>
        /// What every object of the load holds unread, by type and property: the rows, their loaded
        /// children and linked collection members at every depth, and the entities their included
        /// references hold. Walked once, on the first read the batch serves; the rows are let go
        /// after it. When the caller has let the load's container go (a <c>LoadByID</c> hands back
        /// the row, not the collection), the walk starts from the root that
        /// <paramref name="holder"/> belongs to, as far as it holds its owners, so the rows the
        /// caller still has through it are found.
        /// </summary>
        private Dictionary<(Type Type, string Link), (HashSet<Guid> Ids, int Rows)> Group(ICoreObject holder)
        {
            var held = new Dictionary<(Type Type, string Link), (HashSet<Guid> Ids, int Rows)>();
            System.Collections.IEnumerable? roots = null;
            _roots?.TryGetTarget(out roots);
            _roots = null;
            var seen = new HashSet<ICoreObject>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<ICoreObject>();
            if (roots is null)
                pending.Push(TopOf(holder));
            else
                foreach (var root in roots)
                    if (root is ICoreObject obj)
                        pending.Push(obj);
            while (pending.Count > 0)
            {
                var obj = pending.Pop();
                if (!seen.Add(obj))
                    continue;
                var schema = obj.ObjectSchema;
                if (schema.HasLinkedObjects)
                    foreach (var link in schema.LinkedObjectProperties!)
                        Note(held, obj, link.Name);
                if (schema.HasParentObject)
                    Note(held, obj, schema.ParentObjectProperty!.Name);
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
            return held;
        }

        /// <summary>The highest owner of <paramref name="obj"/> it holds as an object: itself for a root.</summary>
        private static ICoreObject TopOf(ICoreObject obj)
        {
            while (obj.ObjectSchema.ParentObjectProperty is { } parent && obj.GetPropertyValue(parent.Name) is ICoreObject owner)
                obj = owner;
            return obj;
        }

        /// <summary>Notes the ID a row holds unread in a property, if it holds one.</summary>
        private static void Note(Dictionary<(Type Type, string Link), (HashSet<Guid> Ids, int Rows)> held, ICoreObject obj, string property)
        {
            if (obj.GetPropertyValue(property) is not Guid id || id == Guid.Empty)
                return;
            var key = (obj.GetType(), property);
            if (!held.TryGetValue(key, out var entry))
                entry = ([], 0);
            entry.Ids.Add(id);
            held[key] = (entry.Ids, entry.Rows + 1);
        }
    }

    /// <summary>
    /// The entities one batched read found, by ID, holding the container they were loaded into:
    /// the batch that asked keeps this, which keeps the entities' own batch able to find them, so a
    /// reference they hold in turn is read for all of them. Read-only, as the loader contract says.
    /// </summary>
    internal sealed class LoadedEntities(Dictionary<Guid, ICoreObject> byId, System.Collections.IEnumerable rows) : IReadOnlyDictionary<Guid, ICoreObject>
    {
        /// <summary>The container the entities were loaded into, held so their batch's weak reference to it stays good.</summary>
        public System.Collections.IEnumerable Rows { get; } = rows;

        public ICoreObject this[Guid key] => byId[key];
        public IEnumerable<Guid> Keys => byId.Keys;
        public IEnumerable<ICoreObject> Values => byId.Values;
        public int Count => byId.Count;
        public bool ContainsKey(Guid key) => byId.ContainsKey(key);
        public bool TryGetValue(Guid key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out ICoreObject value) => byId.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<Guid, ICoreObject>> GetEnumerator() => byId.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
