using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace TFM.Nucleus
{
    /// <summary>
    /// Names an object and words its changes for a log, the object log and the <c>ILogger</c>
    /// summary alike, while a change is being recorded: inside a save, and on a caller's context
    /// inside its transaction. An entity's <c>ToString()</c> is the application's code, so it is
    /// guarded. A <c>[LinkedObject]</c> it reads and has not loaded, which would run a query of
    /// its own mid-save, reads as null, and the rest of the name is kept. One that throws gives
    /// way to the name Nucleus gives the object (<c>Keeper - {ID}</c>). Either is reported once per
    /// type. Nothing here throws.
    /// </summary>
    internal static class ObjectDescriber
    {
        [ThreadStatic]
        private static int _describing;

        /// <summary>The first unloaded reference read while describing on this thread, or null.</summary>
        [ThreadStatic]
        private static string? _unloadedRead;

        private static readonly ConcurrentDictionary<Type, byte> _reported = [];

        /// <summary>True on a thread that is describing an object: a reference read now reads as null rather than loading.</summary>
        public static bool IsDescribing => _describing > 0;

        /// <summary>Notes a reference read as null because it was not loaded, for the describer to report.</summary>
        public static void NoteUnloadedRead(Type type, string property) => _unloadedRead ??= $"{type.Name}.{property}";

        /// <summary>The object's own name for itself, or the name Nucleus gives it when its <c>ToString()</c> fails.</summary>
        public static string Describe(ICoreObject obj, ILogger? logger)
        {
            var outer = Enter();
            try
            {
                var name = obj.ToString() ?? Fallback(obj);
                ReportUnloadedRead(obj.GetType(), logger);
                return name;
            }
            catch (Exception ex)
            {
                Report(obj.GetType(), ex, logger);
                return Fallback(obj);
            }
            finally
            {
                Leave(outer);
            }
        }

        /// <summary>
        /// A change as the audit summary words it, or "updated Property" when a value's own
        /// <c>ToString()</c> fails (a stored entity's, say).
        /// </summary>
        public static string Describe(PropertyChange change, ICoreObject owner, ILogger? logger)
        {
            var outer = Enter();
            try
            {
                var text = change.ToString();
                ReportUnloadedRead(owner.GetType(), logger);
                return text;
            }
            catch (Exception ex)
            {
                Report(owner.GetType(), ex, logger);
                return $"updated {change.Property}";
            }
            finally
            {
                Leave(outer);
            }
        }

        /// <summary>Starts describing, setting aside what an enclosing description noted.</summary>
        private static string? Enter()
        {
            _describing++;
            var outer = _unloadedRead;
            _unloadedRead = null;
            return outer;
        }

        private static void Leave(string? outer)
        {
            _unloadedRead = outer;
            _describing--;
        }

        private static void ReportUnloadedRead(Type type, ILogger? logger)
        {
            if (_unloadedRead is not { } reference || logger is null || !_reported.TryAdd(type, 0))
                return;
            logger.LogWarning(
                "Describing a {type} for a log read {reference}, a reference it had not loaded, which would have run a query while the change was recorded. " +
                "It was described with the reference left empty. Read the reference's ID with GetLinkedID in ToString(). Reported once.",
                type.Name, reference);
        }

        /// <summary>The name Nucleus gives an object: its type and ID, as <c>CoreObject.ToString()</c> does.</summary>
        public static string Fallback(ICoreObject obj) => $"{obj.ObjectSchema.Name} - {obj.ID}";

        private static void Report(Type type, Exception failure, ILogger? logger)
        {
            if (logger is null || !_reported.TryAdd(type, 0))
                return;
            if (_unloadedRead is { } reference)
                logger.LogWarning(failure,
                    "Describing a {type} for a log read {reference}, a reference it had not loaded, which read as empty, and then threw {exception}: {message}. " +
                    "It was described by its type and ID instead. Read the reference's ID with GetLinkedID in ToString(). Reported once.",
                    type.Name, reference, failure.GetType().Name, failure.Message);
            else
                logger.LogWarning(failure,
                    "Describing a {type} for a log threw {exception}: {message}. It was described by its type and ID instead. " +
                    "ToString() must not throw or read the database. Reported once.",
                    type.Name, failure.GetType().Name, failure.Message);
        }
    }
}
