# Relationships

There are three ways one entity holds others. Which one fits depends on whether the other rows
have a life of their own:

| The other rows | Use | Example |
|---|---|---|
| Are owned: created, changed and deleted with this entity | A [child collection](#child-collections) | An order's lines |
| Are one separate entity this one points at | A [linked object](#linked-objects) | A resident's keeper |
| Are many separate entities that belong to this one | A [linked collection](#linked-collections) | A troop's residents |

## Child collections

A child collection holds rows a parent owns: they are created with it, change with it and go with
it, like a banana order's lines or a resident's naps.

Declare it as a `NucleusChildCollection<TChild, TParent>` property on the parent, read through
`GetChildCollection`, and derive the child from `CoreChildObject<TChild, TParent>`. A child can own
a collection of its own, so owned rows nest to any depth. A parent holds at most one collection of
each child type; two fail when the schema is built.

<!-- sample: entity-order -->
```csharp
[Deletable]
public class BananaOrder : CoreObject<BananaOrder>
{
    [DatabaseColumn(Indexed = true)]
    public DateTimeOffset PlacedUtc { get => GetValue<DateTimeOffset>(); set => SetValue(value); }

    [DatabaseColumn]
    public OrderStatus Status { get => GetValue<OrderStatus>(); set => SetValue(value); }

    // The order owns its lines: they are saved, loaded and deleted with it.
    public NucleusChildCollection<BananaOrderLine, BananaOrder> Lines => GetChildCollection<BananaOrderLine, BananaOrder>();
}

public class BananaOrderLine : CoreChildObject<BananaOrderLine, BananaOrder>
{
    [DatabaseColumn]
    public string? Variety { get => GetValue<string>(); set => SetValue(value); }

    [DatabaseColumn]
    public int Quantity { get => GetValue<int>(); set => SetValue(value); }

    // A grandchild collection: owned rows two levels down.
    public NucleusChildCollection<LineSubstitution, BananaOrderLine> Substitutions => GetChildCollection<LineSubstitution, BananaOrderLine>();

    public override void Validate()
    {
        if (Quantity <= 0)
            throw new InvalidOperationException("An order line needs at least one banana.");
        base.Validate();                               // marks the line valid; always call it
    }
}

public class LineSubstitution : CoreChildObject<LineSubstitution, BananaOrderLine>
{
    [DatabaseColumn]
    public string? Variety { get => GetValue<string>(); set => SetValue(value); }

    [DatabaseColumn]
    public string? Reason { get => GetValue<string>(); set => SetValue(value); }
}

public enum OrderStatus { Placed, Ripening, Delivered, Eaten }
```

Add children to the collection and save the root. The graph follows:

<!-- sample: children -->
```csharp
var order = new BananaOrder { PlacedUtc = DateTimeOffset.UtcNow, Status = OrderStatus.Placed };
var cavendish = new BananaOrderLine { Variety = "Cavendish", Quantity = 400 };
order.Lines.Add(cavendish);
order.Lines.Add(new BananaOrderLine { Variety = "Lady Finger", Quantity = 60 });
cavendish.Substitutions.Add(new LineSubstitution { Variety = "Plantain", Reason = "supplier ran out" });

// Save the root. The lines and their substitutions are validated and written with it, in one transaction.
await data.SaveAsync(order, ct);

// A load brings the whole graph back.
var loaded = await data.LoadByIDAsync<BananaOrder>(order.ID, ct);
var line = loaded!.Lines.First(l => l.Variety == "Cavendish");
line.Quantity = 360;                           // a changed child is written by its parent's save
await data.SaveAsync(loaded, ct);

// Deleting the root deletes its lines and their substitutions, loaded or not.
// await data.DeleteAsync(loaded, ct);
```

Nucleus does the bookkeeping from there:

- **Loading.** Every load of the parent brings its children in the same round trip, bound to the
  parent and unchanged: `LoadWhere`, `LoadByID`, paged loads and the async LINQ operators. A
  stream is the exception: it sends each child query as a command of its own, before the rows
  (see [Streaming](querying.md#streaming)). When a
  load has a `Take` or a page, the child query selects the children of the returned parents only.
  Lazy collections are the exception (below).
- **Saving.** Save the parent, never a child (a child's own `Save` throws
  `UnableToSaveFromChildObject`). New children are inserted, changed ones updated and removed ones
  deleted, in one transaction. An unchanged child is not written, so its `Timestamp` stays put,
  while its own changed children still are. The deletes run first, so a replacement with the same unique key
  does not collide with the row it replaces. Large batches go to the bulk engine on their own. A
  save that fails rolls back and keeps the removals, so saving again deletes them.
- **Validating.** The parent's `Validate()` runs `Validate()` on every new or changed child, at
  every depth, before anything is written, so a child's rules hold without the parent restating
  them. Unchanged loaded children are not checked again. Every save path validates: an entity's
  own `Save`, and the manager's and a context's `Save` and `SaveAsync`, for one object or a
  batch. Do not call `Validate()` before saving; the save does.
- **Indexing.** A child's `Parent` column is always indexed, since every load of a collection
  and every cascaded delete filters on it. It gets an index of its own (`NCI_<table>_Parent`)
  unless a `[TableIndex]` leads with `Parent`, such as
  `[TableIndex("ByParent", nameof(Parent), nameof(Sequence))]`, which serves those lookups and an
  ordered read of the children too.
- **Deleting.** Declared, and cascaded at every depth (below).
- **Ownership.** A child belongs to one parent: adding it to a second throws
  `ParentObjectAlreadyBound`. A child removed and added back to the same collection before the
  save is kept.
- **Change notification.** A change to a child, or to the collection, raises `PropertyChanged` on
  the parent for the collection property's name.

Do not model owned rows as a separate entity with a hand-written parent ID column, a private list,
or attach, remove and acknowledge methods. That rebuilds what the collection already does, and gets
the transaction, the cascade or the cache eviction wrong. Rows that outlive the parent, or that
more than one parent shares, are not owned: use a linked object or a linked collection for those.

### Deleting

Nothing is deleted unless a declaration says so. `[Deletable]` can go in three places, on any or
all of them:

| Declared on | What it enables |
|---|---|
| The entity type | Its rows can be deleted directly (`Delete()`, `DeleteWhere`), and everything it owns goes with them. On a child type, removing one from its collection deletes it too. |
| A child collection property | Removing a stored child from that collection and saving the parent deletes the child, with everything it owns. |
| The parent (or any owner above) | Its own rows can be deleted, and every child type below it, at any depth, is deleted with it or when removed from its collection. |

A resident's naps are declared deletable on the collection (the entity is shown under
[Lazy collections](#lazy-collections)), so removing one and saving deletes its row:

<!-- sample: remove-child -->
```csharp
// Naps is declared [Deletable], so a stored nap removed from it is deleted by the save.
var nap = resident.Naps.First();
resident.Naps.Remove(nap);
await data.SaveAsync(resident, ct);
```

How the declarations combine:

- A child type made deletable only by its collection or an owner is deleted through its owner and
  never on its own: `Delete()` on it throws.
- `[Deletable(false)]` on a child type forbids deleting its rows by any route, and it wins. When a
  declaration above it would delete them, the schema fails to build and names both declarations,
  rather than leaving orphaned rows at delete time.
- `[Deletable(false)]` on a parent stops only the parent's own deletion. `[Deletable]` on its
  collection still makes removals delete.
- `[Deletable]` on a property that is not a child collection, and `[Deletable(false)]` on a
  collection, fail when the schema is built.

**Hard or soft.** A type's own declaration decides. A child type without one takes the behaviour
of the nearest declaration above it that enables deleting it (the collection's when it names one,
then the parent's, and so on up), so the lines of a soft-deleted order can be restored with it. A
child type made soft this way gets the soft-delete columns, added in place like any new column.
A child cannot be soft under an owner that is deleted hard: deleting the owner would remove its
row and keep the flagged children, pointing at a row that no longer exists. The schema fails to
build and names both types; make the owner soft too, or the child hard. A soft child under an
owner that cannot be deleted at all is fine.

**Removing without a declaration.** Removing a stored child from a collection whose children are
not deletable throws `InvalidOperationException` from `Remove`, `RemoveAt`, `Clear` or the indexer,
before anything changes, and says where to declare `[Deletable]`. `Clear` checks every child first.
A child that was never saved can always be removed; it is simply dropped.

**The cascade.** Deleting a parent, by object or by predicate, deletes its child collection rows at
every depth in one batch: deepest first, each level selecting by its parent's condition, and each
type keeping its own hard or soft behaviour. It does not depend on which children were loaded.

**Deleting by predicate.** `DeleteWhere` and `DeleteWhereAsync` delete every matching row without
loading any. They are on `CoreObject` (static) and on the manager, where each call runs in a
transaction of its own and evicts the cache, and on `IDataContext`, where the caller owns the
transaction and, on a context from `CreateContextAsync<T>`, the cache is evicted once it commits. The predicate is translated as a load's is, with two guards:

- a predicate that matches every row, such as `x => true`, throws `ArgumentException`;
- one that matches none, such as `x => false`, returns 0 without a round trip.

Rows of a soft-deletable type are flagged, and only rows not already deleted count.

### Leaving a collection out

A listing that does not need a parent's children can leave them out. `Exclude(x => x.Lines)` on a
query, `LoadOptions.Exclude` on a manager load, or the `exclude` selectors on the static `LoadByID`
and `LoadWhere`, drop that collection's query. Its rows are never queried or transferred.

The collection comes back with `IsLoaded` false, and it will not pretend to be empty:

- **Reading it throws.** Every read and every removal (enumerating, `Count`, the indexer,
  `Contains`, `IndexOf`, `CopyTo`, `Remove`, `RemoveAt` and `Clear`) throws
  `InvalidOperationException` rather than answering as if the parent had no children. Serialising
  the parent throws for the same reason.
- **Adding still works,** and added children save with the parent.
- **It can be loaded later.** `collection.LoadAsync()` fetches the stored children by the parent's
  ID and merges them by ID with any added since.
  `IObjectDataManager.LoadChildCollectionAsync(collection)` does the same without the ambient
  runtime.

An excluded load never reads from or fills the `[Cacheable]` cache.

### Lazy collections

`[RetrieveOnDemand]` on a child collection makes it lazy, for a collection that can grow large.
Every load of the parent leaves its rows out. The collection loads them the first time it is read
(enumerating, `Count`, the indexer, `Contains`, `IndexOf`, `Remove`, `Clear`, `Insert`), once,
however many threads read it together.

That first read goes through the manager or data context that loaded the parent, on a connection
of its own and outside any transaction the caller holds (see
[Known limits](known-limits.md#reading) for what that means inside a transaction). Adding to an
unread lazy collection does not load it, and the added children save with the parent.

You choose what the rows cost:

- `Include(r => r.Naps)` on the parent's read loads them in the same round trip, for every
  parent it returns. A listing that reads the collection on every row does this.
- `await collection.LoadAsync()` loads them in one round trip of their own, without blocking a
  thread, when you decide to. It reads through the manager or context that loaded the parent, from
  the parent's database; a parent loaded through neither cannot load it this way and throws, and
  `data.LoadChildCollectionAsync(collection, ct)` loads it through that manager instead.
- Reading the collection loads them in one round trip of their own, synchronously, on the thread
  that reads it. A property cannot be awaited, so the implicit read cannot be asynchronous.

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

Reading a lazy collection is a round trip that the call site does not show, so a loop that reads
it for each parent of a listing runs a query per parent. A listing that needs the children includes
them, and they come for every returned parent in the same round trip.

The example below does that. It also saves a linked collection and includes a reference, both
described further down this page:

<!-- sample: relationships -->
```csharp
var mavis = new Keeper { Name = "Mavis", Email = "mavis@portlyprimate.example" };
var loungers = new Troop { Name = "The Loungers", Motto = "Why stand" };
await data.SaveAsync(mavis, ct);
await data.SaveAsync(loungers, ct);

var brenda = new Resident { Name = "Brenda", Keeper = mavis };
brenda.Naps.Add(new NapLog { StartedUtc = DateTimeOffset.UtcNow, Minutes = 95, Location = "the good hammock" });

// Add a member to a linked collection and save the one: the member is saved with it, its key set.
loungers.Residents.Add(brenda);
await data.SaveAsync(loungers, ct);

// A listing that reads a lazy collection, a reference or a linked collection on every row includes it.
var residents = await data.Get<Resident>()
    .Include(r => r.Naps)
    .Include(r => r.Keeper)
    .Where(r => r.TroopId == loungers.ID)
    .ToListAsync(ct);
var troops = await data.Get<Troop>().Include(t => t.Residents).Where(t => t.Name == "The Loungers").ToListAsync(ct);

// Without Include, the first read of each is a round trip of its own.
var loaded = await data.LoadByIDAsync<Resident>(brenda.ID, ct);
var keeper = loaded!.Keeper;                   // loads the keeper, blocking the thread for it
var naps = loaded.Naps.Count();                // loads the naps, the same way
// On the asynchronous path: await loaded.LoadLinkAsync(r => r.Keeper, ct) and await loaded.Naps.LoadAsync(ct).
```

`Include` and `Exclude` apply to every read through `Get<T>()`, `FindAsync` and
`ToPagedResultAsync` included. `Exclude` wins over lazy: an excluded lazy collection throws when
read. A stream (`await foreach` over the query, `LoadStreamAsync`) loads what it includes too, but
not in the same round trip: each included query is a command of its own, sent before the rows.

A lazy collection always loads all of its rows. To read part of one, query the child type by its
parent. That reads only the rows asked for and leaves the parent's collection unloaded:

<!-- sample: child-query -->
```csharp
// Part of a large collection: query the child type by its parent. The parent's collection stays unloaded.
var longNaps = await data.Get<NapLog>()
    .Where(n => n.Parent.ID == resident.ID && n.Minutes > 60)
    .ToPagedResultAsync(skip: 0, take: 50, ct);
var total = await data.Rows<NapLog>(n => n.Parent == resident).CountAsync(ct);
```

Two things to know. Serialising a parent reads its lazy collections. And a `[Cacheable]` type
cannot have one: its cached instances are shared, and loading the collection would change it for
every caller, so the schema fails to build.

## Linked objects

A `[LinkedObject]` property is a reference from one entity to another root. It stores the
referenced entity's `ID`, and a load reads only that ID.

The first read of the property loads the entity, once, however many threads read it together, and
keeps it. The next read runs no query, and the object is not made dirty. A row that no longer
exists reads as `null`.

On a row of a load of several rows, that first read loads the reference for every row of the load
that holds one, in one query, and rows that hold the same ID share one instance, as an included
reference does. A listing of 500 rows that reads the reference without including it costs one
query more than with `Include`, not 500. The rows of the load, their children and what they
included all count as the load's rows, while you hold the load's collection or a root it returned;
rows kept after it is let go read their own. A stream's rows are read one at a time and load their
own.

The column has a foreign key (see [Foreign keys](schema.md#foreign-keys)), so the referenced entity
cannot be deleted while a live row points at it, and a save of a reference to an entity that was
never saved fails unless the link is `forceSave`.

`[LinkedObject(forceSave: true)]` makes the holder's save validate and write the referenced entity
too, ordered before the holder, whether it is new or changed. Without it a save writes only the ID
the reference holds, and the referenced entity is saved on its own. A reference that is meant to outlive its row
takes `[ForeignKey(false)]`, or `[ForeignKey(OnDelete = ForeignKeyAction.SetNull)]` to have the
database clear it.

That first read goes through whatever loaded the object, as a lazy collection's does. A manager
loads it by ID from the provider that stores its type, or from the cache for a `[Cacheable]` type.
A data context loads it from its own provider, on a connection of its own, outside the context's
transaction (see [Known limits](known-limits.md#reading)).

`Resident.Keeper` above is one. The property carries `[DatabaseColumn]` as well as `[LinkedObject]`:
without it the reference has no column and is not stored. The keeper is an ordinary root:

<!-- sample: entity-keeper -->
```csharp
[Deletable]
public class Keeper : CoreObject<Keeper>
{
    [DatabaseColumn]
    public string? Name { get => GetValue<string>(); set => SetValue(value); }

    [DatabaseColumn(Unique = true)]
    public string? Email { get => GetValue<string>(); set => SetValue(value); }
}
```

### Reading what a reference holds

A reference's ID, and its entity on the asynchronous path, have reads of their own:

<!-- sample: linked-object-reads -->
```csharp
// The keeper's ID as the resident holds it: no query, whether or not the load included
// the keeper. ToString, Validate and code that matches rows by keeper read it this way.
Guid? keeperId = loaded.GetLinkedID(r => r.Keeper);

// A required reference: its ID, or an InvalidOperationException when it holds nothing.
Guid requiredKeeperId = loaded.GetRequiredLinkedID(r => r.Keeper);

// The keeper on the asynchronous path, kept on the resident: reading Keeper after it runs no query.
var keeper = await loaded.LoadLinkAsync(r => r.Keeper, ct);

// The keepers of rows already in hand, in one query. A listing includes them instead.
var residents = await data.Get<Resident>().Where(r => r.TroopId == loaded.TroopId).ToListAsync(ct);
await residents.LoadLinkAsync(r => r.Keeper, ct);
```

- `GetLinkedID` reads the ID as the object holds it and never loads the entity. It is what
  `ToString()`, `Validate()`, a mapping to a DTO's `KeeperId` and code that groups or matches rows by
  the reference read. While an object is named for a log, inside the save, a reference read
  through its property reads as null rather than loading, so `ToString()` must read it this way. A change not yet saved reads as the property does. A child's `Parent` reads
  the same way.
- `GetRequiredLinkedID` is the same read for a reference the code relies on: it returns the `Guid`,
  and throws `InvalidOperationException` naming the type and property when the reference holds
  nothing, instead of `GetLinkedID(...)!.Value`. A query needs none of it: `r => r.Keeper!.ID == id` is translated to the column.
- `LoadLinkAsync` loads the entity on the asynchronous path and keeps it, so the property's next read
  runs no query. On one row of a load it reads every row's reference, as the property's first read
  does. Over a list, it reads the references of every object in it in one query.
- Neither is a reason to keep a raw `Guid` property beside a reference, or in place of one.

### When a reference is read without Include

`NucleusOptions.LazyLinkReads` says what happens when a reference a load did not include is first
read, on the synchronous path, on a load of several rows that hold it:

- `Warn`, the default, reads it for the rows as described above and logs a warning once per type
  and property, naming the `Include` to add.
- `Allow` reads it and says nothing.
- `Throw` refuses the read with a `LinkNotIncludedException`, so a listing that is missing an
  `Include` fails its test.

Never reported: a read where fewer than two rows of that type in the load hold the reference
(children and included rows count as the load's rows, so one parent whose lines each read a
reference is reported); a child's `Parent`; `LoadLinkAsync`; a stream's rows, which are read one at
a time; and, on the manager, a reference to a `[Cacheable]` type, which the manager reads from its
cache. A context from `CreateContextAsync<T>` follows the manager's policy. A data context a
provider hands out itself warns, and reports a `[Cacheable]` type too, because it reads from the
provider.

<!-- sample: lazy-link-reads -->
```csharp
// In a test host: a listing that reads a reference it did not include fails the test.
services.AddNucleus(options =>
{
    options.ReadOnlySchema = false;
    options.LazyLinkReads = LazyLinkReadPolicy.Throw;
});
```

A test stack from `TFM.Nucleus.Testing` takes the same option when it starts (see
[Testing against a live database](testing.md#testing-against-a-live-database)).

### Including a reference

Like a lazy collection's, that first read is a round trip the call site does not show. A listing
that reads the reference on every row includes it, as `.Include(r => r.Keeper)` does in the example
under [Lazy collections](#lazy-collections). The referenced entities then come in the same round
trip, selected by the reference column of exactly the rows returned (a page or a `Take` included), and
rows that refer to the same entity share one instance.

- `Include` of a reference works on every read through `Get<T>()`, on the manager's loads through
  `LoadOptions.Include` by property name, and alongside child collection includes in the same read.
- The referenced type must be stored by the same provider as the rows. Including one stored
  elsewhere throws rather than leaving every row to load its own.
- A referenced entity included this way is loaded with its own child collections and runs its load
  hook.

### A reference to a child

A `[LinkedObject]` can name a child type. The child loads like any referenced entity. Its `Parent`
holds the parent's ID until it is first read, which loads the parent the same way. The same goes
for a child loaded on its own by `LoadByID` or a query of its type.

- The parent loads as `LoadByID` loads it, so its child collection holds instances of its own, not
  the one that read it.
- A child is saved through its parent, so `forceSave` on a link to one fails the schema.
- Removing the child from its collection deletes it, and the parent's save fails with a
  `ForeignKeyViolationException` while a live link points at it. Only under
  `[ForeignKey(OnDelete = ForeignKeyAction.SetNull)]` or `[ForeignKey(false)]` does the delete go
  ahead, and the link then reads `null`.

## Linked collections

A `NucleusLinkedCollection<TMany, TOne>` is the many side of a one-to-many relationship between two
root types, held on the one. A troop's residents are the example: each resident is a root of its
own, loaded, saved and moved between troops without its troop.

The many type declares the key, the property holding the one's ID, and the collection names it:

<!-- sample: entity-troop -->
```csharp
// Residents are roots of their own, loaded and saved without their troop, so the troop holds
// them in a linked collection, kept by the key the resident declares.
[Deletable]
public class Troop : CoreObject<Troop>
{
    [DatabaseColumn]
    public string? Name { get => GetValue<string>(); set => SetValue(value); }

    [DatabaseColumn]
    public string? Motto { get => GetValue<string>(); set => SetValue(value); }

    [LinkedBy(nameof(Resident.TroopId))]
    public NucleusLinkedCollection<Resident, Troop> Residents => GetLinkedCollection<Resident, Troop>();
}
```

The key is a stored, indexed `Guid`, `Guid?`, or a `[LinkedObject]` typed as the one. It is
indexed by `[DatabaseColumn(Indexed = true)]`, by `Unique`, or by being the first key of a
`[TableIndex]` on the many type that is not unique over several keys. Declare one or the other,
not both: a column declared `Indexed` that a `[TableIndex]` also leads with keeps two indexes, and
initialisation warns of it. With a
`[LinkedObject]` key, loaded members hold the one itself, so reading it runs no query.

Because the many type declares its key, its table, its queries (`r => r.TroopId == id`) and its
rules do not depend on the one. A many type can be the many side of several ones, with a key for
each. A one can hold several collections, two of them over one many type when each has its own key.

**Loading.** Reading the property loads nothing. The whole collection loads, in one query, the
first time a member is read (enumerating, `Count`, the indexer, `Contains`, `IndexOf`, `Remove`,
`Clear`, `Insert`, `CopyTo`). It loads once however many threads read it, on the synchronous path,
through the manager or data context that loaded the one, outside any transaction the caller holds
(see [Known limits](known-limits.md#reading)).

- `await collection.LoadAsync()` loads it without blocking a thread.
- Adding does not load it, and the collection of a new one starts loaded and empty.
- A listing includes the collection, as `.Include(t => t.Residents)` does in the example under
  [Lazy collections](#lazy-collections). That loads every row's members in the same round trip,
  selected by the key of exactly the rows returned (a page or a `Take` included).
- A linked collection is never part of a read unless it is included. There is no
  `[RetrieveOnDemand]` and no `Exclude` for one.

**Saving.** Adding a member sets its key to the one. Saving the one writes the new and changed
members it holds, after the one, in the same transaction, and runs each member's `Validate()`
first. Saving a member on its own still works, as for any root.

Removing a stored member deletes its row with the one's save when the many type is `[Deletable]`,
and throws at the call otherwise: point its key at another one and save it instead. Removing a
member that was never saved just drops it.

**Deleting the one** is refused while it has members, on every delete path: the delete throws an
`InvalidOperationException` naming the collection and deletes nothing. Delete the members, or point them elsewhere, first.

**Refused when the schema is built:**

- a collection without `[LinkedBy]`;
- a key the many type does not have, that is not a stored column, that is not indexed (see
  above), or that is not a `Guid`, `Guid?` or `[LinkedObject]` of the one;
- two collections on one type with the same key;
- a many type that is a child type;
- a one that is a child type or `[Cacheable]`;
- a many type stored by a different provider from the one.

## Nested includes

An include can go on to what the included rows hold. `ThenInclude` follows an `Include` (or
another `ThenInclude`) to a child collection (lazy or not), a linked collection or a reference of
the rows it reached, at any depth. On a manager load, `LoadOptions.Include` takes the same as a path, its steps
joined by a dot:

<!-- sample: nested-include -->
```csharp
// ThenInclude goes on from an include to what the included rows hold. The troops, their
// residents, each resident's keeper and naps: one round trip.
var troops = await data.Get<Troop>()
    .Include(t => t.Residents).ThenInclude(r => r.Keeper)
    .Include(t => t.Residents).ThenInclude(r => r.Naps)
    .Where(t => t.Name == "The Loungers")
    .ToListAsync(ct);

// The same read on a manager load names each path, its steps joined by a dot.
var loaded = await data.LoadAsync<Troop>(t => t.Name == "The Loungers",
    new LoadOptions { Include = ["Residents.Keeper", "Residents.Naps"] }, ct);
```

- Every step is loaded in the same round trip, selected by the keys of exactly the rows the step
  before it returned.
- A path includes every step along it: `Residents.Keeper` includes the residents too.
- Two paths through one step share its query, so a resident read for its keeper and for its naps
  is one instance holding both. Start each path with its own `Include`, as above.
- A step that is not a child collection, a linked collection or a reference of the type before it
  throws an `ArgumentException` naming the step and the path, when the query runs, and so does a
  path that starts at a collection the load excludes.
- A stream loads every step too, each as a command of its own (see
  [Streaming](querying.md#streaming)).
