# Known limits

What Nucleus does not do yet, or does in a way a consumer has to allow for. Most are open findings
in [`docs/code-review-findings.md`](../code-review-findings.md), which has the detail; the rest are
limits by design, described here.

## Registration and entities

- **An enum stored as its name (`EnumAsText`) compares only by equality.** An order comparison
  (`<`, `>`) on it is refused and an `OrderBy` orders by name; a stored number or a name no member
  has fails the read; and moving an existing column between a number and a name is refused by the
  schema update, so the values are moved by hand, through a new column. See
  [Enums stored as their names](entities.md#enums-stored-as-their-names).
- **`ColumnDataType.Binary` and `LargeBinary` fail the schema build.** They are in the enum but no
  provider maps them; a `byte[]` property with no `DataType` is a binary column.

- **`EnableAuditLogging = false` does not silence the change summaries.** They are still written,
  at Information, under the `ObjectDataManager` category rather than the entity's. Filter that
  category in the host's logging configuration until it is fixed.
- **The parameterless `AddNucleus()` makes the schema writable.** `ReadOnlySchema` is `true` by
  default, but that overload sets it `false`, so the shortest registration creates and updates
  tables. Use `AddNucleus(o => o.ReadOnlySchema = true)` where the schema must not change.
- **`Timestamp` in memory is the client's clock.** The server stamps the column on every write, and
  the stamped value is not read back. A save gives each row it wrote the client clock when it
  commits, so the value in memory is close to the stored one but not equal to it. Reload the
  object where the stored value matters. See [Entities](entities.md).
- **A column's length cannot be set without its type.** `[DatabaseColumn(ColumnDataType.Unicode, 200)]`
  is the one form that sets a length: the length-only constructor and the `DataLength` field are
  nullable, which attribute syntax does not accept.
- **Three declarations are accepted and do nothing.** The `linkedIDProperty` argument of
  `[LinkedObject]`; `[RetrieveOnDemand]` on a property that is not a child collection; and
  `[InitializePriority]`.

## Saving

- **A caller-owned context disposed without a commit still commits, until v3.** Commit it with
  `Commit` or `CommitAsync`. A failure of anything it runs (a statement, a validation rule, a
  cancellation) marks it for rollback, but an exception in your own code between two saves does
  not, so disposing it commits the first and logs a warning. Set `RequireCommit` on the provider's
  options and a context disposed without a commit rolls back instead; v3 makes that the only
  behaviour. A single
  type's batch belongs in `SaveAsync(objs, token)` instead, which has neither problem.

- **A context a provider hands out directly is not the manager's.** Only a context from
  `IObjectDataManager.CreateContextAsync<T>` audits what it saved and evicts the `[Cacheable]`
  caches of what it wrote. Application code has no reason to take one from a provider.
- **A child context shares its root's connection.** A context opened with `ContextOptions.Parent`
  runs on its root's connection and transaction, so the tree commits or rolls back as one. Use one
  context of a tree at a time; they cannot run commands concurrently.
- **A stream holds its context until it ends.** While a stream from `IDataContext.StreamAsync` is
  open, anything else run on that context, or on another context of its transaction, throws a
  `DataContextException` of kind `StreamOpen`, on every engine. Read the stream to its end or
  dispose it first, or run the other work on another context. This is only about a context you
  hold: `LoadStreamAsync` and a row read's `StreamAsync` on the manager stream on a context of
  their own, so the manager can be used freely inside their loops.
- **An asynchronous execute skips a hand-built query without a table schema.**
  `ExecuteQueryAsync` runs nothing for a query whose table schema is not set, and does not say so;
  `ExecuteQuery` runs it. Every query Nucleus builds has one.
- **The synchronous save never uses the bulk engine.** A synchronous batch over the provider's
  parameter limit runs as several commands. `SaveAsync` is the path that hands a large batch to
  the bulk engine.

## Failures and retries

- **The retry policy is off by default, and never covers a caller-owned context.** Until a
  provider's `RetryAttempts` is set above 1, only opening a connection is retried, and a failed
  statement or commit is reported at once. Work on a context you opened is yours to retry, as a
  whole, when `IsTransient` is true. Each attempt, the policy's or yours, opens its own connection
  with its own `ConnectAttempts`, so the two multiply.
- **A write on a context with no transaction reports that it may have been applied.** Each statement
  commits as it runs, so Nucleus cannot tell how much of a failed write was kept, and such a failure
  is never transient, even a lock wait that ran out before anything ran. Write through a
  transactional context (every manager save and delete does) to get a failure known not to have
  been applied.
- **After `CommitOutcomeUnknown`, the objects are left unsaved.** The commit may have taken effect.
  Load the rows to find out before saving again: a new object that did commit fails a second insert
  with a `UniqueViolationException` on its key.
- **A provider whose first initialisation failed is initialised again on its next use only while
  the database could not be reached.** A failure that left the schema in a known state (not
  current, or an error while updating it) is reported on every use until the application calls
  `InitializeDataProviderAsync` again.
- **SQLite has no statement time limit.** Its driver's command timeout is the wait for the write
  lock (`BusyTimeoutSeconds`), so `StatementTimeoutSeconds` is ignored, a long statement runs until
  it finishes, and a cancelled token does not stop one under way.

## Reading

- **On SQL Server, a long list of dates, decimals or mixed types is refused.** A list goes as one
  parameter for Guids, `int` and `long` values, enums and text up to 4,000 characters. A list of
  anything else still sends a parameter per value, and over the provider's limit (about 2,000
  values) it throws `InvalidQueryException` before the query runs. Compare a range instead
  (`x.Day >= from && x.Day < to`), or split that list. The other engines have the same rule for
  fewer types: PostgreSQL for dates, at 30,000 values, and SQLite for decimals and floating-point
  numbers, at 2,000.
- **A deep page costs in proportion to the rows it skips.** On PostgreSQL a page 50,000 rows deep
  by an indexed column took 49 ms where a first page took 0.3 ms, because each row passed is
  visited. A feed that goes deep should page by key: a `Where` on the last value seen, the same
  `OrderBy`, then `Take`.
- **A negated list does not match a row whose column is null.** `!names.Contains(x.Name)` leaves
  out the rows with no name, as `x.Name != "a"` does, where the same expression over objects in
  memory would keep them. Add `|| x.Name == null` to keep them.
- **A negated group or text match does not match a row one of its terms cannot be said of.**
  `!(x.Name == "a" && x.Quantity > 1)` leaves out a row with no name and a quantity over 1, and
  `!x.Name.Contains("a")` leaves out a row with no name, as `x.Name != "a"` does, where the same
  expression over objects in memory would keep it or throw. Add `|| x.Name == null` to keep them.
- **On SQL Server, a long text list is compared under the database's default collation**, the
  collation its list type was created with. A column given another collation by hand fails the
  query with SQL Server's collation conflict error once the list passes 200 values. Nucleus
  creates every text column with the default, so this needs a column altered outside it.
- **Text sorts by each engine's own rules.** An `OrderBy` on a text column is written as the
  engine's plain `ORDER BY`, so the order follows the column's collation: case-insensitive under
  SQL Server's usual collations, the database's locale on PostgreSQL, and by code point on SQLite,
  where `"Banana"` sorts before `"apple"`. NULL sorts below every value on every engine. Where
  the same order matters on several engines, order by a column that holds a normalised form.
- **A deferred read runs outside the caller's transaction.** The first read of a lazy collection,
  a linked collection or a `[LinkedObject]`, a collection's `LoadAsync()` and `LoadLinkAsync`, run on a context of
  their own, even for an object a transactional context loaded. They do not see rows the caller's
  transaction has written and not committed, and each takes a connection of its own within
  `MaxConnectionPoolSize` while the caller holds one. On SQL Server without
  `READ_COMMITTED_SNAPSHOT`, a read of rows the caller's own transaction has written waits for that
  transaction, which cannot commit while the thread waits, so the read fails with a `Timeout` after
  `StatementTimeoutSeconds`. Read the collection before writing to it in the transaction, or after
  the commit.
- **A `[LinkedObject]` read through its property is synchronous.** A property cannot be awaited, so
  its first read blocks the thread for the round trip. On the asynchronous path, `Include` it in the
  load or read it with `LoadLinkAsync`. On a load of several rows the first read is one query for
  every row of the load, but a stream's rows each read their own.
- **A row of a load keeps the load's other rows in memory** until a reference is first read on it,
  and then until every reference of its type has been read: the rows share what reads their
  references together. Keeping one row of a large load that never reads a reference keeps them all.
- **A child collection's `LoadAsync()` goes through the ambient runtime**, not the stack that loaded
  the parent, as its implicit read and a linked collection's do. In a process with more than one
  manager, load it with the manager's `LoadChildCollectionAsync(collection, token)`.
- **On SQL Server, reads wait behind saves.** Under the default locking read committed, a load
  whose condition has no index scans its table and waits for any row a concurrent save holds,
  until that save commits. It no longer deadlocks, but it waits. Index the columns you filter by,
  or turn on `READ_COMMITTED_SNAPSHOT` for the database. The provider turns it on for a database it
  creates (`ReadCommittedSnapshotOnCreate`), and logs a warning at initialise when an existing
  database has it off; it never changes an existing database, because the setting needs every
  other connection to it closed and applies to every application that uses it.

## Foreign keys

- **Types whose new rows point at each other in a cycle cannot be saved together.** A save writes
  a type after the types its rows point at; when new rows of two types each point at the other's
  (A to B and B to A), no order serves, the save keeps the order it was given and the key refuses
  the second. Save one side without its reference first, then set it. SQL Server has no deferred
  keys, so no engine defers them.
- **A save that removes a stored row and clears a reference to it in the same save fails.** The
  removal's delete runs first, so a replacement with the same unique value does not collide, and
  the reference still points at the row then. Clear the reference in one save and remove the row
  in the next.
- **On PostgreSQL, a large delete is slower with foreign keys.** PostgreSQL checks every deleted
  row another table's key points at, about 6 microseconds a row as measured: a delete of 50
  parents and their 1,000 children takes about 10 ms with no keys and 16-18 ms with them. A
  delete of many thousands of such rows takes that much longer; the keys are still worth it.
- **A bulk batch whose new rows point at each other and set different columns can be refused.**
  The bulk engine writes each set of columns as its own statement, so a row can be written before
  a row it points at that sets other columns. Give the batch's rows the same columns, or save the
  rows pointed at first.

## Linked collections

- **A connection opened outside Nucleus does not enforce SQLite's keys.** SQLite turns key
  checks on per connection; Nucleus turns them on for its own. A tool or script writing to the
  file runs `PRAGMA foreign_keys = ON` first, or its writes are not checked.
- **The one side of a linked collection is a root.** A child type cannot hold one, because its
  parent's cascade deletes it without loading it, where members could not be checked for.
- **With foreign keys off, a member inserted while its one is deleted is not seen.** The delete
  refuses a one with members by a check in its own transaction; the key a `[LinkedBy]` collection
  names is what stops a concurrent insert, so under `ForeignKeys = false` the check alone stands.

## The object log

- **Entries still queued when the process stops abruptly are lost.** The [object log](object-log.md)
  is written in the background so that a save never waits for it. A host that shuts down by
  disposing its service provider writes what is queued, waiting up to 5 seconds; a crash, a kill or
  a power cut does not. The log is a history for people to read, not a record the data depends on.
- **Entries the database refuses are dropped.** A write of the log that fails is tried again when
  the failure is transient, up to 3 attempts in all, and otherwise dropped with an error in the
  application's log, at most one a minute. A full queue (10,000 entries) drops new entries, with a
  warning at most once a minute.
- **A context a provider hands out directly is not logged**, as it is not audited (see
  [Saving](#saving)). Neither is a delete of rows that went with their owner: the owner's entry
  stands for them.
- **A delete by predicate that matches more than 10,000 rows is one entry**, which says how many
  rows went and links to none of them. Up to 10,000, each row gets an entry of its own, at the cost
  of one read of their IDs before the delete.
- **Nucleus never deletes entries.** The tables grow until the application or the database's own
  tools archive or purge them.
- **A page of history reads the IDs of every entry about the object first.** `LoadHistoryAsync`
  finds the object's entries through their links, by an indexed column, then orders and pages
  them. An object with tens of thousands of entries pays for reading all of their IDs on every
  page; a busy root with a long life is where to expect it.

## Connections and logging

- **SQL Server's notification listener is one connection outside `MaxConnectionPoolSize`.** A
  provider whose contexts or subscriptions watch for changes starts the driver's query
  notification listener, which opens one connection of its own, unpooled, for as long as anything
  watches. Every other connection the provider holds is within the limit.
- **A transactional context cannot join a `TransactionScope`.** No connection enlists in an
  ambient transaction, so opening a transactional context, or saving or deleting through the
  manager, inside a scope fails with `DataContextException` of kind `AmbientTransaction`. Make the
  context's transaction the unit of work: open it with `CreateContextAsync<T>` and commit it.
- **SQLite takes a file path only.** An in-memory database and any `file:` URI, one naming a file
  on disk included, are refused.
