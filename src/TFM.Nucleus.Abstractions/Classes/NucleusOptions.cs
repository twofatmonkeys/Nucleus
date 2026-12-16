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

        /// <summary>Write entity change summaries ("Updated X from A to B") to the host's logging pipeline on save/delete.</summary>
        public bool EnableAuditLogging { get; set; } = true;

        /// <summary>The level entity change summaries are written at (category = entity type full name).</summary>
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
    }
}
