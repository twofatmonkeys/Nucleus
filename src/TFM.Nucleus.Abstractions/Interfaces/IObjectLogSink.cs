using System.ComponentModel;
using TFM.Nucleus.Data;

namespace TFM.Nucleus
{
    /// <summary>
    /// The object log as the data manager reports to it: the manager asks it for entries while
    /// the objects still hold what changed, holds them until the work commits, then hands them
    /// back to be written as entities of <see cref="EntryType"/>. Registered by
    /// <c>AddNucleus()</c>; application code uses <c>IObjectLog</c> instead.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public interface IObjectLogSink
    {
        /// <summary>The entity type entries are written as. The manager checks that the provider that stores it has its table.</summary>
        Type EntryType { get; }

        /// <summary>True while entries are kept. The manager asks for none while it is false.</summary>
        bool IsEnabled { get; }

        /// <summary>The manager entries are written and read through. The first one attached is kept.</summary>
        void Attach(IObjectDataManager manager);

        /// <summary>
        /// The provider that stores <see cref="EntryType"/> cannot keep entries: none stores it, or
        /// a read-only schema started without its table. The log turns itself off and says why, once.
        /// </summary>
        void StoreUnavailable(string reason);

        /// <summary>The entries for what a save of <paramref name="roots"/> wrote and removed, or null when there are none.</summary>
        IReadOnlyList<IObjectLogEntry>? CaptureSave(IEnumerable<ICoreObject?> roots);

        /// <summary>The entries for a delete of <paramref name="objects"/>, or null when there are none.</summary>
        IReadOnlyList<IObjectLogEntry>? CaptureDeleted(IReadOnlyList<ICoreObject> objects);

        /// <summary>
        /// The entries for a delete by predicate of rows of <paramref name="schema"/>'s type: one per
        /// ID, or, when <paramref name="ids"/> is empty, one that says <paramref name="affected"/>
        /// rows went. Null when there are none.
        /// </summary>
        IReadOnlyList<IObjectLogEntry>? CaptureDeleted(IObjectSchema schema, IReadOnlyList<Guid> ids, int affected);

        /// <summary>Queues entries the sink built to be written, once the work they describe has committed. Returns at once.</summary>
        void Enqueue(IReadOnlyList<IObjectLogEntry>? entries);
    }

    /// <summary>
    /// An object log entry as the sink captured it: what changed and who changed it, fixed at the
    /// moment of the change, and built into its entity only when it is written. Opaque to the data
    /// manager, which only holds it until the work commits and hands it back.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public interface IObjectLogEntry
    {
    }
}
