# The object log

Nucleus keeps a history of the changes it saves and deletes, with who made each one, so an
application can show a history tab on any object: the changes to the object, to the rows it owns,
to the objects that point at it, and the notes written about it. The log is on by default and
needs nothing but registration. It is written in the background and never holds up, or fails, the
save it describes.

The log is a history for people to read. It is not a record the data depends on: see
[Not in the way of a save](#not-in-the-way-of-a-save) for what it can lose.

## What is logged

| Kind | When |
|---|---|
| `Created` | A save inserted the row: the object saved, and each new child, forceSave link or linked collection member it wrote. The entry holds the values it started with. |
| `Updated` | A save changed the row: each changed property with the value it had and the value it has now. |
| `Removed` | A save deleted a stored child, or linked collection member, that was removed from its collection. |
| `Deleted` | `DeleteAsync` or `DeleteWhereAsync` deleted the row. The rows it owned, deleted with it, have no entries of their own. |
| `Note` | The application wrote one through `IObjectLog.Write`. |

Every save and delete through `IObjectDataManager` is logged once it has committed, and so is the
work of a context from `CreateContextAsync<T>` when it commits. Work that rolls back is not
logged. The static `CoreObject` API goes through the manager, so it is logged too.

Not logged: a type or property marked `[SuppressLogging]`, a row a save wrote that had nothing of
its own to write, and work on a context a provider hands out directly, which application code has
no reason to use.

## An entry

An entry is a `NucleusObjectLogging` row in `tbl_ObjectLog`, and each object it concerns is a
`NucleusObjectLogLink` row in `tbl_ObjectLogLink`, its `LinkedObjects` child collection.

| Property | Holds |
|---|---|
| `EntryTime` | When the change was recorded: at the commit of a manager save or delete, or when a caller's context saved it (before its own commit); or when the note was written. |
| `Kind` | `Created`, `Updated`, `Removed`, `Deleted` or `Note`. |
| `ObjectType`, `ObjectID` | The full type name and ID of the object the entry is about. Null for a note, and `ObjectID` null for the one entry that counts a delete by predicate of more than 10,000 rows. |
| `Entry` | The change as a sentence, as the audit summary words it: `Updated Resident - {id}, updated Name from Brenda.` |
| `ChangesJson` | The changes as a JSON array, for a table: `[{"property":"Name","from":"Brenda","to":"Brenda the Bold"}]`. Values are written as text in the invariant culture, a reference as the ID it holds. An `[AbbreviatedLogging]` property is `{"property":"Notes","abbreviated":true}`, with no values. Null for a delete, a removal and a note. |
| `UserID`, `UserName` | The signed-in user's `ID`, and their `DisplayName` at the time, so the history still names someone who has since left. Null when nobody was signed in. |
| `IpAddress` | The user's `IpAddress` at the time, when the application supplies one. |
| `AppName`, `AppVersion` | The application that made the change, from `NucleusOptions`. |
| `LinkedObjects` | The objects the entry concerns. See below. |

Each value longer than 250 characters is cut to its first 250, followed by its length, as in
`<p>Welcome to the... (2,345 chars)`, in both `Entry` and `ChangesJson`, so a page body or a
template saved on every edit does not fill the log. The cap is on each `from` and `to` value, not
on the entry: URLs, paths and short descriptions stay whole, and an entry that changes several
properties shows each of them. Mark a property, or a whole type, `[DetailedLogging]` to keep its
values whole.

### How an object is named

The sentence names an object, and a changed value that holds an entity, by its `ToString()`, as the
`ILogger` summary does. That runs while the change is recorded: inside the save, and on a caller's
context inside its transaction. So `ToString()` must do no I/O and must not throw.

- Read a `[LinkedObject]` in `ToString()` only as it is held: its ID with `GetLinkedID` (see
  [Reading what a reference holds](relationships.md#reading-what-a-reference-holds)), or the
  property itself once it is loaded. An unloaded reference read while an object is named reads as
  null rather than run as a query: the rest of the name is kept (`Mavis of ` for
  `$"{Name} of {Sanctuary?.Name}"`), and the application's log gets one warning for the type.
- Do not read a collection in `ToString()`: the guard covers references only, so a lazy or linked
  collection read there still runs a query, inside the save.
- A `ToString()` that throws, including one that relies on an unloaded reference
  (`Sanctuary!.Name`), gives way to the name Nucleus gives the object, its type and ID
  (`Keeper - {id}`), and the application's log gets one warning for the type, naming the reference
  where one was read. The other entries of the save are written as usual, and the save is not
  affected.

### Who made the change

The log asks the application's `IUserProvider` (see [Users](users.md)) who is signed in, with
`Get()`, on the thread making the change, once per save or delete. It never starts a sign-in. With
nobody signed in, an entry has no user. An application must register a provider, or the data
manager refuses to start; one that sets `BypassUserRegistration` starts without one, and its
entries have no user.

Register the provider as a singleton: in a web application, one that reads the current request
through `IHttpContextAccessor`. The log is a singleton and cannot reach a scoped registration.
With scope validation on, it warns once and writes its entries without a user; without it, one
instance is resolved from the root container and kept for the life of the process, whatever the
request.

`IUser.UserAgent` is not stored. Only the IP address is.

## Linked objects

Each entry is linked to:

1. the object it is about;
2. each owner above it, as far as the object holds them: a child's parent, that parent's parent,
   up to the root, so a root's history holds the changes to everything it owns;
3. each entity its `[LinkWhenLogging]` properties hold, and, for an entity held as an object, the
   ones its own `[LinkWhenLogging]` properties hold;
4. for a note, each object it was written about.

A link is made from what the object holds, an entity or the ID of one it has not loaded. Nothing
is loaded to make it. The sample resident declares its keeper this way, so every change to a
resident, and every note about one, is also in its keeper's history. The declared links of an
owner are not followed for the rows it owns: a nap's entry is in its resident's history, not in
the keeper's.

A delete by predicate loads no object, so each of its entries is linked only to the deleted row's
ID, not to its owners or its declared links. The one entry that counts a delete of more than 10,000
rows is linked to nothing, so no object's history shows it.

<!-- sample: entity-resident -->
```csharp
// A monkey in residence: it has a keeper, belongs to a troop and logs its naps.
[Deletable]
public class Resident : CoreObject<Resident>
{
    [DatabaseColumn(Indexed = true)]
    public string? Name { get => GetValue<string>(); set => SetValue(value); }

    // A reference to another root. It is stored as the keeper's ID; [DatabaseColumn] gives it a column.
    // [LinkWhenLogging] puts every change to a resident in its keeper's history too.
    [LinkedObject]
    [LinkWhenLogging]
    [DatabaseColumn]
    public Keeper? Keeper { get => GetValue<Keeper>(); set => SetValue(value); }

    // The key a troop's linked collection is kept by. It must be indexed.
    [DatabaseColumn(Indexed = true)]
    public Guid TroopId { get => GetValue<Guid>(); set => SetValue(value); }

    // Can grow large, so it is lazy: left out of loads and read on first use.
    // [Deletable] here lets a nap removed from the collection be deleted by the save.
    [RetrieveOnDemand]
    [Deletable]
    public NucleusChildCollection<NapLog, Resident> Naps => GetChildCollection<NapLog, Resident>();
}

public class NapLog : CoreChildObject<NapLog, Resident>
{
    [DatabaseColumn(Indexed = true)]
    public DateTimeOffset StartedUtc { get => GetValue<DateTimeOffset>(); set => SetValue(value); }

    [DatabaseColumn]
    public int Minutes { get => GetValue<int>(); set => SetValue(value); }

    [DatabaseColumn]
    public string? Location { get => GetValue<string>(); set => SetValue(value); }
}
```

## Writing and reading

A save is logged without being asked. A note is written with `Write`, which returns at once:

<!-- sample: object-log-write -->
```csharp
// A save is logged without being asked: an entry for each object it created, changed or
// removed, written in the background once the save has committed.
resident.Name = "Brenda the Bold";
await data.SaveAsync(resident, ct);

// A note of the application's own, in the history of each object it names.
objectLog.Write("Moved to the night shift after the banana incident.", resident, troop);
```

`LoadHistoryAsync` reads one page of an object's history, newest first: every entry linked to it,
each with its `LinkedObjects`. An entry is found by the object's ID alone, so it does not matter
which declared type a link named.

<!-- sample: object-log-history -->
```csharp
// A history tab: the newest 50 entries about the resident, the rows it owns and the notes about it.
var history = await objectLog.LoadHistoryAsync(resident, pageIndex: 0, pageSize: 50, ct);
foreach (var entry in history)
{
    Console.WriteLine($"{entry.EntryTime:g} {entry.UserName ?? "the system"}: {entry.Entry}");

    // The changes as the rows of a table. An [AbbreviatedLogging] property has no values.
    using var changes = JsonDocument.Parse(entry.ChangesJson ?? "[]");
    foreach (var change in changes.RootElement.EnumerateArray())
    {
        var from = change.TryGetProperty("from", out var f) ? f.ToString() : "(not recorded)";
        var to = change.TryGetProperty("to", out var t) ? t.ToString() : "(not recorded)";
        Console.WriteLine($"  {change.GetProperty("property")}: {from} to {to}");
    }
}
```

## Not in the way of a save

- An entry is built on the caller's thread, from what the objects hold, with no I/O: after the
  commit for a manager save or delete, and as the work is saved on a caller's context. It is
  queued only once the work has committed. That, and asking who is signed in, is all a
  save pays for it. A delete by predicate also pays one read of the IDs it matches, before it
  deletes them.
- Entries are queued in memory and written in batches of up to 500 by a background loop, through
  the manager, on a connection of their own.
- A full queue (10,000 entries) drops new entries, with a warning in the application's log at most
  once a minute.
- A batch the database refuses is attempted up to 3 times in all when the failure is transient, and
  otherwise dropped with an error, at most one a minute. No failure of the log reaches the
  application.
- A host that shuts down by disposing its service provider writes what is queued first, waiting up
  to 5 seconds. Entries still queued when the process stops abruptly are lost.
- `FlushAsync` waits until everything queued before the call has been written or dropped. A test uses it; an
  application has no need to.
- A delete by predicate that matches more than 10,000 rows is logged as one entry that says how
  many rows went.

## Turning it off

<!-- sample: object-log-opt-out -->
```csharp
services.AddNucleus(options =>
{
    options.ReadOnlySchema = false;
    options.EnableObjectLog = false;           // keep no object log; its tables are still created
});
```

`IObjectLog.IsEnabled` is then false, `Write` does nothing and nothing is queued. The tables are
still created, as every entity type's is, and `LoadHistoryAsync` still reads what is in them.

## A read-only schema

The log's two tables are `[OptionalTable]`s. A provider with `ReadOnlySchema` that finds them
missing or out of date, as it will the first time it runs after an upgrade, starts anyway: it
leaves them out of its schema and logs a warning, and the object log turns itself off
(`IsEnabled` false). Let the schema update once, with a provider whose schema is writable, to keep
the log.

## Keeping it in check

Nucleus never deletes an entry: the tables are not `[Deletable]`. Archive or purge old entries
with the database's own tools, deleting the `tbl_ObjectLogLink` rows of an entry before the entry.

## A manager built by hand

`AddNucleusData()` gives the manager the log `AddNucleus()` registers. A manager constructed by
hand keeps no log unless it is given one, by setting `ObjectDataManager.ObjectLog` to the
`IObjectLogSink` the container holds. The stacks of `TFM.Nucleus.Testing` keep none.
