using System;
using System.Collections.Generic;
using System.Linq.Expressions;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// The query an <c>Include</c> or <c>ThenInclude</c> returns: the query itself, which also
    /// knows the path its last include reached, so a <c>ThenInclude</c> adds the next step to it.
    /// Includes are kept as dotted paths (<c>Residents.Keeper</c>), which the manager resolves
    /// against the schema when the query runs.
    /// </summary>
    internal sealed class IncludingAdaptor<T, TIncluded> : ObjectDataAdaptor<T>, IIncludableQueryable<T, TIncluded>
        where T : ICoreObject<T>, new()
        where TIncluded : ICoreObject
    {
        private readonly string _path;

        public IncludingAdaptor(ObjectDataManager odm, Expression? expression, IReadOnlyCollection<string> excludedCollections,
            IReadOnlyCollection<string> includedCollections, bool includeDeleted, string path)
            : base(odm, expression, excludedCollections, includedCollections, includeDeleted)
        {
            _path = path;
        }

        public IIncludableQueryable<T, TChild> ThenInclude<TChild, TParent>(Expression<Func<TIncluded, NucleusChildCollection<TChild, TParent>>> collection)
            where TChild : ICoreChildObject<TChild, TParent>, new()
            where TParent : ICoreObject<TParent>, new() =>
            IncludingPath<TChild>(Next(collection));

        public IIncludableQueryable<T, TMany> ThenInclude<TMany, TOne>(Expression<Func<TIncluded, NucleusLinkedCollection<TMany, TOne>>> collection)
            where TMany : ICoreObject<TMany>, new()
            where TOne : ICoreObject<TOne>, new() =>
            IncludingPath<TMany>(Next(collection));

        public IIncludableQueryable<T, TRef> ThenInclude<TRef>(Expression<Func<TIncluded, TRef?>> reference)
            where TRef : class, ICoreObject =>
            IncludingPath<TRef>(Next(reference));

        private string Next(LambdaExpression selector) => $"{_path}{Queries.IncludePaths.Separator}{IncludeStep(selector)}";
    }
}
