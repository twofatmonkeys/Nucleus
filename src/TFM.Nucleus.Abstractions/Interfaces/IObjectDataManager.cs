using System.Linq.Expressions;
using TFM.Nucleus.Abstractions.Interfaces;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// The data surface an application or a store codes against, and the one DI registers. Every
    /// operation routes each entity type to the provider of its nearest registered root, runs in a
    /// transaction of its own, evicts the <c>[Cacheable]</c> cache on commit and marks the objects
    /// saved. Reads go through <see cref="Get{T}"/> (entities, by LINQ) and <see cref="Rows{T}"/>
    /// (rows of values).
    /// </summary>
    public interface IObjectDataManager
    {
        IObjectSchemaProvider ObjectSchema { get; }

        /// <summary>The status of the unrooted default provider only.</summary>
        [Obsolete("DataProviderStatus reports the unrooted default provider only. Use Status, which reports the worst status across every provider.")]
        DataProviderStatus DataProviderStatus { get; }
        Task<DataProviderStatus> InitializeDataProviderAsync();
        IObjectDataAdaptor<T> Get<T>() where T : ICoreObject<T>, new();

        Task SaveAsync<T>(T obj) where T : ICoreObject<T>, new();

        /// <summary>
        /// Saves the object with its child collections (deleting the stored children removed from
        /// them) and the forceSave links it reaches, in one transaction. A failure rolls back and
        /// is thrown as it was: a database failure as a <see cref="DatabaseException"/> (a
        /// <see cref="UniqueViolationException"/> for a broken unique index), a cancellation as an
        /// <see cref="OperationCanceledException"/>, and nothing wrapped.
        /// </summary>
        Task SaveAsync<T>(T obj, CancellationToken token) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support a cancellable save.");

        /// <summary>
        /// Saves the objects, as <see cref="SaveAsync{T}(T, CancellationToken)"/> does, all in one
        /// transaction. Returns null when there was nothing to write.
        /// </summary>
        Task<INucleusCollection<T>?> SaveAsync<T>(IEnumerable<T> objs, CancellationToken token = default) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support saving a batch.");

        /// <summary>
        /// Deletes the object and its child collection rows at every depth, loaded or not, in one
        /// transaction. The type must be <c>[Deletable]</c>; a new object is skipped.
        /// </summary>
        Task DeleteAsync<T>(T obj, CancellationToken token = default) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support deleting.");

        /// <summary>
        /// Deletes the objects as <see cref="DeleteAsync{T}(T, CancellationToken)"/> does, in one
        /// transaction per provider: a batch spanning providers is not atomic.
        /// </summary>
        Task DeleteAsync<T>(IEnumerable<T> objs, CancellationToken token = default) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support deleting a batch.");

        /// <summary>
        /// Deletes every row of <typeparamref name="T"/> matching <paramref name="predicate"/>
        /// without loading any, with their child collection rows, in one transaction. Returns
        /// the rows of <typeparamref name="T"/> affected. A predicate matching every row throws
        /// <see cref="ArgumentException"/>; one matching none returns 0 without a round trip.
        /// </summary>
        Task<int> DeleteWhereAsync<T>(Expression<Func<T, bool>> predicate, CancellationToken token = default) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support deleting by predicate.");

        /// <summary>
        /// Loads a child collection that was left out when its parent was loaded (excluded, or
        /// lazy): the rows whose parent is the collection's owner, with their own children,
        /// merged by ID with any children added since. A loaded collection is left as it is.
        /// </summary>
        Task LoadChildCollectionAsync(INucleusChildCollection collection, CancellationToken token = default) =>
            throw new NotSupportedException($"{GetType().Name} does not support loading a child collection on demand.");

        /// <summary>
        /// Subscribes to external-change notifications for <typeparamref name="T"/> on the provider
        /// that owns it. Throws <see cref="NotSupportedException"/> when that provider has none.
        /// </summary>
        Task<IChangeSubscription> SubscribeToChangesAsync<T>(CancellationToken token = default) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support change notifications.");

        /// <summary>
        /// Opens a caller-owned context on the provider that owns <typeparamref name="T"/>, for
        /// work that must share one transaction across several types on that provider. The
        /// context is transactional unless <paramref name="options"/> set
        /// <see cref="ContextOptions.UseTransaction"/> false (<see cref="ContextOptions.Default"/>
        /// does), so options that set only something else keep the transaction. The caller owns
        /// the outcome:
        /// <list type="bullet">
        /// <item>Commit a transactional context with <see cref="IDataContext.CommitAsync"/>. A
        /// failure of anything it runs marks it for rollback; until v3, one disposed without a
        /// commit or a rollback still commits, unless the provider's <c>RequireCommit</c> is set.</item>
        /// <item>An object saved through it is marked saved as its writes run. If the transaction
        /// rolls back or its commit fails, the object is put back as it was before its first save
        /// in that transaction, with any change made since still pending, so it can be saved
        /// again without being reloaded.</item>
        /// <item>Once its work commits, the changes of the objects it saved are audited and the
        /// <c>[Cacheable]</c> caches of the types it saved or deleted are evicted, as after a
        /// manager save. Work that rolls back does neither.</item>
        /// <item>The retry policy does not cover it: the unit of work is the caller's to repeat.</item>
        /// </list>
        /// Prefer <see cref="SaveAsync{T}(IEnumerable{T}, CancellationToken)"/> when the objects
        /// are of one type.
        /// </summary>
        Task<IDataContext> CreateContextAsync<T>(ContextOptions? options = null, CancellationToken token = default) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support caller-owned contexts.");

        /// <summary>
        /// The worst status among the registered providers: <see cref="DataProviderStatus.Ok"/>
        /// only when every one of them is.
        /// </summary>
        DataProviderStatus Status =>
            throw new NotSupportedException($"{GetType().Name} does not report a status across providers.");

        /// <summary>
        /// Saves objects of any types, as <see cref="SaveAsync{T}(IEnumerable{T}, CancellationToken)"/>
        /// saves objects of one: in one transaction per provider that stores them, so a batch
        /// spanning providers is not atomic. A batch too large for ordinary statements is
        /// written by the provider's bulk engine; the caller does not choose.
        /// </summary>
        Task SaveAsync(IEnumerable<ICoreObject?> objs, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException($"{GetType().Name} does not support saving a batch of mixed types.");

        /// <summary>
        /// Loads by primary key, or null when there is no such row. A <c>[Cacheable]</c> type
        /// answers from its cache.
        /// </summary>
        Task<T?> LoadByIDAsync<T>(Guid id, CancellationToken cancellationToken = default) where T : ICoreObject<T>, new() =>
            LoadByIDAsync<T>(id, null, cancellationToken);

        /// <summary>
        /// Loads by primary key as <paramref name="options"/> say: child collections left out,
        /// lazy collections and references brought in, deleted rows seen. A <c>[Cacheable]</c>
        /// type answers from its cache only when the options ask for nothing, since the cache
        /// holds whole live objects.
        /// </summary>
        Task<T?> LoadByIDAsync<T>(Guid id, LoadOptions? options, CancellationToken cancellationToken = default) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support loading by ID.");

        /// <summary>
        /// Loads the rows <paramref name="predicate"/> matches (every row when null), each with
        /// its child collections. Never null: no match is an empty collection.
        /// </summary>
        Task<INucleusCollection<T>> LoadAsync<T>(Expression<Func<T, bool>>? predicate = null, CancellationToken cancellationToken = default) where T : ICoreObject<T>, new() =>
            LoadAsync(predicate, null, cancellationToken);

        /// <summary>
        /// Loads the rows <paramref name="predicate"/> matches (every row when null) as
        /// <paramref name="options"/> say. Never null: no match is an empty collection.
        /// </summary>
        Task<INucleusCollection<T>> LoadAsync<T>(Expression<Func<T, bool>>? predicate, LoadOptions? options, CancellationToken cancellationToken = default) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support loading by predicate.");

        /// <summary>
        /// One page of the rows <paramref name="predicate"/> matches (every row when null) and the
        /// unpaged total, in a single round trip.
        /// </summary>
        Task<PagedResult<T>> LoadPagedAsync<T>(int skip, int take, Expression<Func<T, bool>>? predicate = null, LoadOptions? options = null,
            CancellationToken cancellationToken = default) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support paged loads.");

        /// <summary>
        /// Streams the rows <paramref name="predicate"/> matches (every row when null). The child
        /// graph is fetched first, and each row is yielded with its children attached.
        /// </summary>
        IAsyncEnumerable<T> LoadStreamAsync<T>(Expression<Func<T, bool>>? predicate = null, LoadOptions? options = null,
            CancellationToken cancellationToken = default) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support streamed loads.");

        /// <summary>
        /// A read of rows rather than entities over the rows <paramref name="predicate"/> matches
        /// (every row when null): chosen columns ordered and paged in the database, or groups with
        /// counts, minimums, maximums and totals worked out there. See <see cref="RowQuery{T}"/>.
        /// </summary>
        RowQuery<T> Rows<T>(Expression<Func<T, bool>>? predicate = null) where T : ICoreObject<T>, new() =>
            throw new NotSupportedException($"{GetType().Name} does not support row reads.");
    }
}
