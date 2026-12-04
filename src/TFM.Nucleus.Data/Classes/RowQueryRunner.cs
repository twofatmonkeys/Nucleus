using System.Runtime.CompilerServices;
using TFM.Nucleus.Data.Providers;
using TFM.Nucleus.Data.Queries;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// Builds and runs a <see cref="RowQuery{T}"/>: the half of a row read that knows the query
    /// model and the provider SDK. The read itself is described in the contracts assembly, which
    /// reaches this through <c>IDataProvider.RowQueryRunner</c>. It holds no state, so one
    /// instance serves every provider.
    /// </summary>
    internal sealed class RowQueryRunner : IRowQueryRunner
    {
        public static readonly RowQueryRunner Instance = new();

        private RowQueryRunner()
        {
        }

        public IAsyncEnumerable<ResultRow> StreamAsync<T>(RowQuery<T> rows, CancellationToken cancellationToken) where T : ICoreObject<T>, new() =>
            Stream(rows, null, cancellationToken);

        /// <summary>
        /// The rows as the database returns them: of <paramref name="built"/>, a query already built,
        /// or of the read when it is null. One iterator, so a read pays for no second one.
        /// </summary>
        private static async IAsyncEnumerable<ResultRow> Stream<T>(RowQuery<T> rows, SelectQuery? built,
            [EnumeratorCancellation] CancellationToken cancellationToken) where T : ICoreObject<T>, new()
        {
            if (built == null && ExpressionParser.Classify(rows.Predicate) == PredicateShape.MatchesNone)
                yield break;
            var query = built ?? Build(rows);
            var names = ResultRow.IndexOf(query.ResultColumns!);
            var provider = rows.Provider;
            // Opening and the first row are attempted again as the provider's policy says; a read
            // that has handed out a row is not.
            await foreach (var row in OperationRetry.StreamAsync(provider, (provider, query, names), static async (s, ct) =>
            {
                var context = await s.provider.CreateContextAsync(token: ct).ConfigureAwait(false);
                return new OpenedStream<ResultRow>(context, Rows(context.StreamAsync(s.query, ct), s.names, ct).GetAsyncEnumerator(ct));
            }, cancellationToken).ConfigureAwait(false))
                yield return row;
        }

        /// <summary>Each streamed row as a row of its own, to keep.</summary>
        private static async IAsyncEnumerable<ResultRow> Rows(IAsyncEnumerable<StreamingRow> rows, IReadOnlyDictionary<string, int> names,
            [EnumeratorCancellation] CancellationToken token)
        {
            await foreach (var row in rows.WithCancellation(token).ConfigureAwait(false))
                yield return new ResultRow(names, [.. row.Values]);
        }

        /// <summary>One page and the total, in one round trip. The read has already checked that it can be paged.</summary>
        public async Task<RowPage> ToPageAsync<T>(RowQuery<T> rows, int skip, int take, CancellationToken cancellationToken) where T : ICoreObject<T>, new()
        {
            if (ExpressionParser.Classify(rows.Predicate) == PredicateShape.MatchesNone)
                return new RowPage([], 0, skip, take);
            var query = Build(rows);
            query.Skip = skip;
            query.Take = take;
            query.WithTotalCount = true;
            var names = ResultRow.IndexOf(query.ResultColumns!);
            var provider = rows.Provider;
            return await OperationRetry.RunAsync(provider, (provider, query, names, skip, take), static async (s, ct) =>
            {
                await using var context = await s.provider.CreateContextAsync(token: ct).ConfigureAwait(false);
                using var dataSet = await context.GetDataSetAsync(s.query, ct).ConfigureAwait(false);
                var page = new List<ResultRow>(dataSet.RowCount);
                for (var i = 0; i < dataSet.RowCount; i++)
                    page.Add(new ResultRow(s.names, [.. dataSet[i]]));
                return new RowPage(page, dataSet.TotalRowCount ?? page.Count, s.skip, s.take);
            }, cancellationToken).ConfigureAwait(false);
        }

        public async Task<long> CountAsync<T>(RowQuery<T> rows, CancellationToken cancellationToken) where T : ICoreObject<T>, new()
        {
            if (ExpressionParser.Classify(rows.Predicate) == PredicateShape.MatchesNone)
                return 0;
            var counting = new RowQuery<T>(rows.Provider, rows.Predicate, rows.IncludesDeleted).Count("Rows");
            await foreach (var row in Stream(counting, null, cancellationToken).ConfigureAwait(false))
                return row.Get<long>("Rows");
            return 0;
        }

        public async Task<bool> AnyAsync<T>(RowQuery<T> rows, CancellationToken cancellationToken) where T : ICoreObject<T>, new()
        {
            if (ExpressionParser.Classify(rows.Predicate) == PredicateShape.MatchesNone)
                return false;
            var reading = new RowQuery<T>(rows.Provider, rows.Predicate, rows.IncludesDeleted);
            // Named, not selected: x => x.ID on a type parameter reads ID through ICoreObject.
            reading.Selected.Add(nameof(ICoreObject.ID));
            var query = Build(reading);
            query.Skip = 0;
            query.Take = 1;
            query.ReadsExistenceOnly = true;
            await foreach (var _ in Stream(reading, query, cancellationToken).ConfigureAwait(false))
                return true;
            return false;
        }

        /// <summary>The query a read runs, built against the provider's table for <typeparamref name="T"/>.</summary>
        internal static SelectQuery Build<T>(RowQuery<T> rows) where T : ICoreObject<T>, new()
        {
            if (rows.Provider.ParseSelectExpression<T>(rows.Predicate) is not SelectQuery query)
                throw new NotSupportedException($"The provider for {typeof(T).Name} does not support row reads.");
            var table = query.TableSchema
                ?? throw new InvalidOperationException($"{typeof(T).Name} has no table to read rows from.");
            var selected = rows.Selected;
            var ordered = rows.Ordered;
            var grouped = rows.Grouped;

            // A row read never fills child collections.
            query.LinkedQueries.Clear();
            if (rows.IncludesDeleted)
                query.IncludeDeleted = true;

            if (rows.IsAggregate)
            {
                if (selected.Count > 0)
                    throw new InvalidOperationException("A grouped read returns its group keys and measures; do not Select as well.");
                if (rows.Limit > 0 && ordered.Count == 0)
                    throw new InvalidOperationException("A limited grouped read needs an order, which says which groups come first. Order it by a group key or a measure.");
                var keys = grouped.Select(p => Column<T>(table, p)).ToList();
                var measures = rows.Measured.Select(m => new Measure(m.Kind, m.Property == null ? null : Column<T>(table, m.Property), m.Alias)).ToList();
                var names = grouped.Concat(measures.Select(m => m.Alias)).ToList();
                if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Count)
                    throw new InvalidOperationException($"Every group key and measure needs its own name; {string.Join(", ", names)} repeats one.");
                query.Columns = [.. keys.Select(k => k.ColumnName)];
                query.GroupBy = [.. keys.Select(k => k.ColumnName)];
                query.Measures = measures;
                query.ResultColumns = [.. grouped.Select((p, i) => new ResultColumn(p, keys[i])), .. measures.Select(m => new ResultColumn(m.Alias, m.ValueColumn))];
                foreach (var (name, descending, isMeasure) in ordered)
                {
                    if (isMeasure)
                    {
                        // Ordered by the alias as the measure declared it, which is how it is selected.
                        var measure = measures.Find(m => string.Equals(m.Alias, name, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException($"The read has no measure named '{name}' to order by.");
                        query.OrderBy.Add(measure.Alias, descending ? SortDirection.Descending : SortDirection.Ascending);
                    }
                    else if (grouped.Contains(name, StringComparer.Ordinal))
                        query.AddOrderBy(name, descending);
                    else
                        throw new InvalidOperationException($"A grouped read is ordered by a group key or a measure; {typeof(T).Name}.{name} is not one of its keys.");
                }
            }
            else
            {
                if (selected.Count == 0)
                    throw new InvalidOperationException("A row read needs at least one column. Call Select, or GroupBy with a measure.");
                if (selected.Distinct(StringComparer.Ordinal).Count() != selected.Count)
                    throw new InvalidOperationException("A column is selected twice.");
                var columns = selected.Select(p => Column<T>(table, p)).ToList();
                query.Columns = [.. columns.Select(c => c.ColumnName)];
                query.ResultColumns = [.. selected.Select((p, i) => new ResultColumn(p, columns[i]))];
                foreach (var (name, descending, isMeasure) in ordered)
                {
                    if (isMeasure)
                        throw new InvalidOperationException($"'{name}' names a measure, and the read has none; order it by a property.");
                    query.AddOrderBy(name, descending);
                }
            }
            query.Take = rows.Limit;
            return query;
        }

        private static IDataColumnSchema Column<T>(IDataTableSchema table, string property) =>
            table.FindByPropertyName(property)
            ?? throw new ArgumentException($"{typeof(T).Name}.{property} is not a stored column.", nameof(property));
    }
}
