using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using TFM.Nucleus.Data;

namespace TFM.Nucleus
{
    public interface IPropertySchema
    {
        public PropertyInfo PropertyInfo { get; }
        public FieldInfo? BackingField { get; }
        public IDatabaseColumnAttribute? DatabaseColumnAttribute { get; }
        public MethodInfo? Getter { get; }
        public MethodInfo? Setter { get; }
        [Obsolete("Created the v1 child collection of a [LinkedChildCollection] property, which no longer exists. It always throws.")]
        public object? Create(object? thisObj);
        //internal Func<object, object> privateGetter { get; }
        //internal Action<object, object> privateSetter { get; }
        //internal Func<object, object> rawGetter { get; }
        //internal Action<object, object> rawSetter { get; }

        public bool CanRead { get; }
        public bool CanWrite { get; }
        public bool RetrieveOnDemand { get; }
        public bool SuppressLogging { get; }
        public bool AbbreviatedLogging { get; }

        /// <summary>
        /// The property's values are logged in full, however long. Without it a value is cut to
        /// <see cref="PropertyChange.CappedLength"/> characters wherever a change is written out.
        /// </summary>
        public bool DetailedLogging => false;
        public bool LinkWhenLogging { get; }

        public bool IsLinkedObject { get; }
        public bool ForceLinkedSave { get; }

        /// <summary>The child type of a NucleusChildCollection property; null for any other property.</summary>
        public Type? ChildType { get; }

        /// <summary>The [Deletable] declared on the property itself, if any. Only a child collection may carry one.</summary>
        public DeletableAttribute? DeleteDeclaration => null;

        /// <summary>
        /// For a child collection, true when removing a stored child and saving the parent
        /// deletes the child's row. Declared by [Deletable] on the child type, on this property,
        /// or on the parent or any owner above it. False for any other property.
        /// </summary>
        public bool DeletesRemovedChildren => false;

        /// <summary>
        /// For a child collection marked [RetrieveOnDemand]: a parent load leaves its rows out
        /// and the collection loads them the first time it is read.
        /// </summary>
        public bool IsLazyChildCollection => false;

        /// <summary>True for a <c>NucleusLinkedCollection</c> property.</summary>
        public bool IsLinkedCollection => false;

        /// <summary>The many type of a <c>NucleusLinkedCollection</c> property; null for any other property.</summary>
        public Type? LinkedType => null;

        /// <summary>
        /// For a <c>NucleusLinkedCollection</c> property, the many type's key property its
        /// <c>[LinkedBy]</c> names; null for any other property.
        /// </summary>
        public string? LinkedByPropertyName => null;
        public bool IsParentObject { get; }
        public string? ParentIDPropertyName { get; }
        public Type Type { get; }
        protected internal Type DBWriteType { get; }

        public string Name { get; }


        public bool IsDBColumn { get; }
        [Obsolete("Set for a [ParentObject] property and read by nothing.")]
        public bool SkipOnDbRead { get; }
        public bool IsOverridden { get; }

        /// <summary>The column's text is indexed for full-text search where the provider supports it.</summary>
        public bool IsFullTextSearch { get; }

        /// <summary>The column gets an index of its own.</summary>
        public bool IsIndexed { get; }
        public bool IsUnique { get; }
        public IObjectSchema? ChildSchema { get; }
        public IObjectSchema? ObjectSchema { get; }

        public object? GetValue(ICoreObject? obj);
        public object? GetDBValue(ICoreObject? obj);
        public object? GetDBValue(ICoreObject? obj, object? rawValue);

        public void SetValue(object? obj, object? value);
    }
}
