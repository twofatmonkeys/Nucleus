using System.Globalization;
using System.Linq.Expressions;
using TFM.Nucleus.Data.Queries;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// A read that returns rows of values rather than entities: some columns of each matching row,
    /// ordered and paged in the database (<see cref="Select"/>, <see cref="OrderBy(Expression{Func{T, object}})"/>,
    /// <see cref="ToPageAsync"/>), or one row per group with figures worked out in the database
    /// (<see cref="GroupBy"/>, <see cref="Count(string)"/>, <see cref="Max"/> and the rest), ordered
    /// and limited to the first groups there too (<see cref="OrderByDescending(string)"/>,
    /// <see cref="Take"/>). Only what
    /// is asked for is read, so a column that is never selected is never transferred. The rows
    /// cannot be saved: a partial entity would write nulls over what it never read.
    /// </summary>
    /// <remarks>
    /// The filter is the same single Where every load translates. Build a read, then run it once
    /// with one of the materialisers; the builder methods change this instance and return it.
    /// This class only describes the read. The data layer builds the query and runs it, through
    /// the runner its provider hands out, so a consumer of the read needs this assembly alone.
    /// </remarks>
    public sealed class RowQuery<T> where T : ICoreObject<T>, new()
    {
        private readonly IDataProvider _provider;
        private readonly Expression _predicate;
        private readonly List<string> _select = [];
        private readonly List<(string Name, bool Descending, bool IsMeasure)> _order = [];
        private int _take;
        private readonly List<string> _groupBy = [];
        private readonly List<(MeasureKind Kind, string? Property, string Alias)> _measures = [];
        private bool _includeDeleted;

        /// <param name="provider">The provider that stores <typeparamref name="T"/>.</param>
        /// <param name="predicate">The rows to read, or null for every row.</param>
        public RowQuery(IDataProvider provider, Expression<Func<T, bool>>? predicate)
            : this(provider, predicate?.Body ?? Expression.Constant(true), includeDeleted: false)
        {
        }

        /// <param name="provider">The provider that stores <typeparamref name="T"/>.</param>
        /// <param name="expression">
        /// The rows to read as any expression a load translates: a predicate body, or a queryable's
        /// expression (its chain of Where calls).
        /// </param>
        /// <param name="includeDeleted">True to read the rows marked deleted as well.</param>
        internal RowQuery(IDataProvider provider, Expression expression, bool includeDeleted)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            _predicate = expression ?? throw new ArgumentNullException(nameof(expression));
            _includeDeleted = includeDeleted;
        }

        internal bool IsAggregate => _groupBy.Count > 0 || _measures.Count > 0;

        // What the read asked for, as the runner reads it. The lists are handed out as they are
        // held: the runner is the other half of this class, and a copy or an interface would
        // cost an allocation on every read.
        internal IDataProvider Provider => _provider;
        internal Expression Predicate => _predicate;
        internal bool IncludesDeleted => _includeDeleted;
        internal List<string> Selected => _select;
        internal List<(string Name, bool Descending, bool IsMeasure)> Ordered => _order;
        internal int Limit => _take;
        internal List<string> Grouped => _groupBy;
        internal List<(MeasureKind Kind, string? Property, string Alias)> Measured => _measures;

        /// <summary>
        /// Also reads the rows of a soft-deletable type that are marked deleted, as
        /// <c>LoadOptions.IncludeDeleted</c> does for a load. Without it a row read sees live rows only.
        /// </summary>
        public RowQuery<T> IncludeDeleted()
        {
            _includeDeleted = true;
            return this;
        }

        /// <summary>The properties each row returns, named by property. Not with <see cref="GroupBy"/> or a measure.</summary>
        public RowQuery<T> Select(params Expression<Func<T, object?>>[] properties)
        {
            ArgumentNullException.ThrowIfNull(properties);
            foreach (var property in properties)
                _select.Add(PropertyName(property));
            return this;
        }

        /// <summary>
        /// Orders the rows by <paramref name="property"/>, smallest first, after any order already
        /// given. On a grouped read the property is one of its group keys.
        /// </summary>
        public RowQuery<T> OrderBy(Expression<Func<T, object?>> property) => Order(PropertyName(property), descending: false, isMeasure: false);

        /// <summary>
        /// Orders the rows by <paramref name="property"/>, largest first, after any order already
        /// given. On a grouped read the property is one of its group keys.
        /// </summary>
        public RowQuery<T> OrderByDescending(Expression<Func<T, object?>> property) => Order(PropertyName(property), descending: true, isMeasure: false);

        /// <summary>The same as <see cref="OrderBy(Expression{Func{T, object}})"/>: a further order for rows the earlier ones tie.</summary>
        public RowQuery<T> ThenBy(Expression<Func<T, object?>> property) => Order(PropertyName(property), descending: false, isMeasure: false);

        /// <summary>The same as <see cref="OrderByDescending(Expression{Func{T, object}})"/>: a further order for rows the earlier ones tie.</summary>
        public RowQuery<T> ThenByDescending(Expression<Func<T, object?>> property) => Order(PropertyName(property), descending: true, isMeasure: false);

        /// <summary>
        /// Orders the groups of a grouped read by the measure named <paramref name="measure"/>, the
        /// alias it was given, smallest first, after any order already given.
        /// </summary>
        public RowQuery<T> OrderBy(string measure) => Order(MeasureName(measure), descending: false, isMeasure: true);

        /// <summary>
        /// Orders the groups of a grouped read by the measure named <paramref name="measure"/>, the
        /// alias it was given, largest first, after any order already given.
        /// </summary>
        public RowQuery<T> OrderByDescending(string measure) => Order(MeasureName(measure), descending: true, isMeasure: true);

        /// <summary>The same as <see cref="OrderBy(string)"/>: a further order for groups the earlier ones tie.</summary>
        public RowQuery<T> ThenBy(string measure) => Order(MeasureName(measure), descending: false, isMeasure: true);

        /// <summary>The same as <see cref="OrderByDescending(string)"/>: a further order for groups the earlier ones tie.</summary>
        public RowQuery<T> ThenByDescending(string measure) => Order(MeasureName(measure), descending: true, isMeasure: true);

        /// <summary>
        /// Reads only the first <paramref name="count"/> rows of the read's order, cut in the
        /// database. Rows with no order are taken in the order they were written in. A grouped
        /// read needs an order to take from, and its groups that tie on it are then ordered by
        /// their keys, so the same groups come back every time. Not with <see cref="ToPageAsync"/>,
        /// which cuts for itself.
        /// </summary>
        public RowQuery<T> Take(int count)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
            _take = count;
            return this;
        }

        /// <summary>
        /// Returns one row per distinct combination of <paramref name="properties"/>, each named by
        /// its property, with the measures asked for. The groups come back in no particular order
        /// unless the read orders them, by a key or by a measure.
        /// </summary>
        public RowQuery<T> GroupBy(params Expression<Func<T, object?>>[] properties)
        {
            ArgumentNullException.ThrowIfNull(properties);
            foreach (var property in properties)
                _groupBy.Add(PropertyName(property));
            return this;
        }

        /// <summary>How many rows each group has, as a long under <paramref name="alias"/>.</summary>
        public RowQuery<T> Count(string alias) => Add(MeasureKind.Count, null, alias);

        /// <summary>How many different non-null values of <paramref name="property"/> each group has, as a long under <paramref name="alias"/>.</summary>
        public RowQuery<T> CountDistinct(Expression<Func<T, object?>> property, string alias) => Add(MeasureKind.CountDistinct, property, alias);

        /// <summary>The smallest value of <paramref name="property"/> in each group, as the property's type, under <paramref name="alias"/>.</summary>
        public RowQuery<T> Min(Expression<Func<T, object?>> property, string alias) => Add(MeasureKind.Min, property, alias);

        /// <summary>The largest value of <paramref name="property"/> in each group, as the property's type, under <paramref name="alias"/>.</summary>
        public RowQuery<T> Max(Expression<Func<T, object?>> property, string alias) => Add(MeasureKind.Max, property, alias);

        /// <summary>The total of <paramref name="property"/> in each group, as the number the engine returns, under <paramref name="alias"/>.</summary>
        public RowQuery<T> Sum(Expression<Func<T, object?>> property, string alias) => Add(MeasureKind.Sum, property, alias);

        /// <summary>Every row, read into memory.</summary>
        public async Task<IReadOnlyList<ResultRow>> ToListAsync(CancellationToken cancellationToken = default)
        {
            var rows = new List<ResultRow>();
            await foreach (var row in StreamAsync(cancellationToken).ConfigureAwait(false))
                rows.Add(row);
            return rows;
        }

        /// <summary>Every row, one at a time as the database returns it. Each row is its own object and can be kept.</summary>
        public IAsyncEnumerable<ResultRow> StreamAsync(CancellationToken cancellationToken = default) =>
            _provider.RowQueryRunner.StreamAsync(this, cancellationToken);

        /// <summary>
        /// One page of rows and how many rows match in all, in one round trip. Every page comes
        /// from one order: the read's own, then the order the rows were written in to break its
        /// ties, or that order alone when the read asks for none. A grouped read is not paged:
        /// order it and <see cref="Take"/> its first groups.
        /// </summary>
        public Task<RowPage> ToPageAsync(int skip, int take, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(skip);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
            if (IsAggregate)
                throw new InvalidOperationException("A grouped read is not paged; order it and Take its first groups.");
            if (_take > 0)
                throw new InvalidOperationException("A read limited by Take is not paged as well; ToPageAsync takes the page size.");
            return _provider.RowQueryRunner.ToPageAsync(this, skip, take, cancellationToken);
        }

        /// <summary>How many rows match, counted in the database. Ignores any columns, order or groups asked for.</summary>
        public Task<long> CountAsync(CancellationToken cancellationToken = default) =>
            _provider.RowQueryRunner.CountAsync(this, cancellationToken);

        /// <summary>
        /// True when a row matches, read as the ID of at most one row. Ignores any columns, order or
        /// groups asked for.
        /// </summary>
        internal Task<bool> AnyAsync(CancellationToken cancellationToken) =>
            _provider.RowQueryRunner.AnyAsync(this, cancellationToken);

        private RowQuery<T> Order(string name, bool descending, bool isMeasure)
        {
            _order.Add((name, descending, isMeasure));
            return this;
        }

        private static string MeasureName(string measure)
        {
            ArgumentException.ThrowIfNullOrEmpty(measure);
            return measure;
        }

        private RowQuery<T> Add(MeasureKind kind, Expression<Func<T, object?>>? property, string alias)
        {
            if (!Measure.IsAlias(alias))
                throw new ArgumentException($"'{alias}' is not a usable name for a measure: start with a letter or underscore, then letters, digits or underscores, at most 63 in all.", nameof(alias));
            _measures.Add((kind, property == null ? null : PropertyName(property), alias));
            return this;
        }

        /// <summary>The property a selector names: <c>e => e.Name</c>, boxed or not.</summary>
        private static string PropertyName(Expression<Func<T, object?>> selector)
        {
            ArgumentNullException.ThrowIfNull(selector);
            var body = selector.Body;
            while (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
                body = convert.Operand;
            if (body is MemberExpression { Expression: ParameterExpression } member)
                return member.Member.Name;
            throw new ArgumentException($"'{selector}' does not name a property of {typeof(T).Name}; use e => e.Property.", nameof(selector));
        }
    }

    /// <summary>One row of a <see cref="RowQuery{T}"/>: its values by name, in the order the read asked for them.</summary>
    public sealed class ResultRow
    {
        private readonly IReadOnlyDictionary<string, int> _index;
        private readonly object?[] _values;

        internal ResultRow(IReadOnlyDictionary<string, int> index, object?[] values)
        {
            _index = index;
            _values = values;
        }

        internal static IReadOnlyDictionary<string, int> IndexOf(IReadOnlyList<ResultColumn> columns)
        {
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < columns.Count; i++)
                index[columns[i].Name] = i;
            return index;
        }

        /// <summary>The names of the values, in order.</summary>
        public IEnumerable<string> Names => _index.OrderBy(p => p.Value).Select(p => p.Key);

        /// <summary>A value as read, or null for a database null.</summary>
        public object? this[string name]
        {
            get
            {
                var value = Raw(name);
                return value is DBNull ? null : value;
            }
        }

        /// <summary>
        /// A value converted to <typeparamref name="TValue"/>: a database null is the type's default
        /// (null for a nullable or reference type), an integer becomes an enum, and a number becomes
        /// the numeric type asked for.
        /// </summary>
        public TValue? Get<TValue>(string name)
        {
            var value = this[name];
            if (value == null)
                return default;
            var target = Nullable.GetUnderlyingType(typeof(TValue)) ?? typeof(TValue);
            if (value.GetType() == target || target.IsInstanceOfType(value))
                return (TValue)value;
            if (target.IsEnum)
                return value is string text ? (TValue)EnumText.Parse(target, text, $"The value '{name}'") : (TValue)Enum.ToObject(target, value);
            return (TValue)Convert.ChangeType(value, target, CultureInfo.InvariantCulture);
        }

        private object? Raw(string name) =>
            _index.TryGetValue(name, out var i) ? _values[i] : throw new ArgumentException($"The row has no value named '{name}'.", nameof(name));
    }

    /// <summary>One page of a paged <see cref="RowQuery{T}"/>, with how many rows match in all.</summary>
    public sealed record RowPage(IReadOnlyList<ResultRow> Rows, long TotalCount, int Skip, int Take)
    {
        /// <summary>True when rows remain after this page, as <c>PagedResult.HasMore</c> says for entities.</summary>
        public bool HasMore => Skip + Rows.Count < TotalCount;
    }
}
