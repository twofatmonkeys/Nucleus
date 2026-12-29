# Modelling rules

<!-- This page is packed into every Nucleus package (docs/modelling.md), so its links are absolute. -->

How to model data on Nucleus, and the patterns to avoid. This page ships in every Nucleus package
(`docs/modelling.md`), and two of its rules are checked by the analyzer in `TFM.Nucleus`
(see [The analyzer](#the-analyzer)). When Nucleus does not do one of these correctly, that is a
defect in Nucleus: report it rather than working around it in your code.

## Rows a parent owns

- Rows owned by one parent are a `NucleusChildCollection<TChild, TParent>` on the parent and a
  `CoreChildObject<TChild, TParent>` child. See [Child collections](https://git.twofatmonkeys.com/twofatmonkeys/Nucleus/src/branch/master/docs/guide/relationships.md#child-collections).
- Never model them as a root entity with a parent ID column plus a private `List<T>`, and never
  write `Attach*`, `Remove*Line`, `AcknowledgeRemovals` or removal tracking in an entity or a
  store.
- A child collection that can grow large is `[RetrieveOnDemand]`, and a listing that needs its
  children includes them. Never read a lazy collection per parent in a loop.

## Saving

- Save the root: its child collections follow at every depth, with its linked collections'
  members, in one transaction, and the root's `Validate()` runs the children's.
- Do not loop over children or members calling `SaveAsync` (NUC002). Do not restate a child's rules
  on the parent, and do not look for a bulk save: there is one save, and an oversized batch goes to
  the bulk engine by itself.
- A transaction across several types is `CreateContextAsync<T>`, ended with
  `await context.CommitAsync(ct)`. Never rely on dispose to commit: it does only until v3, or until
  the provider sets `RequireCommit`, and it commits work a failure in your own code should have
  stopped.

## Deleting

- Deletes are declared with `[Deletable]` on the child type, on the collection property or on an
  owner. The child type's `[Deletable(false)]` wins, and a conflict is a startup error. Removing a
  stored child from an undeclared collection throws.
- Delete the root, or `DeleteWhere` on the root; children cascade. Do not delete children by
  predicate before deleting a parent.

## References

- A reference to another root is a `[LinkedObject]` property typed as that entity, with
  `[DatabaseColumn]`. Never keep its ID as a raw `Guid` property, beside the reference or in place
  of one (NUC001). The reference stores the same ID, gets a foreign key, and reads through
  `Include` in a listing's own round trip.
- A raw `Guid` with `[ForeignKey(typeof(T))]` is the one exception: a column whose ID the code
  only stores and compares, never follows to the entity, such as an ID a table shared with another
  application keeps. It gets the foreign key, and NUC001 does not report it.
- Read the ID a reference holds with `GetLinkedID` (`resident.GetLinkedID(r => r.Keeper)`). It
  runs no query, whether or not the load included the reference, so it is what `ToString()`,
  `Validate()`, a mapping to a DTO and code that matches rows by the reference read.
- A listing that reads a reference on every row includes it (`Include(m => m.Keeper)`). Never load
  the referenced entities by their IDs by hand. A reference read without `Include` on the
  synchronous path is read for every row of the load in one query, and logs a warning naming the
  `Include` to add, once per type and property (`NucleusOptions.LazyLinkReads`; set it to `Throw`
  in a test host, or start a test stack with it, to fail the test instead).
- On the asynchronous path, read a reference you did not include with `LoadLinkAsync`, not through
  the property, whose first read blocks the thread.
- A reference's column, and a child's `Parent`, is indexed for you while it has a foreign key; a
  reference without one (`[ForeignKey(false)]`, or keys turned off) needs `Indexed = true` if you
  filter on it. A `[TableIndex]` that leads with the column serves as its index, so it gets no
  other, unless that index is unique over several keys on SQL Server; see
  [Indexes over several columns](https://git.twofatmonkeys.com/twofatmonkeys/Nucleus/src/branch/master/docs/guide/entities.md#indexes-over-several-columns).
- See [Linked objects](https://git.twofatmonkeys.com/twofatmonkeys/Nucleus/src/branch/master/docs/guide/relationships.md#linked-objects).

## Roots that belong to another root

- Roots that belong to another root (a troop's monkeys) are a
  `NucleusLinkedCollection<TMany, TOne>` on the one, with `[LinkedBy]` naming an indexed key on the
  many. See [Linked collections](https://git.twofatmonkeys.com/twofatmonkeys/Nucleus/src/branch/master/docs/guide/relationships.md#linked-collections).
- The key is indexed by `[DatabaseColumn(Indexed = true)]`, by `Unique`, or by being the first key of a
  `[TableIndex]` on the many type that is not unique over several keys. Declare one or the other,
  not both: a column declared `Indexed` that a `[TableIndex]` also leads with keeps two indexes,
  and initialisation warns of it.
- Never hold them in a private `List<T>` loaded by hand, and never save them in a loop beside the
  one: add them to the collection and save the one. A listing that reads the collection on every
  row includes it.

## Listings

- A listing that does not need children excludes them (`Exclude(...)`). Do not split a parent and
  its children into two queries and join them in memory.
- A listing includes what it reads on every row: a lazy collection, a reference, a linked
  collection, and what those hold (`ThenInclude`).

## ToString and Validate

- `ToString()` names an object in the audit summary and the object log, inside the save. It must do
  no I/O and must not throw: read a reference in it with `GetLinkedID`, never through an unloaded
  property, which reads as null there. One that throws is named by its type and ID instead, with a
  warning. See
  [How an object is named](https://git.twofatmonkeys.com/twofatmonkeys/Nucleus/src/branch/master/docs/guide/object-log.md#how-an-object-is-named).
- `Validate()` runs inside the save too, and the same holds for it and for the messages it builds.

## Names

- Do not name a column `IsDeleted` or `DeletedAt`, on any type: they are the soft-delete system
  columns, and a type that becomes soft-deletable fails to start with them. A flag with that
  meaning takes another name, such as `SoftDeleted`. `ClusterID` is reserved on every type.

## The manager

- Take `IObjectDataManager`, never the concrete `ObjectDataManager`, and never reach through its
  `DataProvider`. If a store needs something the interface lacks, that is a Nucleus defect: ask for
  it to be added to the interface rather than casting.

## The analyzer

`TFM.Nucleus` carries a Roslyn analyzer, so every project that declares entities runs it. It looks
only at the code being built.

| Rule | Reports | Not reported |
|---|---|---|
| NUC001 | A stored `Guid` or `Guid?` property named `XxxId` or `XxxID` on an entity, where `Xxx` is an entity type the project declares, or a reference property beside it. | The key a linked collection's `[LinkedBy]` names, when the one is declared in the same project; a column with `[ForeignKey]`; a property without `[DatabaseColumn]`; an `override`. |
| NUC002 | A `Save` or `SaveAsync` of the loop variable of a `foreach` over a `NucleusChildCollection` or a `NucleusLinkedCollection`, called on it or given it. | A loop over any other list; a save of anything but the loop variable; a save inside a lambda or a local function in the loop. |

Both are warnings. A project adopting them can lower their severity in `.editorconfig` while it
moves its entities over:

```ini
[*.cs]
dotnet_diagnostic.NUC001.severity = suggestion
```

Where a raw ID is deliberate, mark it `[ForeignKey(typeof(T))]` (see above), or suppress the one
warning with `#pragma warning disable NUC001` or `[SuppressMessage("Nucleus.Modelling", "NUC001")]`.
