using System.Globalization;

namespace TFM.Nucleus
{
    /// <summary>
    /// One property a save is about to write: its stored value and the value it is changing to.
    /// <see cref="ICoreObject.PendingChanges"/> lists them, which is what the audit summary and
    /// the object log are built from. A new object's are its initial values, each from null.
    /// </summary>
    /// <param name="Property">The property's name.</param>
    /// <param name="From">The stored value, or null for a new object or a value that was unset.</param>
    /// <param name="To">The value being written.</param>
    /// <param name="Abbreviated">
    /// True for an <c>[AbbreviatedLogging]</c> property: that it changed may be recorded, its values
    /// may not. <see cref="From"/> and <see cref="To"/> still hold them, for code that is not a log.
    /// </param>
    public sealed record PropertyChange(string Property, object? From, object? To, bool Abbreviated)
    {
        /// <summary>
        /// The most characters of a value a log records, unless the property or its type is
        /// <c>[DetailedLogging]</c>: past it the value is cut, and its full length noted.
        /// </summary>
        public const int CappedLength = 250;

        /// <summary>
        /// True for a <c>[DetailedLogging]</c> property, or a property of a <c>[DetailedLogging]</c>
        /// type: its values are logged in full, however long.
        /// </summary>
        public bool Detailed { get; init; }

        /// <summary>
        /// A value as a log records it: whole when it is <see cref="CappedLength"/> characters or
        /// fewer, or when <paramref name="detailed"/>; otherwise its first <see cref="CappedLength"/>
        /// characters and its length, as in <c>"&lt;p&gt;Welcome to the... (2,345 chars)"</c>.
        /// </summary>
        public static string Cap(string value, bool detailed = false)
        {
            ArgumentNullException.ThrowIfNull(value);
            return detailed || value.Length <= CappedLength
                ? value
                : string.Concat(value.AsSpan(0, CappedLength), "... (", value.Length.ToString("N0", CultureInfo.InvariantCulture), " chars)");
        }

        /// <summary>
        /// The change as an audit summary words it: "updated Name from Brenda", "set Name",
        /// "removed Brenda from Name" or "cleared Name", with a long value capped as
        /// <see cref="Cap"/> says. An abbreviated change says only that the property changed
        /// ("updated Notes to a new value", "cleared value from Notes"), never its values.
        /// </summary>
        public override string ToString()
        {
            if (Abbreviated)
                return To == null ? $"cleared value from {Property}" : $"updated {Property} to a new value";
            if (To == null)
                return From != null ? $"removed {Shown(From)} from {Property}" : $"cleared {Property}";
            return From != null ? $"updated {Property} from {Shown(From)}" : $"set {Property}";
        }

        private string Shown(object value) => Cap(value.ToString() ?? "", Detailed);
    }
}
