using System;
using System.Linq.Expressions;

namespace TFM.Nucleus.Data
{
    /// <summary>
    /// A query whose last <c>Include</c> or <c>ThenInclude</c> reached <typeparamref name="TIncluded"/>:
    /// the element type of an included collection, or the type an included reference refers to.
    /// <c>ThenInclude</c> goes on from there, as in
    /// <c>.Include(t =&gt; t.Residents).ThenInclude(r =&gt; r.Keeper)</c>, and everything it reaches
    /// is loaded with the rows in the same round trip. It is the query itself, so <c>Where</c>,
    /// another <c>Include</c> and the async operators carry on as usual.
    /// </summary>
    /// <typeparam name="T">The entity the query reads.</typeparam>
    /// <typeparam name="TIncluded">The entity the last include reached.</typeparam>
    public interface IIncludableQueryable<T, TIncluded> : IObjectDataAdaptor<T>
        where T : ICoreObject<T>, new()
        where TIncluded : ICoreObject
    {
        /// <summary>
        /// Also loads a child collection of what the last include reached, as in
        /// <c>.Include(t =&gt; t.Residents).ThenInclude(r =&gt; r.Naps)</c>.
        /// </summary>
        IIncludableQueryable<T, TChild> ThenInclude<TChild, TParent>(Expression<Func<TIncluded, NucleusChildCollection<TChild, TParent>>> collection)
            where TChild : ICoreChildObject<TChild, TParent>, new()
            where TParent : ICoreObject<TParent>, new();

        /// <summary>
        /// Also loads the members of a linked collection of what the last include reached.
        /// </summary>
        IIncludableQueryable<T, TMany> ThenInclude<TMany, TOne>(Expression<Func<TIncluded, NucleusLinkedCollection<TMany, TOne>>> collection)
            where TMany : ICoreObject<TMany>, new()
            where TOne : ICoreObject<TOne>, new();

        /// <summary>
        /// Also loads the entities a <c>[LinkedObject]</c> property of what the last include
        /// reached refers to, as in <c>.Include(t =&gt; t.Residents).ThenInclude(r =&gt; r.Keeper)</c>.
        /// </summary>
        IIncludableQueryable<T, TRef> ThenInclude<TRef>(Expression<Func<TIncluded, TRef?>> reference)
            where TRef : class, ICoreObject;
    }
}
