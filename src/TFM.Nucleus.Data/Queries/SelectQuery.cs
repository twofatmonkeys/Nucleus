using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using TFM.Nucleus.Data.Providers;

namespace TFM.Nucleus.Data.Queries
{
    public class SelectQuery : Query, IQuery, ISelectQuery
    {
        public SelectQuery(IQueryRenderer renderer, Type objectType) : base(renderer)
        {
            if (!typeof(ICoreObject).IsAssignableFrom(objectType))
                throw new Exception("Object type must implement ICoreObject");
            Type = QueryKind.Select;
            ObjectType = objectType;

        }
        public SelectQuery(IQueryRenderer renderer, string tablename, Type objectType) : this(renderer, tablename, null, objectType)
        {
        }
        public SelectQuery(IQueryRenderer renderer, string tablename, string[]? columnConstraints, Type objectType) : base(renderer)
        {
            Type = QueryKind.Select;
            TableName = tablename;
            if (columnConstraints != null)
                Constraints = columnConstraints;
            Columns = columnConstraints?.ToList() ?? [];
            ObjectType = objectType;
        }

        /// <summary>Finds a child collection type's table; null when the provider does not store it.</summary>
        private readonly Func<Type, IDataTableSchema?>? _resolveTable;

        /// <summary>
        /// Selects every column of a table, with a child query per child collection of its type,
        /// except lazy ([RetrieveOnDemand]) ones, which <see cref="IncludeChildCollection"/> adds back.
        /// </summary>
        /// <param name="renderer">The provider's renderer.</param>
        /// <param name="tableSchema">The table to select from.</param>
        /// <param name="resolveTable">
        /// Finds the table of a child collection's type, or null when the provider does not store
        /// it, in which case that collection is left out. Required when the type has child collections.
        /// </param>
        public SelectQuery(IQueryRenderer renderer, IDataTableSchema tableSchema, Func<Type, IDataTableSchema?>? resolveTable = null) : base(renderer)
        {
            Type = QueryKind.Select;
            TableName = tableSchema.TableName;
            Columns = [.. tableSchema.Columns.Select(c => c.ColumnName)];
            ObjectType = tableSchema.ObjectSchema.Type;
            TableSchema = tableSchema;
            _resolveTable = resolveTable;
            if(tableSchema.ObjectSchema.HasNucleusChildCollections)
            {
                if (resolveTable == null)
                    throw new InvalidOperationException(
                        $"{tableSchema.ObjectSchema.Name} has child collections; a table resolver is needed to build their queries.");
                foreach(var childColl in tableSchema.ObjectSchema.NucleusChildCollectionProperties!)
                {
                    // A lazy collection's rows are left out; it loads them when it is first read.
                    if (childColl.IsLazyChildCollection)
                        continue;
                    AddChildCollectionQuery(childColl);
                }
            }
        }

        /// <summary>
        /// Adds the query that loads one child collection, with its own non-lazy collections
        /// below it. Null when the provider does not store the child type.
        /// </summary>
        private SelectQuery? AddChildCollectionQuery(IPropertySchema childColl)
        {
            if (_resolveTable == null)
                return null;
            var childType = childColl.ChildType ?? childColl.Type.GetGenericArguments()[0];
            var childTableSchema = _resolveTable(childType);
            if (childTableSchema == null)
                return null;
            var childObjSchema = TableSchema!.ObjectSchema.GetObjectSchema(childType);
            var childQuery = new SelectQuery(Renderer, childTableSchema, _resolveTable) { ChildCollectionProperty = childColl.Name };
            var parentProperty = childObjSchema.ParentObjectProperty
                ?? throw new InvalidQueryException(
                    $"{childObjSchema.Name} is used as a child collection but has no [ParentObject] property.");
            AddChildQuery(childQuery, childTableSchema.FindByPropertyName(parentProperty.Name)?.ColumnName ?? parentProperty.Name);
            return childQuery;
        }

        public SelectQuery Parse(Expression expression)
        {
            return (SelectQuery)ExpressionParser.ParseExpressionToQuery(this, expression);
        }

        public override string BuildQuery() => BuildQuery(includeChildQueries: true);

        /// <summary>
        /// The batch: this query's rows, the unpaged count when requested, then, when
        /// <paramref name="includeChildQueries"/> is set, each child collection query in
        /// LinkedQueries pre-order, which is the order a reader meets their result sets. A
        /// streamed read leaves the children out and fetches them itself.
        /// </summary>
        public string BuildQuery(bool includeChildQueries) => Renderer.Select(this, includeChildQueries);

        // ---- The rules every renderer applies. They decide what a select means; the renderer
        // ---- only writes it.

        /// <summary>No columns and no measures to select: the query returns no rows and no result sets follow.</summary>
        public bool IsEmptyProjection => Columns.Count == 0 && Measures.Count == 0;

        /// <summary>
        /// The columns a grouped read groups by, written in this order. On a grouped read
        /// <see cref="Query.Columns"/> holds the same columns, the group keys being what it selects.
        /// </summary>
        public List<string> GroupBy = [];

        /// <summary>The figures a grouped read returns after its group keys, in this order.</summary>
        public List<Measure> Measures = [];

        /// <summary>
        /// A grouped read: the rows are one per distinct combination of <see cref="GroupBy"/>
        /// (one row in all when there are no keys), each with its <see cref="Measures"/>.
        /// </summary>
        public bool IsAggregate => GroupBy.Count > 0 || Measures.Count > 0;

        /// <summary>
        /// Set on a row read: the name and conversion of each value of a row, in the order the
        /// query selects them. A reader labels and converts by this instead of the table's whole
        /// column list, which is what lets a read select only some columns, or figures that are
        /// not columns at all. Null on an entity read.
        /// </summary>
        public IReadOnlyList<ResultColumn>? ResultColumns { get; set; }

        /// <summary>
        /// Throws when a grouped read is asked for what it cannot give. Its groups can be ordered
        /// by a group key or by a measure's alias, and limited to the first of that order
        /// (<see cref="Query.Take"/>); a limit with no order has no first groups to keep. It is not
        /// skipped or counted: a page of groups needs a count of groups, a second query.
        /// </summary>
        public void EnsureAggregateShape()
        {
            if (!IsAggregate)
                return;
            if (!IsRoot || LinkedQueries.Count > 0)
                throw new InvalidQueryException("A grouped read has no child queries.");
            if (Skip > 0 || WithTotalCount)
                throw new InvalidQueryException("A grouped read is not paged; order it and limit it to its first groups.");
            if (!GroupBy.SequenceEqual(Columns))
                throw new InvalidQueryException("A grouped read selects exactly its group keys.");
            foreach (var term in OrderBy)
                if (!term.IsEmpty && !IsGroupKey(term.Column) && !IsMeasureAlias(term.Column))
                    throw new InvalidQueryException($"A grouped read is ordered by a group key or a measure; {term.Column} is neither.");
            if (Take > 0 && OrderBy.IsEmpty)
                throw new InvalidQueryException("A limited grouped read needs an order, which says which groups come first.");
        }

        /// <summary>
        /// The order of a grouped read's groups: the one asked for, followed when the read is
        /// limited by the group keys it does not name, smallest first. Groups that tie on a measure
        /// would otherwise make the cut differently from one run to the next; the keys together
        /// name one group, so the order has no ties left.
        /// </summary>
        public List<OrderBy> AggregateOrder()
        {
            var order = new List<OrderBy>(OrderBy.Count + GroupBy.Count);
            foreach (var term in OrderBy)
                if (!term.IsEmpty)
                    order.Add(term);
            if (Take > 0)
                foreach (var key in GroupBy)
                    if (!Orders(order, key))
                        order.Add(new OrderBy(key));
            return order;
        }

        private static bool Orders(List<OrderBy> order, string name)
        {
            foreach (var term in order)
                if (string.Equals(term.Column, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private bool IsGroupKey(string name)
        {
            foreach (var key in GroupBy)
                if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        private bool IsMeasureAlias(string name)
        {
            foreach (var measure in Measures)
                if (string.Equals(measure.Alias, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        /// <summary>The root of a select batch, as opposed to a child collection query.</summary>
        public bool IsRoot => ParentQuery == null;

        /// <summary>Rows are skipped, so the query pages through an order.</summary>
        public bool IsPaged => Skip > 0;

        /// <summary>The parent of a child collection query.</summary>
        public SelectQuery? ParentSelect => ParentQuery as SelectQuery;

        /// <summary>The rule <see cref="OrdersByInsertion"/> replaced, which ordered such a root by ID.</summary>
        [Obsolete("A root is ordered by insertion, not by ID. Use OrdersByInsertion.")]
        public bool NeedsIdentityOrder => OrderBy.IsEmpty && Take > 0 && LinkedQueries.Count > 0;

        /// <summary>
        /// The root rows are ordered by insertion (ClusterID, or the engine's own insertion order
        /// where it keeps no ClusterID) because nothing else orders them and they are cut, by a
        /// skip or a limit. Every cut needs an order: the first page and the next must come from
        /// the same one or they could share or miss rows, the first row is then always the same
        /// row, and a limit on a root with linked queries would otherwise let the server pick one
        /// set of parents for the rows and another for the linked queries' parent keys. Not for
        /// <see cref="ReadsExistenceOnly"/>, which reads any one row.
        /// </summary>
        public bool OrdersByInsertion => IsRoot && OrderBy.IsEmpty && IsCut && !ReadsExistenceOnly;

        /// <summary>The root is skipped or limited.</summary>
        private bool IsCut => Skip > 0 || Take > 0;

        /// <summary>
        /// The query asks only whether a row matches, so whichever row the database finds first
        /// will do and no order is written: an order would make the server look for the first row
        /// in that order rather than any row.
        /// </summary>
        public bool ReadsExistenceOnly { get; set; }

        /// <summary>
        /// The caller's order is followed by insertion order, because the root is paged or limited
        /// and its order may have ties: rows that tie could otherwise move between pages, or come
        /// back in one statement of a batch and not in the next. Not needed when the order already
        /// includes the ID, which never ties.
        /// </summary>
        public bool BreaksTiesByInsertion
        {
            get
            {
                if (!IsRoot || OrderBy.IsEmpty || !IsCut)
                    return false;
                var id = TableSchema?.FindByPropertyName(nameof(ICoreObject.ID))?.ColumnName ?? nameof(ICoreObject.ID);
                foreach (var term in OrderBy)
                    if (string.Equals(term.Column, id, StringComparison.OrdinalIgnoreCase))
                        return false;
                return true;
            }
        }

        /// <summary>Paging applies to a root query only; throws for a child query.</summary>
        public void EnsurePageable()
        {
            if (ParentQuery != null)
                throw new InvalidQueryException("Paging is not supported on child queries.");
        }

        /// <summary>
        /// Soft-deletable types are filtered to live rows unless IncludeDeleted is set on this
        /// query or any query above it: a read that includes deleted parents includes their
        /// deleted children too.
        /// </summary>
        public bool AppliesLiveRowFilter => !IncludesDeleted && TableSchema != null && SoftDelete.Applies(TableSchema);

        /// <summary>IncludeDeleted is set on this query or on any query above it.</summary>
        public bool IncludesDeleted => IncludeDeleted || ParentSelect?.IncludesDeleted == true;

        ISelectQuery ISelectQuery.Create(string tablename, Type objectType) => new SelectQuery(Renderer, tablename, objectType);

        ISelectQuery ISelectQuery.Create(string tablename, string[]? columnConstraints, Type objectType) => new SelectQuery(Renderer, tablename, columnConstraints, objectType);

        int ISelectQuery.Skip { get => Skip; set => Skip = value; }
        int ISelectQuery.Take { get => Take; set => Take = value; }
        public bool WithTotalCount { get; set; }
        public bool IncludeDeleted { get; set; }
        /// <summary>Orders by a property, written as the column the property maps to.</summary>
        public void AddOrderBy(string propertyName, bool descending = false) =>
            OrderBy.Add(new OrderBy(TableSchema?.FindByPropertyName(propertyName)?.ColumnName ?? propertyName,
                descending ? SortDirection.Descending : SortDirection.Ascending));

        public bool ExcludeChildCollection(string propertyName) =>
            LinkedQueries.RemoveAll(q => q.ChildCollectionProperty == propertyName) > 0;

        /// <inheritdoc cref="ISelectQuery.IncludeChildCollection"/>
        public bool IncludeChildCollection(string propertyName) =>
            TableSchema?.ObjectSchema.NucleusChildCollectionProperties?.FirstOrDefault(p => p.Name == propertyName) is { } property &&
            Include(property) != null;

        /// <inheritdoc cref="ISelectQuery.IncludeLinkedObject"/>
        public bool IncludeLinkedObject(string propertyName) =>
            TableSchema?.ObjectSchema.LinkedObjectProperties?.FirstOrDefault(p => p.Name == propertyName) is { } property &&
            Include(property) != null;

        /// <inheritdoc cref="ISelectQuery.IncludeLinkedCollection"/>
        public bool IncludeLinkedCollection(string propertyName) =>
            TableSchema?.ObjectSchema.LinkedCollectionProperties.FirstOrDefault(p => p.Name == propertyName) is { } property &&
            Include(property) != null;

        /// <inheritdoc cref="ISelectQuery.IncludePath"/>
        public bool IncludePath(string path)
        {
            if (TableSchema is not { } table)
                return false;
            var level = this;
            foreach (var step in IncludePaths.Resolve(table.ObjectSchema, path))
            {
                if (level.Include(step) is not { } next)
                    return false;
                level = next;
            }
            return true;
        }

        /// <summary>
        /// The query that loads <paramref name="property"/> of this query's rows: the one already
        /// added, so paths that share a step share its query, or a new one. Null for a child
        /// collection the provider does not store; a reference or a linked collection it does
        /// not store throws, since leaving it out would bring back a query per row.
        /// </summary>
        internal SelectQuery? Include(IPropertySchema property)
        {
            foreach (var query in LinkedQueries)
                if (query is SelectQuery linked && property.Name ==
                    (property.IsLinkedObject ? linked.LinkedObjectProperty
                    : property.IsLinkedCollection ? linked.LinkedCollectionProperty
                    : linked.ChildCollectionProperty))
                    return linked;
            return property.IsLinkedObject ? AddLinkedObjectQuery(property)
                : property.IsLinkedCollection ? AddLinkedCollectionQuery(property)
                : AddChildCollectionQuery(property);
        }

        private SelectQuery AddLinkedObjectQuery(IPropertySchema property)
        {
            var table = TableSchema!;
            var owner = table.ObjectSchema.Name;
            var column = table.FindByPropertyName(property.Name)?.ColumnName
                ?? throw new InvalidQueryException(
                    $"{owner}.{property.Name} has no column in {TableName}, so the entities it refers to cannot be loaded with it. Mark it [DatabaseColumn].");
            var targetTable = _resolveTable?.Invoke(property.Type)
                ?? throw new InvalidQueryException(
                    $"{owner}.{property.Name} refers to {property.Type.Name}, which this provider does not store, so it cannot be loaded in the same read. " +
                    "Read the property on its own, which loads it from its own provider.");
            var reference = new SelectQuery(Renderer, targetTable, _resolveTable)
            {
                LinkedObjectProperty = property.Name,
                ParentKeyColumn = column,
            };
            AddChildQuery(reference, targetTable.FindByPropertyName(nameof(ICoreObject.ID))?.ColumnName ?? nameof(ICoreObject.ID));
            return reference;
        }

        private SelectQuery AddLinkedCollectionQuery(IPropertySchema property)
        {
            var table = TableSchema!;
            var owner = table.ObjectSchema.Name;
            var key = table.ObjectSchema.GetLinkedCollectionKey(property);
            var membersTable = _resolveTable?.Invoke(property.LinkedType!)
                ?? throw new InvalidQueryException(
                    $"{owner}.{property.Name} holds {property.LinkedType!.Name}, which this provider does not store, so its members cannot be loaded in the same read. " +
                    "Read the collection on its own, which loads it from its own provider.");
            var members = new SelectQuery(Renderer, membersTable, _resolveTable) { LinkedCollectionProperty = property.Name };
            AddChildQuery(members, membersTable.FindByPropertyName(key.Name)?.ColumnName ?? key.Name);
            return members;
        }
    }
}
