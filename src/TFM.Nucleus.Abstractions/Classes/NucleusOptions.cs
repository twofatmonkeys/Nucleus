using Microsoft.Extensions.Logging;

namespace TFM.Nucleus
{
    public class NucleusOptions
    {
        public bool ReadOnlySchema { get; set; } = true;

        /// <summary>
        /// The application's name: reported to the database server as the connection's
        /// application name and written on persisted log entries. Left unset, registration reads
        /// it from the entry assembly.
        /// </summary>
        public string? AppName { get; set; }

        /// <summary>
        /// The application's version, written on persisted log entries. Left unset, registration
        /// reads it from the entry assembly: its informational version, or else its assembly version.
        /// </summary>
        public string? AppVersion { get; set; }

        /// <summary>
        /// Where the application-level change summaries ("Updated Name from A to B", written to the
        /// host's <c>ILogger</c> when a save commits) go. True: to a category named for each entity
        /// type, at <see cref="AuditLogLevel"/>, so a host can route or filter them per type. False:
        /// under the <c>ObjectDataManager</c> category, at Information. They are written either way;
        /// to silence them, filter the category in the host's logging configuration. This is not the
        /// object log, the persisted history in <c>tbl_ObjectLog</c>, which
        /// <see cref="EnableObjectLog"/> turns on and off.
        /// </summary>
        public bool EnableAuditLogging { get; set; } = true;

        /// <summary>
        /// The level the change summaries are written at under <see cref="EnableAuditLogging"/>, in
        /// each entity type's own category (its full name). Errors keep their level.
        /// </summary>
        public LogLevel AuditLogLevel { get; set; } = LogLevel.Information;

        /// <summary>
        /// Keep the object log: every create, update and delete a manager save, delete or context
        /// commits is written, in the background, to the <c>tbl_ObjectLog</c> table with who made it,
        /// so an application can show an object's history. On by default; set false to opt out.
        /// </summary>
        public bool EnableObjectLog { get; set; } = true;

        /// <summary>
        /// Start without an <see cref="IUserProvider"/>. Without this, resolving the data manager
        /// that <c>AddNucleusData()</c> registers throws <see cref="UserProviderNotRegisteredException"/>
        /// when the application has registered none, because nothing Nucleus records could then say
        /// who made a change. Set it for an application with no users to name: a background service,
        /// a tool. Its object log entries are written without a user. False by default.
        /// </summary>
        public bool BypassUserRegistration { get; set; }

        /// <summary>Minimum level for host log entries persisted by the Nucleus logger provider (AddNucleusLogging).</summary>
        public LogLevel LogEntityMinimumLevel { get; set; } = LogLevel.Warning;

        /// <summary>
        /// What happens when a <c>[LinkedObject]</c> the load did not include is first read, on the
        /// synchronous path, on one of several rows of a load that hold it. Nucleus reads it for
        /// every such row in one query whatever this says; a listing that reads it should still
        /// <c>Include</c> it, which reads it in the load's own round trip. <see cref="LazyLinkReadPolicy.Warn"/>
        /// by default. A reference to a <c>[Cacheable]</c> type, a child's parent and an explicit
        /// <c>LoadLinkAsync</c> are never reported.
        /// </summary>
        public LazyLinkReadPolicy LazyLinkReads { get; set; } = LazyLinkReadPolicy.Warn;
    }

    /// <summary>What a read of a <c>[LinkedObject]</c> the load did not include does (<see cref="NucleusOptions.LazyLinkReads"/>).</summary>
    public enum LazyLinkReadPolicy
    {
        /// <summary>Reads it, for every row of the load in one query, and says nothing.</summary>
        Allow,

        /// <summary>Reads it as <see cref="Allow"/> does, and logs a warning once per type and property.</summary>
        Warn,

        /// <summary>Throws <see cref="LinkNotIncludedException"/> instead of reading it, so a missing <c>Include</c> fails a test.</summary>
        Throw,
    }

    /// <summary>
    /// A <c>[LinkedObject]</c> the load did not include was read on one of several rows of the load
    /// that hold it, under <see cref="LazyLinkReadPolicy.Throw"/>. Include it in the load.
    /// </summary>
    public class LinkNotIncludedException : NucleusException
    {
        public LinkNotIncludedException(Type entityType, string propertyName, int rows)
            : base($"{entityType?.Name}.{propertyName} was read on a load of {rows} {entityType?.Name} rows that did not include it. " +
                   $"Include it in the load (Include(x => x.{propertyName})), or set NucleusOptions.LazyLinkReads to allow the read.")
        {
            ArgumentNullException.ThrowIfNull(entityType);
            ArgumentNullException.ThrowIfNull(propertyName);
            EntityType = entityType;
            PropertyName = propertyName;
            Rows = rows;
        }

        /// <summary>The type whose property was read.</summary>
        public Type EntityType { get; }

        /// <summary>The <c>[LinkedObject]</c> property that was read.</summary>
        public string PropertyName { get; }

        /// <summary>How many rows of the load hold an unread reference in the property.</summary>
        public int Rows { get; }
    }
}
