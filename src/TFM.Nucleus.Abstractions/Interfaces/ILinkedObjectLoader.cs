using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace TFM.Nucleus.Abstractions.Interfaces
{
    /// <summary>
    /// Reads what a load left for later on the objects it loaded: the entity a <c>[LinkedObject]</c>
    /// property refers to, the first time the property is read, and the members of a linked
    /// collection, the first time one is read. A load stores only the referenced entity's ID and
    /// reads no members; the stack that loaded the object (a manager or a data context) is bound to
    /// it as its loader, so these reads come from the same database, never from the ambient runtime
    /// of another stack.
    /// </summary>
    public interface ILinkedObjectLoader
    {
        /// <summary>
        /// The stored <paramref name="type"/> entity with the ID <paramref name="id"/>, on the
        /// synchronous path; null when no such row exists (or it is soft deleted).
        /// </summary>
        ICoreObject? LoadLinkedObject(Type type, Guid id);

        /// <summary>
        /// The entity <paramref name="holder"/>'s <paramref name="link"/> refers to, read the first
        /// time the property is read on the synchronous path. Knowing which object and property
        /// asks lets a loader bound to the rows of one load read the property for every row of it
        /// at once; the default reads the one entity.
        /// </summary>
        ICoreObject? LoadLinkedObject(ICoreObject holder, IPropertySchema link, Guid id) => LoadLinkedObject(link.Type, id);

        /// <inheritdoc cref="LoadLinkedObject(ICoreObject, IPropertySchema, Guid)"/>
        async Task<ICoreObject?> LoadLinkedObjectAsync(ICoreObject holder, IPropertySchema link, Guid id, CancellationToken cancellationToken = default) =>
            (await LoadLinkedObjectsAsync(link.Type, [id], cancellationToken).ConfigureAwait(false)).TryGetValue(id, out var entity) ? entity : null;

        /// <summary>
        /// The stored <paramref name="type"/> entities with the given IDs, by ID, read together on
        /// the synchronous path. An ID with no live row is left out. The default reads them one at a
        /// time.
        /// </summary>
        IReadOnlyDictionary<Guid, ICoreObject> LoadLinkedObjects(Type type, IReadOnlyCollection<Guid> ids)
        {
            var found = new Dictionary<Guid, ICoreObject>();
            foreach (var id in ids)
                if (!found.ContainsKey(id) && LoadLinkedObject(type, id) is { } entity)
                    found[id] = entity;
            return found;
        }

        /// <inheritdoc cref="LoadLinkedObjects"/>
        Task<IReadOnlyDictionary<Guid, ICoreObject>> LoadLinkedObjectsAsync(Type type, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default) =>
            Task.FromResult(LoadLinkedObjects(type, ids));

        /// <summary>
        /// Loads a linked collection's stored members on the synchronous path and attaches them;
        /// does nothing when it is loaded.
        /// </summary>
        void LoadLinkedCollection(INucleusLinkedCollection collection) =>
            throw new NotSupportedException($"{GetType().Name} cannot load linked collections.");

        /// <inheritdoc cref="LoadLinkedCollection"/>
        Task LoadLinkedCollectionAsync(INucleusLinkedCollection collection, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException($"{GetType().Name} cannot load linked collections.");

        /// <summary>
        /// Loads a child collection of an object this loader's stack loaded, excluded from its load or
        /// lazy, on the synchronous path, from the database that object came from; does nothing when
        /// it is loaded. A collection reads through the loader its parent is bound to, never the
        /// ambient runtime, so a process with several managers reads each from its own database.
        /// </summary>
        void LoadChildCollection(INucleusChildCollection collection) =>
            throw new NotSupportedException($"{GetType().Name} cannot load child collections.");

        /// <inheritdoc cref="LoadChildCollection"/>
        Task LoadChildCollectionAsync(INucleusChildCollection collection, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException($"{GetType().Name} cannot load child collections.");
    }
}
