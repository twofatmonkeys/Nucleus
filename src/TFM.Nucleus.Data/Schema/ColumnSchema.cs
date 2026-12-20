using System;

namespace TFM.Nucleus.Data.Schema
{
    /// <summary>
    /// One column of a <see cref="TableSchema"/>, built from a [DatabaseColumn] property: its
    /// name, what it stores (<see cref="Intent"/>), its size facets and its index. Providers map
    /// the intent and facets to their own types; the defaults below are shared so every provider
    /// sizes a column the same way.
    /// </summary>
    public class ColumnSchema : IDataColumnSchema
    {
        /// <summary>Length meaning "no limit".</summary>
        public const int MaxLength = -1;

        /// <summary>
        /// The length of a <see cref="ColumnDataType.Binary"/> column that gives none: SQL Server's
        /// largest bounded binary, so it is never unlimited. Engines whose binary has no length ignore it.
        /// </summary>
        public const int DefaultBoundedBinaryLength = 8000;

        /// <summary>
        /// The physical column: [DatabaseColumn]'s ColumnName, which defaults to the property's
        /// name. Every statement names the column by it; values bind to the entity by
        /// <see cref="PropertyName"/>.
        /// </summary>
        public readonly string ColumnName;
        public readonly IPropertySchema PropertySchema;

        /// <summary>The entity property the column stores.</summary>
        public string PropertyName => PropertySchema.Name;
        public readonly ColumnTypeIntent Intent;

        /// <summary>The CLR type a value of this column is written as.</summary>
        public Type ClrType { get; }

        /// <summary>
        /// The declared length, or the intent's default: 255 for a string, 510 for a Unicode
        /// string, 7 (fractional second digits) for a date and time, unlimited for binary, and
        /// 20 for a decimal, where it is precision plus scale. Null for a type without a length.
        /// </summary>
        public readonly int? DataLength;

        /// <summary>Digits before the point of a decimal: <see cref="DataLength"/> minus <see cref="Scale"/>.</summary>
        public readonly int? Precision;

        /// <summary>Digits after the point of a decimal; 5 unless declared.</summary>
        public readonly int? Scale;

        public readonly bool IsNullable = true;

        /// <summary>The value is kept outside the row by the engine where it supports that.</summary>
        public readonly bool ExternalStorage;

        public readonly bool PrimaryKey;

        /// <summary>The column's text is indexed for full-text search where the provider supports it.</summary>
        public readonly bool FullTextSearch;

        public readonly bool Unique;

        /// <summary>
        /// The column is indexed: declared, or a child's parent column. A parent column that a
        /// [TableIndex] leads with gets no index of its own (<see cref="HasColumnIndex"/>).
        /// </summary>
        public readonly bool Indexed;

        public readonly bool IndexDescending;

        /// <summary>The old name of <see cref="IndexDescending"/>.</summary>
        [Obsolete("Use IndexDescending, the name the attribute and the catalog use.")]
        public readonly bool IndexSortDescending;

        /// <summary>
        /// The column holds a foreign key, which is always indexed: a delete of the row it points
        /// at looks for the rows that point at it, and without an index scans the table.
        /// </summary>
        public bool HasForeignKey { get; internal set; }

        /// <summary>The column's [DatabaseColumn] asks for an index of its own (<c>Indexed = true</c>).</summary>
        public readonly bool IndexDeclared;

        /// <summary>
        /// The [TableIndex] that serves a lookup by this column alone
        /// (<see cref="IObjectSchema.GetCoveringTableIndex(IPropertySchema, bool)"/>), or null. The
        /// index a column would get only because it is a foreign key or a child's parent column is
        /// then not created. Set for every engine when built, and for the provider's engine by
        /// <c>SchemaManager.BuildSchema</c>.
        /// </summary>
        public string? CoveringTableIndex { get; internal set; }

        /// <summary>
        /// True when the column gets an index of its own (plain or unique): declared, unique, or a
        /// foreign key or a child's parent column that no [TableIndex] leads with.
        /// </summary>
        public bool HasColumnIndex => Unique || IndexDeclared || ((Indexed || HasForeignKey) && CoveringTableIndex is null);

        /// <summary>The length is unlimited.</summary>
        public bool IsMax => DataLength == MaxLength;

        /// <summary>A value must be converted on its way to the database (enum, linked object, string value type).</summary>
        public bool RequiresCast { get; }

        /// <summary>
        /// The enum the property holds, a nullable one unwrapped; null for any other type. Worked
        /// out when asked, not kept, so a column of any other type is no larger for it.
        /// </summary>
        public Type? EnumType => TFM.Nucleus.EnumText.EnumTypeOf(PropertySchema.Type);

        /// <summary>
        /// The column holds an enum as its member's name, in text (<c>EnumAsText</c>). Read from the
        /// declaration when asked, so a column of any other type is no larger for it.
        /// </summary>
        public bool EnumAsText => PropertySchema.DatabaseColumnAttribute?.EnumAsText == true && EnumType != null;

        public bool ExistsInDatabase { get; internal set; } = false;
        public bool SchemaMatched { get; internal set; } = false;
        public bool IsCurrent => ExistsInDatabase && SchemaMatched;

        #region IDataColumnSchema
        string IDataColumnSchema.ColumnName => ColumnName;
        bool IDataColumnSchema.IsNullable => IsNullable;
        Type IDataColumnSchema.DataType => PropertySchema.Type;
        IPropertySchema IDataColumnSchema.PropertySchema => PropertySchema;
        #endregion

        public ColumnSchema(IPropertySchema propertySchema, IObjectSchema owner)
        {
            var attr = propertySchema.DatabaseColumnAttribute ?? throw new Exception("PropertySchema does not have a DatabaseColumnAttribute defined.");
            PropertySchema = propertySchema;
            ColumnName = string.IsNullOrWhiteSpace(attr.ColumnName) ? propertySchema.Name : attr.ColumnName;
            Intent = IntentOf(propertySchema);
            DataLength = attr.DataType switch
            {
                // Unlimited, whatever length is given: what LargeBinary means.
                ColumnDataType.LargeBinary => MaxLength,
                ColumnDataType.Binary => attr.DataLength ?? DefaultBoundedBinaryLength,
                _ => attr.DataLength ?? (EnumAsText ? NameLength(EnumType!) : DefaultLength(Intent)),
            };
            Scale = attr.DecimalPlaces ?? DefaultScale(Intent);
            Precision = DataLength - Scale;
            if (DataLength is not null and not MaxLength and <= 0)
                throw new Exception($"Unable to determine the data size of column '{ColumnName}'.");
            ExternalStorage = attr.ExternalStorage;
            // SQL Server keeps externally stored bytes in FILESTREAM, which only an unlimited column can be.
            if (ExternalStorage && attr.DataType == ColumnDataType.Binary && !IsMax)
                throw new InvalidOperationException(
                    $"Property '{propertySchema.Name}' on '{owner.FullName}' is ExternalStorage with a bounded Binary column. " +
                    "Externally stored bytes need an unlimited column: use ColumnDataType.LargeBinary.");
            PrimaryKey = attr.PrimaryKey;
            Unique = attr.Unique;
            FullTextSearch = attr.FullTextSearch;
            // A child's parent column is always indexed: every child load and every cascaded
            // delete filters on it, and without an index each one scans the child table.
            Indexed = attr.Indexed || propertySchema.IsParentObject;
            IndexDeclared = attr.Indexed;
            CoveringTableIndex = owner.GetCoveringTableIndex(propertySchema);
            ClrType = EnumAsText ? typeof(string) : GetClrType(propertySchema);
            RequiresCast = EnumAsText || WillRequireCast(propertySchema);
            IndexDescending = attr.IndexDescending;
#pragma warning disable CS0618 // kept in step for code compiled against the old field
            IndexSortDescending = IndexDescending;
#pragma warning restore CS0618
            // A max-length or externally stored value cannot be an index key on every engine.
            // Fail at schema build with a readable message instead of a raw error inside Update.
            if (HasColumnIndex && (IsMax || ExternalStorage))
                throw new InvalidOperationException(
                    $"Property '{propertySchema.Name}' on '{owner.FullName}' cannot carry Indexed or Unique: " +
                    "a max-length or externally stored column cannot be an index key.");
        }

        public object? GetClrValue(object? value)
        {
            if (!RequiresCast)
                return value;
            if (value == null)
                return null;

            var type = PropertySchema.Type;
            if (EnumAsText)
                return TFM.Nucleus.EnumText.Name(EnumType!, value, $"{PropertySchema.Name}");
            if (type.IsEnum)
                return Enum.ToObject(type, value);
            if (ClrType == typeof(Guid) && value is ICoreObject icoreObj)
                return icoreObj.ID;
            if (ClrType == typeof(string) && value is IDatabaseStringValue dbStr)
                return dbStr.DatabaseStringValue;
            return Convert.ChangeType(value, Nullable.GetUnderlyingType(type) ?? type);
        }

        private static Type GetClrType(IPropertySchema propertySchema)
        {
            var type = propertySchema.Type;
            if (type.IsEnum) return typeof(int);
            if (typeof(ICoreObject).IsAssignableFrom(type)) return typeof(Guid);
            if (typeof(IDatabaseStringValue).IsAssignableFrom(type)) return typeof(string);

            return Nullable.GetUnderlyingType(type) ?? type;
        }

        private static bool WillRequireCast(IPropertySchema propertySchema)
        {
            var propType = propertySchema.Type;
            if (propType.IsEnum)
                return propType != typeof(int);
            if (typeof(ICoreObject).IsAssignableFrom(propType))
                return propType != typeof(Guid);
            if (typeof(IDatabaseStringValue).IsAssignableFrom(propType))
                return propType != typeof(string);
            return false;
        }

        /// <summary>
        /// The value a query compares this column with, as the column stores it: for an enum stored
        /// as its name, the member's name, or a list of them, from an enum, its number or a name;
        /// anything else as it is. A query's value is bound by its column, so the comparison means
        /// what it says whichever form the column takes.
        /// </summary>
        internal object? ToStoredValue(object? value)
        {
            if (!EnumAsText || value is null)
                return value;
            if (value is System.Collections.IEnumerable list and not string)
            {
                var names = new System.Collections.Generic.List<object?>();
                foreach (var item in list)
                    names.Add(item is null ? null : TFM.Nucleus.EnumText.Name(EnumType!, item, PropertySchema.Name));
                return names;
            }
            return TFM.Nucleus.EnumText.Name(EnumType!, value, PropertySchema.Name);
        }

        /// <summary>The length of an enum's name column: 50, or the longest name rounded up to a step of 50.</summary>
        private static int NameLength(Type enumType)
        {
            var longest = 1;
            foreach (var name in Enum.GetNames(enumType))
                longest = Math.Max(longest, name.Length);
            return (longest + 49) / 50 * 50;
        }

        /// <summary>What a property stores: its declared DataType, or else its CLR type.</summary>
        public static ColumnTypeIntent IntentOf(IPropertySchema propertySchema)
        {
            var dt = propertySchema.DatabaseColumnAttribute!.DataType;
            // An enum stored as its name is text: Unicode when declared so, else ANSI.
            if (propertySchema.DatabaseColumnAttribute.EnumAsText && TFM.Nucleus.EnumText.EnumTypeOf(propertySchema.Type) != null)
                return dt == ColumnDataType.Unicode ? ColumnTypeIntent.UnicodeString : ColumnTypeIntent.AnsiString;
            return dt switch
            {
                ColumnDataType.NotSpecified => IntentOf(propertySchema.Type),
                ColumnDataType.Date => ColumnTypeIntent.Date,
                ColumnDataType.Integer => ColumnTypeIntent.Int32,
                ColumnDataType.Unicode => ColumnTypeIntent.UnicodeString,
                ColumnDataType.Binary or ColumnDataType.LargeBinary => BinaryIntent(propertySchema, dt),
                _ => throw new Exception("Unknown property type '" + dt.ToString() + "' unable to select a  matching sql datatype."),
            };
        }

        /// <summary>A Binary or LargeBinary column, which only a byte[] property can be.</summary>
        private static ColumnTypeIntent BinaryIntent(IPropertySchema propertySchema, ColumnDataType dataType) =>
            propertySchema.Type == typeof(byte[])
                ? ColumnTypeIntent.Binary
                : throw new InvalidOperationException(
                    $"Property '{propertySchema.Name}' is declared ColumnDataType.{dataType}, but it is a {propertySchema.Type.Name}. Binary columns hold a byte[].");

        private static ColumnTypeIntent IntentOf(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(string))
                return ColumnTypeIntent.AnsiString;
            else if (type == typeof(int))
                return ColumnTypeIntent.Int32;
            else if (type == typeof(double))
                return ColumnTypeIntent.Double;
            else if (type == typeof(bool))
                return ColumnTypeIntent.Boolean;
            else if (type == typeof(DateTime))
                return ColumnTypeIntent.DateTime;
            else if (type == typeof(DateTimeOffset))
                return ColumnTypeIntent.DateTimeOffset;
            else if (type == typeof(Guid))
                return ColumnTypeIntent.Guid;
            else if (type == typeof(byte[]))
                return ColumnTypeIntent.Binary;
            else if (type == typeof(decimal))
                return ColumnTypeIntent.Decimal;
            else if (type == typeof(long))
                return ColumnTypeIntent.Int64;
            else if (type.Name.Contains("TFMJsonString"))
                return ColumnTypeIntent.Json;
            else if (type.IsEnum)
                return ColumnTypeIntent.Int32;
            else if (typeof(ICoreObject).IsAssignableFrom(type))
                return ColumnTypeIntent.Guid;
            else if (typeof(IDatabaseStringValue).IsAssignableFrom(type))
                return ColumnTypeIntent.AnsiString;
            throw new Exception("Unknown property type '" + type.Namespace + "." + type.Name + "' unable to select a  matching sql datatype.");
        }

        private static int? DefaultLength(ColumnTypeIntent intent) => intent switch
        {
            ColumnTypeIntent.AnsiString => 255,
            ColumnTypeIntent.UnicodeString => 510,
            ColumnTypeIntent.DateTimeOffset => 7,
            ColumnTypeIntent.DateTime => 7,
            ColumnTypeIntent.Binary => MaxLength,
            ColumnTypeIntent.Decimal => 20,
            _ => null,
        };

        private static int? DefaultScale(ColumnTypeIntent intent) =>
            intent == ColumnTypeIntent.Decimal ? 5 : null;

        public override string ToString()
        {
            return ColumnName ?? "null";
        }
    }
}
