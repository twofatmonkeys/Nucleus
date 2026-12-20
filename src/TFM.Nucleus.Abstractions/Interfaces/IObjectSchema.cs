using System.Collections;
using System.Data.Common;
using TFM.Nucleus.Abstractions.Interfaces;


namespace TFM.Nucleus
{
    

    public interface IObjectSchema
    {
        public string Name { get; }
        public string FullName { get; }
        public Type Type { get; }
        public int Priority { get; }
        public bool IsCacheable { get; }

        /// <summary>Hard cache expiry in seconds ([Cacheable] cacheLifetime); 0 = no expiry.</summary>
        public int CacheLifetime { get; }

        /// <summary>Serve-stale-while-revalidate interval in seconds ([Cacheable] refreshInterval); 0 = disabled.</summary>
        public int CacheRefreshInterval { get; }
        public bool IsDatabaseEnabled { get; }

        public bool HasParentObject { get; }
        public IPropertySchema? ParentObjectProperty { get; }
        public bool HasLinkedObjects { get; }
        public bool HasNucleusChildCollections { get; }

        /// <summary>True when the type has an enum property stored as its name (<c>EnumAsText</c>), so a loaded text value may be an enum's.</summary>
        public bool HasEnumsStoredAsText => false;
        public bool SuppressLogging { get; }

        /// <summary>
        /// True when the type itself carries an enabled [Deletable], so its rows can be deleted
        /// directly. A type deletable only through its owner is false here.
        /// </summary>
        public bool IsDeletable { get; }

        /// <summary>The delete behavior declared by the type's own [Deletable]; meaningful only when IsDeletable.</summary>
        public DeleteBehavior DeleteBehavior { get; }

        /// <summary>
        /// True when the type's rows can be deleted as part of their owner's graph: removed from
        /// their collection, or cascaded when an owner is deleted. Declared by [Deletable] on the
        /// type, on its collection property, or on any owner above it.
        /// </summary>
        public bool IsDeletableThroughParent => IsDeletable;

        /// <summary>
        /// How the type's rows are deleted wherever they are deleted from: the type's own
        /// [Deletable] behaviour, else the nearest declaration above it that enables deleting
        /// them, else hard. A soft behaviour gives the table the soft-delete columns.
        /// </summary>
        public DeleteBehavior EffectiveDeleteBehavior => DeleteBehavior;

        public bool Check();
        public IPropertySchema GetProperty(string propertyName);

        /// <summary>Returns null instead of throwing when the property is not part of the schema.</summary>
        public IPropertySchema? TryGetProperty(string propertyName);
        public Guid[] GetLinkedIDsForLogging(object obj);
        //public IPropertySchema? ParentProperty { get; }
        //public Guid GetParentID(object childObj);
        //public ICoreObject? GetParentObject(object childObj);
        public IEnumerable<ICoreObject> GetLinkedObjects(ICoreObject obj);

        //public IPropertySchema ParentIDProperty { get; }
        //public string ParentIDPropertyName { get; }
        public IPropertySchema[]? LinkedObjectProperties { get; }

        public IPropertySchema[]? NucleusChildCollectionProperties { get; }
        public IObjectSchema[]? LinkedObjectSchemas { get; }

        //public IPropertySchema[]? ChildObjectCollections { get; }
        //public IObjectSchema? ParentObjectSchema { get; }

        //public ISqlSchema? SqlSchema { get; }
        public IPropertySchema[] AllProperties { get; }
        public IPropertySchema[] AllDBColumns { get; }
        /// <summary>The child collection property holding <paramref name="type"/>; null when there is none.</summary>
        public IPropertySchema? TryGetChildCollectionProperty(Type type);

        /// <summary>
        /// The child collection property holding <paramref name="type"/>, in the shape a Try
        /// method has: false, and null, when there is none.
        /// </summary>
        public bool TryGetChildCollectionProperty(Type type, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IPropertySchema? property)
        {
            property = TryGetChildCollectionProperty(type);
            return property is not null;
        }

        /// <summary>
        /// The <c>NucleusLinkedCollection</c> properties: <see cref="LinkedCollectionProperties"/>
        /// under the name its child collection counterpart has.
        /// </summary>
        public IPropertySchema[] NucleusLinkedCollectionProperties => LinkedCollectionProperties;

        /// <summary>True when the type has <c>NucleusLinkedCollection</c> properties.</summary>
        public bool HasLinkedCollections => false;

        /// <summary>The type's <c>NucleusLinkedCollection</c> properties; empty when it has none.</summary>
        public IPropertySchema[] LinkedCollectionProperties => [];

        /// <summary>
        /// The many type's key property a linked collection is loaded and kept by: the property its
        /// <c>[LinkedBy]</c> names, checked once (a stored, indexed <c>Guid</c>, <c>Guid?</c> or
        /// <c>[LinkedObject]</c> of this type). Throws for a declaration that breaks those rules.
        /// </summary>
        public IPropertySchema GetLinkedCollectionKey(IPropertySchema collection) =>
            throw new NotSupportedException($"{GetType().Name} has no linked collections.");

        /// <summary>
        /// The name of the first <c>[TableIndex]</c> on the type (by name) that serves a lookup by
        /// <paramref name="property"/> alone on every engine, or null when none does. An index
        /// serves it when the property is its first key and it is not a unique index of several
        /// keys: a unique index covers only rows whose keys are all set where the engine filters
        /// it, so a lookup by the first key alone cannot use it. A column such an index covers needs
        /// no index of its own: a foreign key or a child's parent column gets none, and a linked
        /// collection's key counts as indexed.
        /// </summary>
        public string? GetCoveringTableIndex(IPropertySchema property) => GetCoveringTableIndex(property, uniqueIndexesFiltered: true);

        /// <summary>
        /// The name of the first <c>[TableIndex]</c> on the type (by name) that serves a lookup by
        /// <paramref name="property"/> alone, on an engine that filters its unique indexes to rows
        /// whose keys are all set (<paramref name="uniqueIndexesFiltered"/>) or on one whose unique
        /// indexes hold every row, where a unique index of several keys serves its first key too.
        /// </summary>
        public string? GetCoveringTableIndex(IPropertySchema property, bool uniqueIndexesFiltered)
        {
            ArgumentNullException.ThrowIfNull(property);
            string? covering = null;
            foreach (var index in DeclaredTableIndexes(Type))
                if (index.Keys.Length > 0
                    && index.Keys[0] == property.Name
                    && (!uniqueIndexesFiltered || !index.Unique || index.Keys.Length == 1)
                    && (covering is null || string.CompareOrdinal(index.Name, covering) < 0))
                    covering = index.Name;
            return covering;
        }

        /// <summary>
        /// A type's [TableIndex] declarations, inherited ones included, read once per type: every
        /// column of every table schema built asks, and reading attributes allocates them anew.
        /// </summary>
        private static TFM.Nucleus.Data.TableIndexAttribute[] DeclaredTableIndexes(Type type) =>
            _declaredTableIndexes.GetOrAdd(type, static t =>
                (TFM.Nucleus.Data.TableIndexAttribute[])t.GetCustomAttributes(typeof(TFM.Nucleus.Data.TableIndexAttribute), inherit: true));

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, TFM.Nucleus.Data.TableIndexAttribute[]> _declaredTableIndexes = new();

        public Task<IDictionary> Extract(DbDataReader reader, CancellationToken token);

        public IObjectSchema GetObjectSchema(Type type);
        public IObjectSchema GetObjectSchema<T>();
    }

    public interface IObjectSchemaCollection : IEnumerable<IObjectSchema>
    {
        public IObjectSchema this[string name] { get; }
        public IObjectSchema this[Type type] { get; }
        public bool Contains(string name);
        public bool Contains(Type type);
    }
}
