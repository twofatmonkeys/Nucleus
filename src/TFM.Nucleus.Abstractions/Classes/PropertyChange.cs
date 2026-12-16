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
        /// The change as an audit summary words it: "updated Name from Brenda", "set Name",
        /// "removed Brenda from Name" or "cleared Name". An abbreviated change says only that the
        /// property changed ("updated Notes to a new value", "cleared value from Notes"), never
        /// its values.
        /// </summary>
        public override string ToString()
        {
            if (Abbreviated)
                return To == null ? $"cleared value from {Property}" : $"updated {Property} to a new value";
            if (To == null)
                return From != null ? $"removed {From} from {Property}" : $"cleared {Property}";
            return From != null ? $"updated {Property} from {From}" : $"set {Property}";
        }
    }
}
