using System.Text;
using TFM.Nucleus.Data;

namespace TFM.Nucleus
{
    /// <summary>What an object log entry records.</summary>
    public enum ObjectLogKind
    {
        /// <summary>A row was inserted. <see cref="NucleusObjectLogging.ChangesJson"/> holds its initial values.</summary>
        Created = 0,

        /// <summary>A row's columns were updated. <see cref="NucleusObjectLogging.ChangesJson"/> holds each change.</summary>
        Updated = 1,

        /// <summary>A row was deleted, directly or by a predicate, with the rows it owns.</summary>
        Deleted = 2,

        /// <summary>A stored child was removed from its owner's collection, and the save deleted it.</summary>
        Removed = 3,

        /// <summary>An entry the application wrote itself through <see cref="IObjectLog.Write"/>.</summary>
        Note = 4,
    }

    /// <summary>
    /// One entry of the object log: a change a save, a delete or a committed context made to one
    /// object, or a note the application wrote, with who made it and the objects it concerns.
    /// The log is written in the background once the change has committed, and read through
    /// <see cref="IObjectLog.LoadHistoryAsync"/>. It is never deleted by Nucleus and never logs
    /// itself.
    /// </summary>
    [DatabaseTable("tbl_ObjectLog")]
    [OptionalTable]
    [SuppressLogging]
    public class NucleusObjectLogging : CoreObject<NucleusObjectLogging>
    {
        /// <summary>
        /// When the change was recorded (at the commit of a manager save or delete, or when a caller's
        /// context saved it), or the note was written: not when the entry reached the database.
        /// </summary>
        [DatabaseColumn(Indexed = true, IndexDescending = true)]
        public DateTimeOffset EntryTime { get => GetValue<DateTimeOffset>(); set => SetValue(value); }

        [DatabaseColumn]
        public ObjectLogKind Kind { get => GetValue<ObjectLogKind>(); set => SetValue(value); }

        /// <summary>The full name of the type of the object the entry is about. Null for a note.</summary>
        [DatabaseColumn(ColumnDataType.Unicode, 400)]
        public string? ObjectType { get => GetValue<string>(); set => SetValue(value); }

        /// <summary>The ID of the object the entry is about. Null for a note.</summary>
        [DatabaseColumn(Indexed = true)]
        public Guid? ObjectID { get => GetValue<Guid?>(); set => SetValue(value); }

        /// <summary>The entry as a sentence: "Updated Monkey - {id}, updated Name from Brenda."</summary>
        [DatabaseColumn(ColumnDataType.Unicode, -1)]
        public string? Entry { get => GetValue<string>(); set => SetValue(value); }

        /// <summary>
        /// The changes as JSON, for a history to show as a table: an array of
        /// <c>{"property":"Name","from":"Brenda","to":"Bruce"}</c>, with
        /// <c>"abbreviated":true</c> and no values for an <c>[AbbreviatedLogging]</c> property.
        /// Null for a delete, a removal and a note.
        /// </summary>
        [DatabaseColumn(ColumnDataType.Unicode, -1)]
        public string? ChangesJson { get => GetValue<string>(); set => SetValue(value); }

        /// <summary>The <see cref="IUser.ID"/> of the signed-in user who made the change. Null when nobody was signed in.</summary>
        [DatabaseColumn]
        public Guid? UserID { get => GetValue<Guid?>(); set => SetValue(value); }

        /// <summary>
        /// The user's <see cref="IUser.DisplayName"/> when the change was made, kept so the history
        /// still names someone who has since left. <see cref="UserID"/> is who it was.
        /// </summary>
        [DatabaseColumn(ColumnDataType.Unicode, 200)]
        public string? UserName { get => GetValue<string>(); set => SetValue(value); }

        /// <summary>The user's <see cref="IUser.IpAddress"/> when the change was made, or null.</summary>
        [DatabaseColumn(ColumnDataType.Unicode, 45)]
        public string? IpAddress { get => GetValue<string>(); set => SetValue(value); }

        /// <summary>The application that made the change: <see cref="NucleusOptions.AppName"/>.</summary>
        [DatabaseColumn(ColumnDataType.Unicode, 200)]
        public string? AppName { get => GetValue<string>(); set => SetValue(value); }

        /// <summary>The version of the application that made the change: <see cref="NucleusOptions.AppVersion"/>.</summary>
        [DatabaseColumn(ColumnDataType.Unicode, 100)]
        public string? AppVersion { get => GetValue<string>(); set => SetValue(value); }

        /// <summary>
        /// The objects the entry concerns: the object itself, each owner above it, the objects
        /// its <c>[LinkWhenLogging]</c> properties hold, and, for a note, the objects it was
        /// written about. A history of any of them finds the entry.
        /// </summary>
        public NucleusChildCollection<NucleusObjectLogLink, NucleusObjectLogging> LinkedObjects =>
            GetChildCollection<NucleusObjectLogLink, NucleusObjectLogging>();

        public override string ToString()
        {
            var sb = new StringBuilder().Append(EntryTime.ToString("u")).Append(' ').Append(Kind);
            if (UserName != null)
                sb.Append(" by ").Append(UserName);
            return sb.Append(": ").Append(Entry).ToString();
        }
    }

    /// <summary>An object an <see cref="NucleusObjectLogging"/> entry concerns, by type and ID.</summary>
    [DatabaseTable("tbl_ObjectLogLink")]
    [OptionalTable]
    [SuppressLogging]
    public class NucleusObjectLogLink : CoreChildObject<NucleusObjectLogLink, NucleusObjectLogging>
    {
        /// <summary>The full name of the object's type.</summary>
        [DatabaseColumn(ColumnDataType.Unicode, 400)]
        public string? LinkedObjectType { get => GetValue<string>(); set => SetValue(value); }

        [DatabaseColumn(Indexed = true)]
        public Guid LinkedObjectID { get => GetValue<Guid>(); set => SetValue(value); }

        public override string ToString() => $"{LinkedObjectType} - {LinkedObjectID}";
    }

    /// <summary>
    /// The object log: the persisted history of the changes Nucleus saves and deletes, and of the
    /// notes an application writes beside them. Registered by <c>AddNucleus()</c>, and given to the manager by <c>AddNucleusData()</c>; turned off
    /// with <see cref="NucleusOptions.EnableObjectLog"/>.
    /// </summary>
    /// <remarks>
    /// Entries are queued in memory and written in the background, so a save never waits for the
    /// log and a failure of the log never reaches the save. The cost is that entries still
    /// queued when the process stops abruptly are lost.
    /// </remarks>
    public interface IObjectLog
    {
        /// <summary>
        /// True while entries are being kept: the log is switched on and its tables are in the
        /// database. A read-only schema that lacks the tables turns it off.
        /// </summary>
        bool IsEnabled { get; }

        /// <summary>
        /// Queues a note about the given objects, written as the signed-in user, and returns at
        /// once. Each object that is not null and not new is linked, with what its
        /// <c>[LinkWhenLogging]</c> properties hold, so the note shows in their histories. Does
        /// nothing while the log is off.
        /// </summary>
        void Write(string entry, params ICoreObject?[] links);

        /// <summary>
        /// One page of the history of <paramref name="obj"/>, newest first: every entry linked to
        /// it, which includes the changes to the children it owns, to the objects that name it in
        /// a <c>[LinkWhenLogging]</c> property, and the notes written about it. Each entry comes
        /// with its <see cref="NucleusObjectLogging.LinkedObjects"/>. Reads whether or not the log is on.
        /// </summary>
        Task<IReadOnlyList<NucleusObjectLogging>> LoadHistoryAsync(ICoreObject obj, int pageIndex = 0, int pageSize = 50,
            CancellationToken cancellationToken = default);

        /// <summary>Waits until every entry queued before the call has been written, or dropped because it could not be.</summary>
        Task FlushAsync(CancellationToken cancellationToken = default);
    }
}
