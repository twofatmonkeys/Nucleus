using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using TFM.Nucleus.Data.Providers;
using TFM.Nucleus.Abstractions.Interfaces;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// The one way Nucleus reads rows a load left for later: the rows of a type whose key column
    /// holds a value (a child collection's rows by their parent, a linked collection's members by
    /// their key, a linked object by its ID), each with its own non-lazy child collections,
    /// attached but not completed, on a context of its own through one provider. The objects read
    /// are bound to <c>linkLoader</c> when they are completed, and their lazy collections load
    /// through the same provider and loader, so everything below them reads from the same stack.
    /// Retries and timeouts are the provider's: an open retries a transient failure
    /// (<c>ConnectAttempts</c>), the read is attempted again under its <c>RetryAttempts</c>, and the
    /// command runs under its <c>StatementTimeoutSeconds</c>.
    /// </summary>
    internal static class KeyedRowLoader
    {
        private static readonly ConcurrentDictionary<Type, MethodInfo> _sync = [];
        private static readonly ConcurrentDictionary<Type, MethodInfo> _async = [];

        /// <summary>The rows of <paramref name="type"/> whose <paramref name="keyProperty"/> is <paramref name="key"/>, on the synchronous path.</summary>
        public static List<ICoreObject> Rows(IDataProvider provider, Type type, string keyProperty, Guid key, ILinkedObjectLoader linkLoader) =>
            RowsFor(provider, type, keyProperty, key, linkLoader);

        /// <summary>The rows of <paramref name="type"/> whose <paramref name="keyProperty"/> is one of <paramref name="keys"/>, on the synchronous path.</summary>
        public static List<ICoreObject> Rows(IDataProvider provider, Type type, string keyProperty, IReadOnlyCollection<Guid> keys, ILinkedObjectLoader linkLoader) =>
            RowsFor(provider, type, keyProperty, keys, linkLoader);

        /// <inheritdoc cref="Rows(IDataProvider, Type, string, IReadOnlyCollection{Guid}, ILinkedObjectLoader)"/>
        public static Task<List<ICoreObject>> RowsAsync(IDataProvider provider, Type type, string keyProperty, IReadOnlyCollection<Guid> keys,
            ILinkedObjectLoader linkLoader, CancellationToken token) =>
            RowsForAsync(provider, type, keyProperty, keys, linkLoader, token);

        private static List<ICoreObject> RowsFor(IDataProvider provider, Type type, string keyProperty, object key, ILinkedObjectLoader linkLoader)
        {
            var rows = _sync.GetOrAdd(type, static t =>
                typeof(KeyedRowLoader).GetMethod(nameof(RowsOf), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(t));
            return (List<ICoreObject>)rows.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, [provider, keyProperty, key, linkLoader], culture: null)!;
        }

        /// <inheritdoc cref="Rows(IDataProvider, Type, string, Guid, ILinkedObjectLoader)"/>
        public static Task<List<ICoreObject>> RowsAsync(IDataProvider provider, Type type, string keyProperty, Guid key, ILinkedObjectLoader linkLoader,
            CancellationToken token) =>
            RowsForAsync(provider, type, keyProperty, key, linkLoader, token);

        private static Task<List<ICoreObject>> RowsForAsync(IDataProvider provider, Type type, string keyProperty, object key, ILinkedObjectLoader linkLoader,
            CancellationToken token)
        {
            var rows = _async.GetOrAdd(type, static t =>
                typeof(KeyedRowLoader).GetMethod(nameof(RowsOfAsync), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(t));
            return (Task<List<ICoreObject>>)rows.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, [provider, keyProperty, key, linkLoader, token], culture: null)!;
        }

        /// <summary>
        /// Runs the load hooks of the loaded rows a holder took, now that it has bound them. A row
        /// whose ID the holder already held (one added since) was not taken, and is not a loaded
        /// object of the holder, so its hook does not run. <paramref name="container"/> is the
        /// collection the rows were read into, which outlives this call: the batch over them finds
        /// them through it.
        /// </summary>
        public static void CompleteTaken(IEnumerable<ICoreObject> held, System.Collections.IEnumerable container, List<ICoreObject> loaded, ILinkedObjectLoader linkLoader)
        {
            if (loaded.Count == 0)
                return;
            var taken = new HashSet<ICoreObject>(held, ReferenceEqualityComparer.Instance);
            // The rows were read into their holder, so a child's parent is the holder itself.
            var loader = LinkLoadBatch.For(linkLoader, loaded[0].ObjectSchema, loaded.Count, linkedResults: true, parentsHeld: true)!;
            (loader as LinkLoadBatch)?.SetRows(container);
            foreach (var row in loaded)
                if (taken.Contains(row))
                    ChildGraphBinder.Complete(row, [], loader);
        }

        /// <summary>
        /// Runs the load hooks of rows read together, bound to one batch over them when they can
        /// hold references (<see cref="LinkLoadBatch"/>), so a reference read on one of them is read
        /// for all of them.
        /// </summary>
        public static void Complete(IReadOnlyList<ICoreObject> rows, ILinkedObjectLoader linkLoader)
        {
            if (rows.Count == 0)
                return;
            var loader = LinkLoadBatch.For(linkLoader, rows[0].ObjectSchema, rows.Count, linkedResults: true)!;
            (loader as LinkLoadBatch)?.SetRows(rows);
            foreach (var row in rows)
                ChildGraphBinder.Complete(row, [], loader);
        }

        private static List<ICoreObject> RowsOf<T>(IDataProvider provider, string keyProperty, object key, ILinkedObjectLoader linkLoader)
            where T : ICoreObject<T>, new()
        {
            var query = Query<T>(provider, keyProperty, key);
            return OperationRetry.Run(provider, (provider, query, linkLoader), static s =>
            {
                using var context = s.provider.CreateContext();
                var loaded = ChildGraphBinder.BuildAttached<T>(s.query, context.GetDataSet(s.query), Lazy(s.provider, s.linkLoader), s.linkLoader);
                return (List<ICoreObject>)[.. loaded.Cast<ICoreObject>()];
            });
        }

        private static async Task<List<ICoreObject>> RowsOfAsync<T>(IDataProvider provider, string keyProperty, object key, ILinkedObjectLoader linkLoader,
            CancellationToken token) where T : ICoreObject<T>, new()
        {
            var query = Query<T>(provider, keyProperty, key);
            return await OperationRetry.RunAsync(provider, (provider, query, linkLoader), static async (s, ct) =>
            {
                using var context = await s.provider.CreateContextAsync(token: ct).ConfigureAwait(false);
                var loaded = ChildGraphBinder.BuildAttached<T>(s.query, await context.GetDataSetAsync(s.query, ct).ConfigureAwait(false),
                    Lazy(s.provider, s.linkLoader), s.linkLoader);
                return (List<ICoreObject>)[.. loaded.Cast<ICoreObject>()];
            }, token).ConfigureAwait(false);
        }

        /// <summary>How the lazy collections of the rows read load: through the same provider and loader.</summary>
        private static Action<INucleusChildCollection> Lazy(IDataProvider provider, ILinkedObjectLoader linkLoader) =>
            c => ChildCollectionLoader.Load(provider, c, linkLoader);

        /// <summary>
        /// The select of the rows by their key, with their own non-lazy collections: one key, a
        /// <see cref="Guid"/>, or several, a collection of them, as one list term.
        /// </summary>
        private static ISelectQuery Query<T>(IDataProvider provider, string keyProperty, object key) where T : ICoreObject<T>, new()
        {
            var query = provider.ParseSelectExpression<T>(Expression.Constant(true));
            var column = query.DataTableSchema?.FindByPropertyName(keyProperty)?.ColumnName ?? keyProperty;
            query.AddWhere(key is IReadOnlyCollection<Guid> keys ? new Parameter(column, Queries.ValueList.From(keys), Operator.In) : new Parameter(column, key));
            return query;
        }
    }
}
