using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using TFM.Nucleus;
using TFM.Nucleus.Data;

namespace Microsoft.Extensions.DependencyInjection
{
    public static class NucleusDataServiceExtensions
    {
        /// <summary>
        /// Registers the provider-neutral data services: the provider registry (routing entity
        /// types to their registered providers) and the object data manager, which reports its
        /// changes to the object log <c>AddNucleus()</c> registers. Call alongside AddNucleus() and
        /// one or more provider registrations.
        /// </summary>
        public static IServiceCollection AddNucleusData(this IServiceCollection services)
        {
            services.TryAddSingleton<IDataProviderRegistry>(sp =>
                new DataProviderRegistry(sp.GetServices<IDataProvider>()));
            services.TryAddSingleton<IObjectDataManager>(sp =>
            {
                var options = sp.GetService<Microsoft.Extensions.Options.IOptions<NucleusOptions>>()?.Value;
                if (options?.BypassUserRegistration != true && !IsRegistered<IUserProvider>(sp))
                    throw new UserProviderNotRegisteredException();
                var manager = new ObjectDataManager(
                    sp.GetRequiredService<IDataProviderRegistry>(),
                    sp.GetRequiredService<IObjectSchemaProvider>(),
                    sp.GetService<ILogger<ObjectDataManager>>(),
                    sp.GetService<ILoggerFactory>(),
                    options)
                {
                    // Resolved after the registry, so the container disposes it, writing what is
                    // queued, before the providers it writes through.
                    ObjectLog = sp.GetService<IObjectLogSink>(),
                };
                // Publish the ambient runtime so the static CoreObject API routes through DI.
                NucleusRuntime.Current = manager;
                return manager;
            });
            return services;
        }

        /// <summary>
        /// Whether the container has a registration for <typeparamref name="T"/>, asked without
        /// resolving it, so a scoped registration counts though the root cannot hand it out. A
        /// container that cannot answer is asked to resolve it; a refusal of the scope means it is there.
        /// </summary>
        private static bool IsRegistered<T>(IServiceProvider services) where T : class
        {
            if (services.GetService<IServiceProviderIsService>() is { } registrations)
                return registrations.IsService(typeof(T));
            try
            {
                return services.GetService<T>() != null;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }
}
