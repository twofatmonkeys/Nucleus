using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace TFM.Nucleus
{
    /// <summary>
    /// Names an object and words its changes for a log, the object log and the <c>ILogger</c>
    /// summary alike, while a change is being recorded: inside a save, and on a caller's context
    /// inside its transaction. An entity's <c>ToString()</c> is the application's code, so it is
    /// guarded: one that throws, or that reads a <c>[LinkedObject]</c> it has not loaded (which
    /// would run a query of its own mid-save), gives way to the name Nucleus gives the object
    /// (<c>Keeper - {ID}</c>), and the type is reported once. Nothing here throws.
    /// </summary>
    internal static class ObjectDescriber
    {
        [ThreadStatic]
        private static int _describing;

        private static readonly ConcurrentDictionary<Type, byte> _reported = [];

        /// <summary>True on a thread that is describing an object: a reference read now is refused rather than loaded.</summary>
        public static bool IsDescribing => _describing > 0;

        /// <summary>The object's own name for itself, or the name Nucleus gives it when its <c>ToString()</c> fails.</summary>
        public static string Describe(ICoreObject obj, ILogger? logger)
        {
            _describing++;
            try
            {
                return obj.ToString() ?? Fallback(obj);
            }
            catch (Exception ex)
            {
                Report(obj.GetType(), ex, logger);
                return Fallback(obj);
            }
            finally
            {
                _describing--;
            }
        }

        /// <summary>
        /// A change as the audit summary words it, or "updated Property" when a value's own
        /// <c>ToString()</c> fails (a stored entity's, say).
        /// </summary>
        public static string Describe(PropertyChange change, ICoreObject owner, ILogger? logger)
        {
            _describing++;
            try
            {
                return change.ToString();
            }
            catch (Exception ex)
            {
                Report(owner.GetType(), ex, logger);
                return $"updated {change.Property}";
            }
            finally
            {
                _describing--;
            }
        }

        /// <summary>The name Nucleus gives an object: its type and ID, as <c>CoreObject.ToString()</c> does.</summary>
        public static string Fallback(ICoreObject obj) => $"{obj.ObjectSchema.Name} - {obj.ID}";

        private static void Report(Type type, Exception failure, ILogger? logger)
        {
            if (logger is null || !_reported.TryAdd(type, 0))
                return;
            if (failure is LinkReadWhileDescribingException read)
                logger.LogWarning(
                    "Describing a {type} for a log read {reference}, a reference it had not loaded, which would have run a query while the change was recorded. " +
                    "It was described by its type and ID instead. Read the reference's ID with GetLinkedID in ToString(). Reported once.",
                    type.Name, $"{read.EntityType.Name}.{read.PropertyName}");
            else
                logger.LogWarning(failure,
                    "Describing a {type} for a log threw {exception}: {message}. It was described by its type and ID instead. " +
                    "ToString() must not throw or read the database. Reported once.",
                    type.Name, failure.GetType().Name, failure.Message);
        }
    }

    /// <summary>
    /// A <c>[LinkedObject]</c> was read, unloaded, while its object was being described for a
    /// log. Thrown to the describer, which catches it; never reaches the application.
    /// </summary>
    internal sealed class LinkReadWhileDescribingException(Type entityType, string propertyName)
        : NucleusException($"{entityType.Name}.{propertyName} was read, unloaded, while describing an object for a log.")
    {
        public Type EntityType { get; } = entityType;

        public string PropertyName { get; } = propertyName;
    }
}
