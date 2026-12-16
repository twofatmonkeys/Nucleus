using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Reflection;
using TFM.Nucleus;


namespace TFM.Nucleus
{
    /// <summary>
    /// Fills the application name and version a caller left unset from the entry assembly: its
    /// simple name, and its informational version (without build metadata) or else its assembly
    /// version.
    /// </summary>
    internal sealed class AppIdentityFromEntryAssembly(Assembly? entryAssembly) : Microsoft.Extensions.Options.IPostConfigureOptions<NucleusOptions>
    {
        private readonly string _name = entryAssembly?.GetName().Name ?? "InvalidAssembly";
        private readonly string _version = VersionOf(entryAssembly);

        public void PostConfigure(string? name, NucleusOptions options)
        {
            if (string.IsNullOrWhiteSpace(options.AppName))
                options.AppName = _name;
            if (string.IsNullOrWhiteSpace(options.AppVersion))
                options.AppVersion = _version;
        }

        internal static string VersionOf(Assembly? assembly)
        {
            var informational = assembly?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                // "1.2.3+commit" carries build metadata after the plus; the version is what precedes it.
                var plus = informational.IndexOf('+');
                return plus > 0 ? informational[..plus] : informational;
            }
            return assembly?.GetName().Version?.ToString() ?? "0.0.0.1";
        }
    }

}

namespace Microsoft.Extensions.DependencyInjection
{
    /// <summary>
    /// Registers Nucleus. In this namespace like every other Nucleus registration, so a file that
    /// can name <see cref="IServiceCollection"/> can call it.
    /// </summary>
    public static class NucleusServiceExtensions
    {
        /// <summary>
        /// Registers Nucleus with a writable schema, and the application's name and version read
        /// from the entry assembly.
        /// </summary>
        public static IServiceCollection AddNucleus(this IServiceCollection services) =>
            services.AddNucleus(options => options.ReadOnlySchema = false);

        /// <summary>
        /// Registers Nucleus with the given options. <see cref="NucleusOptions.AppName"/> and
        /// <see cref="NucleusOptions.AppVersion"/> keep the values set here; one left unset is
        /// read from the entry assembly, so a provider always has an application name.
        /// </summary>
        public static IServiceCollection AddNucleus(this IServiceCollection services, Action<NucleusOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            services.Configure(configure);
            // Read once, at registration. TryAddEnumerable, so a repeat call adds no second copy.
            services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Options.IPostConfigureOptions<NucleusOptions>>(
                new AppIdentityFromEntryAssembly(Assembly.GetEntryAssembly())));
            // TryAdd, so that calling AddNucleus twice does not register the services twice.
            services.TryAddSingleton<IObjectSchemaProvider, ObjectSchemaProvider>();
            services.TryAddSingleton<INucleusServiceProvider, NucleusServiceProvider>();
            AddObjectLog(services);
            return services;
        }

        /// <summary>
        /// The object log, on by default (<see cref="NucleusOptions.EnableObjectLog"/>). One
        /// instance under both of its contracts: <see cref="IObjectLog"/> for the application and
        /// <see cref="IObjectLogSink"/> for the data manager, which attaches itself to it.
        /// </summary>
        private static void AddObjectLog(IServiceCollection services)
        {
            // Created by the container, so the container disposes it, which writes what is queued.
            services.TryAddSingleton(sp => new ObjectLogWriter(
                sp.GetService<Microsoft.Extensions.Options.IOptions<NucleusOptions>>()?.Value ?? new NucleusOptions(),
                UserProviderFrom(sp),
                sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("TFM.Nucleus.ObjectLog")));
            services.TryAddSingleton<IObjectLogSink>(sp => sp.GetRequiredService<ObjectLogWriter>());
            services.TryAddSingleton<IObjectLog>(sp =>
            {
                // The manager first: it builds the providers, then takes the log, so the container
                // disposes the log, writing what is queued, before the providers it writes through.
                var manager = sp.GetService<TFM.Nucleus.Data.IObjectDataManager>();
                var log = sp.GetRequiredService<ObjectLogWriter>();
                // The manager attaches itself when it is built; one registered in its place is
                // attached here, so the log can still be read and written through it.
                if (manager != null)
                    log.Attach(manager);
                return log;
            });
        }

        /// <summary>
        /// The application's user provider, looked up when the log first needs it rather than
        /// when the log is built, and kept. One the container cannot hand to a singleton (a
        /// scoped registration under scope validation) gives entries no user rather than failing.
        /// </summary>
        private static Func<IUserProvider?> UserProviderFrom(IServiceProvider services)
        {
            IUserProvider? resolved = null;
            var looked = false;
            return () =>
            {
                if (!looked)
                {
                    // Marked first: a lookup that throws is reported once by the log, not repeated on every save.
                    looked = true;
                    resolved = services.GetService<IUserProvider>();
                }
                return resolved;
            };
        }

        /// <summary>
        /// Opt-in: persists host application log entries (at or above NucleusOptions.LogEntityMinimumLevel)
        /// into the Nucleus-managed NucleusLogEntry table via the logging pipeline.
        /// </summary>
        public static IServiceCollection AddNucleusLogging(this IServiceCollection services)
        {
            // TryAddEnumerable keyed on the implementation type: ILoggerProvider is a collection
            // service, so a plain Add would register a second provider on a repeat call and
            // persist every log line twice.
            // The factory is typed to the implementation, not to ILoggerProvider: TryAddEnumerable
            // dedupes on the implementation type and rejects a descriptor whose implementation type
            // is indistinguishable from the service type.
            services.TryAddEnumerable(
                ServiceDescriptor.Singleton<Microsoft.Extensions.Logging.ILoggerProvider, NucleusLoggerProvider>(sp =>
                    new NucleusLoggerProvider(
                        sp.GetService<Microsoft.Extensions.Options.IOptions<NucleusOptions>>()?.Value)));
            return services;
        }
    }
}
