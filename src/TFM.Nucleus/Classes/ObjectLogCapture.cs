using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace TFM.Nucleus
{
    /// <summary>
    /// Who made a change and when, read once per operation on the caller's thread, while the
    /// signed-in user is still the one making it.
    /// </summary>
    internal readonly record struct ObjectLogStamp(DateTimeOffset Time, Guid? UserID, string? UserName, string? IpAddress, string? AppName, string? AppVersion);

    /// <summary>
    /// An entry as it is captured on the caller's thread: its text and changes already written,
    /// so they say what the values were at the change, but not yet an entity. The entity, with its
    /// property dictionaries and link rows, is built by the writer on its own thread
    /// (<see cref="ToEntity"/>), which keeps that cost off the save. Measured on 100 objects, the
    /// entities built on the caller's thread cost a save about 4.5 KB an object.
    /// </summary>
    internal sealed class ObjectLogDraft(ObjectLogKind kind, string text, string? objectType, Guid? objectId) : IObjectLogEntry
    {
        // Most entries link one to three objects, so a list searched in order is the cheapest set.
        private List<(string? Type, Guid ID)>? _links;

        public ObjectLogKind Kind => kind;
        public string Text => text;
        public string? ObjectType => objectType;
        public Guid? ObjectID => objectId;
        public string? ChangesJson { get; set; }
        public ObjectLogStamp Stamp { get; set; }

        /// <summary>Links the entry to an object; false when it is linked already or the ID is empty.</summary>
        public bool AddLink(string? typeName, Guid id)
        {
            if (id == Guid.Empty)
                return false;
            if (_links != null)
                foreach (var (_, linked) in _links)
                    if (linked == id)
                        return false;
            (_links ??= new(2)).Add((typeName, id));
            return true;
        }

        /// <summary>The entry as the entity that is written.</summary>
        public NucleusObjectLogging ToEntity()
        {
            var entry = new NucleusObjectLogging
            {
                EntryTime = Stamp.Time,
                Kind = kind,
                ObjectType = objectType,
                ObjectID = objectId,
                Entry = text,
                ChangesJson = ChangesJson,
                UserID = Stamp.UserID,
                UserName = Stamp.UserName,
                IpAddress = Stamp.IpAddress,
                AppName = Stamp.AppName,
                AppVersion = Stamp.AppVersion,
            };
            if (_links != null)
                foreach (var (type, id) in _links)
                    entry.LinkedObjects.Add(new NucleusObjectLogLink { LinkedObjectType = type, LinkedObjectID = id });
            return entry;
        }

        public override string ToString() => $"{kind}: {text}";
    }

    /// <summary>
    /// Builds object log entries from what an operation saved, removed or deleted. Runs on the
    /// caller's thread once the work is safe, reads only what the objects hold (never a link
    /// they have not loaded) and does no I/O.
    /// </summary>
    internal static class ObjectLogCapture
    {
        // The [LinkWhenLogging] properties of each type, read once.
        private static readonly ConcurrentDictionary<Type, IPropertySchema[]> _declaredLinks = [];

        /// <summary>
        /// An entry for each root, child, link and member the save wrote that was new or had
        /// changes of its own, and one for each stored child or member it removed.
        /// </summary>
        /// <param name="entries">Where the entries go.</param>
        /// <param name="roots">The objects the save was given.</param>
        /// <param name="logger">Told, once per type, of an object whose <c>ToString()</c> failed.</param>
        public static void AddSave(List<ObjectLogDraft> entries, IEnumerable<ICoreObject?> roots, ILogger? logger = null)
        {
            List<ICoreObject>? reaching = null;
            foreach (var root in roots)
            {
                // The log's own entries are never logged, and their graph is not walked for nothing.
                if (root is null or NucleusObjectLogging)
                    continue;
                if (SaveGraph.CanReachDependents(root))
                    (reaching ??= []).Add(root);
                else
                    AddWrite(entries, root, logger);
            }
            if (reaching is null)
                return;
            var graph = SaveGraph.Walk(reaching);
            foreach (var root in graph.Roots)
                AddWrite(entries, root, logger);
            foreach (var child in graph.Children)
                AddWrite(entries, child, logger);
            foreach (var link in graph.Links)
                AddWrite(entries, link, logger);
            foreach (var member in graph.Members)
                AddWrite(entries, member, logger);
            foreach (var removed in graph.Removed)
                AddDeleted(entries, removed, ObjectLogKind.Removed, logger);
            foreach (var removed in graph.RemovedMembers)
                AddDeleted(entries, removed, ObjectLogKind.Removed, logger);
        }

        /// <summary>An entry for each object a delete by object removed.</summary>
        public static void AddDeleted(List<ObjectLogDraft> entries, IEnumerable<ICoreObject> objects, ILogger? logger = null)
        {
            foreach (var obj in objects)
                AddDeleted(entries, obj, ObjectLogKind.Deleted, logger);
        }

        /// <summary>
        /// An entry for each row a delete by predicate removed, or, when it matched too many for
        /// their IDs to be read, one entry that says how many went.
        /// </summary>
        public static void AddDeleted(List<ObjectLogDraft> entries, IObjectSchema schema, IReadOnlyList<Guid> ids, int affected)
        {
            if (schema.SuppressLogging)
                return;
            var typeName = schema.Type.FullName ?? schema.Name;
            if (ids.Count == 0)
            {
                if (affected > 0)
                    entries.Add(new(ObjectLogKind.Deleted, $"Deleted {affected} {schema.Name} rows by a predicate.", typeName, null));
                return;
            }
            foreach (var id in ids)
            {
                var entry = new ObjectLogDraft(ObjectLogKind.Deleted, $"Deleted {schema.Name} - {id}.", typeName, id);
                entry.AddLink(typeName, id);
                entries.Add(entry);
            }
        }

        /// <summary>A note about the given objects, each linked as a changed object is.</summary>
        public static ObjectLogDraft Note(string text, IEnumerable<ICoreObject?> about)
        {
            var entry = new ObjectLogDraft(ObjectLogKind.Note, text, null, null);
            foreach (var obj in about)
                if (obj is { IsNew: false })
                    AddLinks(entry, obj);
            return entry;
        }

        private static void AddWrite(List<ObjectLogDraft> entries, ICoreObject obj, ILogger? logger)
        {
            // Asked of the type first, so a suppressed type allocates nothing.
            if (obj.ObjectSchema.SuppressLogging)
                return;
            var isNew = obj.IsNew;
            var changes = obj.PendingChanges;
            if (!isNew && changes.Count == 0)
                return;
            // A create's values are in the JSON; the sentence names the object, as the audit summary does.
            var text = new StringBuilder(isNew ? "Created " : "Updated ").Append(ObjectDescriber.Describe(obj, logger));
            if (!isNew)
                foreach (var change in changes)
                    text.Append(", ").Append(ObjectDescriber.Describe(change, obj, logger));
            text.Append('.');
            var entry = new ObjectLogDraft(isNew ? ObjectLogKind.Created : ObjectLogKind.Updated, text.ToString(), TypeName(obj), obj.ID)
            {
                ChangesJson = changes.Count == 0 ? null : ToJson(changes),
            };
            AddLinks(entry, obj);
            entries.Add(entry);
        }

        private static void AddDeleted(List<ObjectLogDraft> entries, ICoreObject obj, ObjectLogKind kind, ILogger? logger)
        {
            if (obj.ObjectSchema.SuppressLogging)
                return;
            var name = ObjectDescriber.Describe(obj, logger);
            var text = kind == ObjectLogKind.Removed && Owner(obj) is { } owner
                ? $"Removed {name} from {(owner is ICoreObject held ? ObjectDescriber.Describe(held, logger) : owner)}."
                : $"{(kind == ObjectLogKind.Removed ? "Removed" : "Deleted")} {name}.";
            var entry = new ObjectLogDraft(kind, text, TypeName(obj), obj.ID);
            AddLinks(entry, obj);
            entries.Add(entry);
        }

        /// <summary>
        /// Links an entry to the object, to each owner above it as far as they are held, and to
        /// what its [LinkWhenLogging] properties hold, a held object's own declared links one
        /// level further. Each is read as it is held: an object, or an ID it has not loaded.
        /// </summary>
        private static void AddLinks(ObjectLogDraft entry, ICoreObject obj)
        {
            entry.AddLink(TypeName(obj), obj.ID);
            var current = obj;
            while (current.ObjectSchema.ParentObjectProperty is { } parentProperty)
            {
                var parent = current.GetPropertyValue(parentProperty.Name);
                if (parent is ICoreObject held)
                {
                    entry.AddLink(TypeName(held), held.ID);
                    current = held;
                    continue;
                }
                if (parent is Guid id)
                    entry.AddLink(parentProperty.Type.FullName, id);
                break;
            }
            AddDeclaredLinks(entry, obj, depth: 2);
        }

        private static void AddDeclaredLinks(ObjectLogDraft entry, ICoreObject obj, int depth)
        {
            var declared = DeclaredLinks(obj.ObjectSchema);
            if (declared.Length == 0)
                return;
            foreach (var property in declared)
            {
                var value = obj.GetPropertyValue(property.Name);
                if (value is ICoreObject linked)
                {
                    if (entry.AddLink(TypeName(linked), linked.ID) && depth > 1)
                        AddDeclaredLinks(entry, linked, depth - 1);
                }
                else if (value is Guid id)
                    entry.AddLink(property.Type.FullName, id);
            }
        }

        private static IPropertySchema[] DeclaredLinks(IObjectSchema schema) =>
            _declaredLinks.GetOrAdd(schema.Type, static (_, s) => [.. s.AllProperties.Where(p => p.LinkWhenLogging)], schema);

        /// <summary>The owner a child is held by, as it holds it; null for a root.</summary>
        private static object? Owner(ICoreObject obj) =>
            obj.ObjectSchema.ParentObjectProperty is { } parent ? obj.GetPropertyValue(parent.Name) : null;

        private static string TypeName(ICoreObject obj) => obj.GetType().FullName ?? obj.GetType().Name;

        /// <summary>
        /// Stamps entries with who made the change and when. Done once they exist, so an
        /// operation that logs nothing never asks who is signed in.
        /// </summary>
        public static void Apply(List<ObjectLogDraft> entries, in ObjectLogStamp stamp)
        {
            foreach (var entry in entries)
                entry.Stamp = stamp;
        }

        /// <summary>
        /// The changes as a JSON array a history can show as a table. Values are written as text
        /// in the invariant culture, an entity as its ID, and capped unless the property is detailed;
        /// an abbreviated change has no values.
        /// </summary>
        internal static string ToJson(IReadOnlyList<PropertyChange> changes)
        {
            var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartArray();
                foreach (var change in changes)
                {
                    json.WriteStartObject();
                    json.WriteString("property", change.Property);
                    if (change.Abbreviated)
                        json.WriteBoolean("abbreviated", true);
                    else
                    {
                        WriteValue(json, "from", change.From, change.Detailed);
                        WriteValue(json, "to", change.To, change.Detailed);
                    }
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            return Encoding.UTF8.GetString(buffer.WrittenSpan);
        }

        private static void WriteValue(Utf8JsonWriter json, string name, object? value, bool detailed)
        {
            if (value is null)
                json.WriteNull(name);
            else
                json.WriteString(name, PropertyChange.Cap(FormatValue(value), detailed));
        }

        internal static string FormatValue(object value) => value switch
        {
            string text => text,
            ICoreObject entity => entity.ID.ToString(),
            DateTimeOffset instant => instant.ToString("O", CultureInfo.InvariantCulture),
            DateTime time => time.ToString("O", CultureInfo.InvariantCulture),
            byte[] bytes => $"({bytes.Length} bytes)",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
    }
}
