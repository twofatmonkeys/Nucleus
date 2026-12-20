using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace TFM.Nucleus.Data.Providers
{
    /// <summary>
    /// What the manager is told about the work of a context it handed to a caller, so that work
    /// gets what a manager save gets: the changes audited and the <c>[Cacheable]</c> caches of the
    /// written types evicted, both only once the work has committed. A context a provider hands
    /// out directly has no observer and does neither.
    /// </summary>
    internal interface IContextObserver
    {
        /// <summary>The objects a save has written, before they are marked saved, while what they changed can still be read.</summary>
        void Saving(IEnumerable<ICoreObject?> objects);

        /// <summary>A delete of rows of <paramref name="type"/> has run.</summary>
        void Deleted(Type type);

        /// <summary>
        /// True when the observer records which rows a delete removed. A delete by predicate then
        /// reads the IDs it matches before it runs, which it otherwise does not pay for.
        /// </summary>
        bool RecordsDeletedRows { get; }

        /// <summary>
        /// A delete the caller asked for, of the given objects of <paramref name="type"/>, has run.
        /// Not called for the deletes a save runs for removed children, which the save reports.
        /// </summary>
        void DeletedRows(Type type, IReadOnlyList<ICoreObject> objects);

        /// <summary>
        /// A delete by predicate of rows of <paramref name="type"/> has run. <paramref name="ids"/>
        /// are the rows it matched, read before it ran, unless more than
        /// <see cref="DeletedRowsReadLimit"/> matched, when they are empty and
        /// <paramref name="affected"/> says how many went.
        /// </summary>
        void DeletedRows(Type type, IReadOnlyList<Guid> ids, int affected);

        /// <summary>The most IDs a delete by predicate reads for <see cref="DeletedRows(Type, IReadOnlyList{Guid}, int)"/>.</summary>
        const int DeletedRowsReadLimit = 10_000;

        /// <summary>
        /// What a reference read lazily on the rows the context loads does: the manager's policy.
        /// Null leaves the provider's own.
        /// </summary>
        LinkReadGuard? LinkReads => null;

        /// <summary>The logger an object's changes are audited through, or null for none. What it is given is held until <see cref="Committed"/>.</summary>
        ILogger? AuditLoggerFor(Type type);

        /// <summary>The work reported so far is committed: its transaction committed, or it ran without one.</summary>
        void Committed();

        /// <summary>The work reported so far was rolled back, or its commit failed.</summary>
        void Abandoned();
    }

    /// <summary>A context that reports its work to an <see cref="IContextObserver"/>. A child reports to its root's.</summary>
    internal interface IObservedContext
    {
        IContextObserver? Observer { set; }
    }
}
