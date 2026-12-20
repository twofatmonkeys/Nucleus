using System.Linq.Expressions;
using TFM.Nucleus.Abstractions.Interfaces;

namespace TFM.Nucleus
{
    /// <summary>
    /// Reads of a <c>[LinkedObject]</c> property, or a child's <c>[ParentObject]</c>, that the
    /// property itself cannot give: the ID it holds without loading the entity, and the entity
    /// loaded on the asynchronous path.
    /// </summary>
    public static class LinkedObjectExtensions
    {
        /// <summary>
        /// The ID the reference holds, without loading the entity: <c>payment.GetLinkedID(p => p.Membership)</c>.
        /// See <see cref="CoreObject.GetLinkedID(string)"/>.
        /// </summary>
        public static Guid? GetLinkedID<T, TLink>(this T obj, Expression<Func<T, TLink?>> link)
            where T : CoreObject
            where TLink : class, ICoreObject
        {
            ArgumentNullException.ThrowIfNull(obj);
            return obj.GetLinkedID(PropertyName(link));
        }

        /// <summary>
        /// The ID a required reference holds, without loading the entity, throwing when it holds
        /// nothing: <c>payment.GetRequiredLinkedID(p => p.Membership)</c>.
        /// See <see cref="CoreObject.GetRequiredLinkedID(string)"/>.
        /// </summary>
        public static Guid GetRequiredLinkedID<T, TLink>(this T obj, Expression<Func<T, TLink?>> link)
            where T : CoreObject
            where TLink : class, ICoreObject
        {
            ArgumentNullException.ThrowIfNull(obj);
            return obj.GetRequiredLinkedID(PropertyName(link));
        }

        /// <summary>
        /// Loads the entity the reference holds the ID of, on the asynchronous path, and keeps it on
        /// the object, so reading the property afterwards runs no query:
        /// <c>var membership = await payment.LoadLinkAsync(p => p.Membership, ct)</c>. A reference
        /// already loaded, or changed and not saved, answers with what it holds. On a row of a load
        /// that holds the same reference on several rows, every row's entity is read in the same
        /// query. Null when the reference is empty or its row no longer exists.
        /// </summary>
        public static async Task<TLink?> LoadLinkAsync<T, TLink>(this T obj, Expression<Func<T, TLink?>> link, CancellationToken cancellationToken = default)
            where T : CoreObject
            where TLink : class, ICoreObject
        {
            ArgumentNullException.ThrowIfNull(obj);
            var property = obj.LinkProperty(PropertyName(link));
            return (TLink?)await obj.LoadLinkAsync(property, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Loads the entity the reference holds on every object given, on the asynchronous path,
        /// in one query for each stack that loaded them, and keeps each on its object:
        /// <c>await payments.LoadLinkAsync(p => p.Membership, ct)</c>. Objects that hold the same ID
        /// share one instance. References already loaded, empty or changed are left alone. Prefer
        /// <c>Include</c> on the load, which reads them in the load's own round trip; this is for
        /// objects already in hand.
        /// </summary>
        public static async Task LoadLinkAsync<T, TLink>(this IEnumerable<T> objects, Expression<Func<T, TLink?>> link, CancellationToken cancellationToken = default)
            where T : CoreObject
            where TLink : class, ICoreObject
        {
            ArgumentNullException.ThrowIfNull(objects);
            var name = PropertyName(link);
            Dictionary<(ILinkedObjectLoader Loader, Type Type), (HashSet<Guid> Ids, List<(T Holder, IPropertySchema Link, Guid Id)> Holders)>? reads = null;
            foreach (var obj in objects)
            {
                if (obj is null)
                    continue;
                var property = obj.LinkProperty(name);
                if (obj.HeldUnloadedLinkID(property) is not Guid id)
                    continue;
                var key = (obj.LinkLoaderFor(property), property.Type);
                reads ??= [];
                if (!reads.TryGetValue(key, out var read))
                    reads[key] = read = ([], []);
                read.Ids.Add(id);
                read.Holders.Add((obj, property, id));
            }
            if (reads is null)
                return;
            foreach (var ((loader, type), (ids, holders)) in reads)
            {
                var found = await loader.LoadLinkedObjectsAsync(type, ids, cancellationToken).ConfigureAwait(false);
                foreach (var (holder, property, id) in holders)
                    if (found.TryGetValue(id, out var entity))
                        holder.OfferLinkedObject(property, id, entity);
            }
        }

        /// <summary>The name of the property <paramref name="link"/> reads off its parameter.</summary>
        private static string PropertyName<T, TLink>(Expression<Func<T, TLink?>> link)
        {
            ArgumentNullException.ThrowIfNull(link);
            var body = link.Body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert ? convert.Operand : link.Body;
            return body is MemberExpression { Expression: ParameterExpression } member
                ? member.Member.Name
                : throw new ArgumentException($"'{link}' does not read a property of its parameter. Name the reference itself, as in x => x.Keeper.", nameof(link));
        }
    }
}
