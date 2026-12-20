using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TFM.Nucleus.Abstractions.Interfaces;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// Reads what a load left for later through one provider, for the objects a data context
    /// loaded (and the children their lazy collections load): a <c>[LinkedObject]</c> on its first
    /// read, and a linked collection's members on theirs. Both come from that provider, so a type
    /// it does not store fails with the provider's own message. The reads run on a context of
    /// their own, since the context that loaded the object may be gone by the time they happen.
    /// </summary>
    internal sealed class ProviderLinkedObjectLoader(IDataProvider provider, LinkReadGuard? linkReads = null) : ILinkedObjectLoader, ILinkReadGuarded
    {
        private readonly IDataProvider _provider = provider ?? throw new ArgumentNullException(nameof(provider));

        /// <summary>The manager's policy for a context the manager handed out, else the provider's own.</summary>
        public LinkReadGuard? LinkReads { get; } = linkReads ?? (provider as Providers.RelationalDataProvider)?.LinkReads;

        public IReadOnlyDictionary<Guid, ICoreObject> LoadLinkedObjects(Type type, IReadOnlyCollection<Guid> ids)
        {
            ArgumentNullException.ThrowIfNull(type);
            ArgumentNullException.ThrowIfNull(ids);
            var keys = Keys(ids);
            if (keys.Count == 0)
                return new Dictionary<Guid, ICoreObject>();
            var rows = KeyedRowLoader.Rows(_provider, type, nameof(ICoreObject.ID), keys, this);
            KeyedRowLoader.Complete(rows, this);
            return ById(rows);
        }

        public async Task<IReadOnlyDictionary<Guid, ICoreObject>> LoadLinkedObjectsAsync(Type type, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(type);
            ArgumentNullException.ThrowIfNull(ids);
            var keys = Keys(ids);
            if (keys.Count == 0)
                return new Dictionary<Guid, ICoreObject>();
            var rows = await KeyedRowLoader.RowsAsync(_provider, type, nameof(ICoreObject.ID), keys, this, cancellationToken).ConfigureAwait(false);
            KeyedRowLoader.Complete(rows, this);
            return ById(rows);
        }

        private static List<Guid> Keys(IReadOnlyCollection<Guid> ids)
        {
            var keys = new HashSet<Guid>(ids);
            keys.Remove(Guid.Empty);
            return [.. keys];
        }

        /// <summary>The rows by ID, holding the list they were read into, which their batch finds them through.</summary>
        private static LoadedEntities ById(List<ICoreObject> rows)
        {
            var found = new Dictionary<Guid, ICoreObject>(rows.Count);
            foreach (var row in rows)
                found[row.ID] = row;
            return new LoadedEntities(found, rows);
        }

        public ICoreObject? LoadLinkedObject(Type type, Guid id)
        {
            ArgumentNullException.ThrowIfNull(type);
            if (id == Guid.Empty)
                return null;
            var rows = KeyedRowLoader.Rows(_provider, type, nameof(ICoreObject.ID), id, this);
            if (rows.Count == 0)
                return null;
            ChildGraphBinder.Complete(rows[0], [], this);
            return rows[0];
        }

        public void LoadChildCollection(INucleusChildCollection collection) =>
            ChildCollectionLoader.Load(_provider, collection, this);

        public Task LoadChildCollectionAsync(INucleusChildCollection collection, CancellationToken cancellationToken = default) =>
            ChildCollectionLoader.LoadAsync(_provider, collection, this, cancellationToken);

        public void LoadLinkedCollection(INucleusLinkedCollection collection) =>
            LinkedCollectionLoader.Load(_provider, collection, this);

        public Task LoadLinkedCollectionAsync(INucleusLinkedCollection collection, CancellationToken cancellationToken = default) =>
            LinkedCollectionLoader.LoadAsync(_provider, collection, this, cancellationToken);
    }
}
