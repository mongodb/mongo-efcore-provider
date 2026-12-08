---
area: Storage, update pipeline & transactions
scope: ["src/MongoDB.EntityFrameworkCore/Storage/**"]
reviewer-agent: storage-reviewer
adjacent-areas: [Query, Metadata, Serializers, Infrastructure]
---

# Storage — AGENTS.md

## Scope

The runtime execution layer. Wraps `IMongoClient` / `IMongoDatabase` / `IMongoCollection<BsonDocument>`, translates EF's `IUpdateEntry` change set into MongoDB write operations, manages transactions and sessions, creates databases / collections / indexes / vector indexes, and supplies type mappings and MongoDB-specific `ValueConverter`s.

In: client wrapper, database wrapper, transaction manager + transaction wrapper, update / bulk-write pipeline, database creator (incl. vector-index creation and model seeding), type-mapping source, MongoDB-specific value converters (ObjectId ↔ string, Decimal128 ↔ decimal), row-version handling, BSON-binding helpers used during shaping.

Out: BSON serialization (Serializers area), entity / property metadata (Metadata area), query translation (Query area), client construction from a connection string / settings (Infrastructure area — `MongoOptionsExtension` builds the client; Storage wraps and consumes it).

## SaveChanges flow

```
DbContext.SaveChanges()
  → MongoDatabaseWrapper.SaveChanges(IList<IUpdateEntry>)
      │
      ├─ promote owned-entity entries to their document-root parents (GetAllChangedRootEntries)
      ├─ MongoUpdate.CreateAll(rootEntries)
      │      Added    → InsertOneModel<BsonDocument>
      │      Modified → UpdateOneModel<BsonDocument>  (filter = _id + concurrency tokens; update = $set)
      │      Deleted  → DeleteOneModel<BsonDocument>  (filter = _id + concurrency tokens)
      │      RowVersion is incremented in place via SetStoreGeneratedValues
      │
      ├─ AddEntriesPromotedDuringSave (re-sync EF's tracker for promoted roots)
      │
      ├─ decide transaction mode (AutoTransactionBehavior):
      │      Always (default) → wrap in implicit transaction
      │      WhenNeeded       → wrap iff operationCount > 1
      │      Never            → no transaction; concurrency checks lose their guarantee
      │
      ├─ MongoUpdateBatch.CreateBatches(updates)  — one batch per collection (in order of first appearance),
      │      writes ordered deletes, then updates, then inserts
      ├─ for each batch: IMongoCollection<BsonDocument>.BulkWrite(session, models)
      │      AssertWritesApplied[Async]() → if matched/inserted/deleted counts disagree, log
      │          CoreEventId.OptimisticConcurrencyException (runs ThrowingConcurrencyException interceptors),
      │          then throw DbUpdateConcurrencyException unless an interceptor suppressed it
      │
      └─ commit / rollback the implicit transaction
```

## Key entry points

- `IMongoClientWrapper` / `MongoClientWrapper` — wraps `IMongoClient`/`IMongoDatabase`; lazy-initializes them, supplies `GetCollection<T>(...)`, `StartSession(...)`, and `Execute<T>(MongoExecutableQuery)`. Also where Queryable Encryption auto-schema gets injected at client construction.
- `MongoDatabaseWrapper` — EF's `IDatabase` implementation; orchestrates the SaveChanges pipeline. **Not** an interface to implement — users go through EF's `DbContext.SaveChanges()`.
- `IMongoTransactionManager` + `MongoTransactionManager` + `MongoTransaction` + `MongoTransactionEnlistmentManager` — transaction control. `MongoTransaction` wraps `IClientSessionHandle` with a strict `Active → Committed | RolledBack | Failed → Disposed` state machine. Ambient `System.Transactions` are explicitly rejected: `MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction()` runs first in `SaveChanges[Async]`, `MongoBulkOperationExecutor.Execute[Async]` and every `MongoDatabaseCreator` method that creates or deletes (`EnsureCreated`, `EnsureDeleted`, `CreateIndex`, `CreateMissing*`; the `WaitFor*` pollers are exempt), so a write never silently ignores a `TransactionScope`. Any new command that writes documents must call it.
- `IMongoDatabaseCreator` / `MongoDatabaseCreator` — `EnsureCreated` / `EnsureDeleted`, collection creation, index and vector-index creation, seed-data application (seeds use a standalone `IUpdateAdapter` and the same update pipeline).
- `MongoUpdate` + `MongoUpdateBatch` — the EF-`IUpdateEntry` → `WriteModel<BsonDocument>` converter and its batch grouping (by collection name).
- `MongoTypeMapping` + `MongoTypeMappingSource` — EF type-mapping infrastructure with MongoDB awareness (`ObjectId`, `Decimal128`, `BinaryVectorFloat32`/`Int8`/`PackedBit`, collections, dictionaries).
- `ValueConversion/MongoValueConverterSelector` and the seven converter files under `ValueConversion/` — bidirectional converters for `ObjectId ↔ string` and `Decimal128 ↔ decimal`.
- `BsonTypeHelper`, `BsonBinding`, `RowVersion` — small helpers (BsonType ↔ string for index specs; document-field accessor expressions for shapers; row-version detection and increment).

## Boundaries with adjacent areas

- **vs Infrastructure.** `MongoOptionsExtension` (Infrastructure) carries the user's connection config and *constructs* the `MongoClient` (or accepts one). `MongoClientWrapper` (Storage) is the runtime wrapper; it depends on the resolved client.
- **vs Metadata.** Storage reads metadata extensively (`GetCollectionName`, `GetElementName`, `IsRowVersion`, owned-entity shape, primary key) — but never writes annotations. New metadata for the update path goes in Metadata; Storage just consumes it.
- **vs Serializers.** `MongoUpdate.WriteProperty` looks up serialization info via `BsonSerializerFactory.GetPropertySerializationInfo(property)` and writes BSON through the resulting `IBsonSerializer`. Storage never serializes BSON directly; if you find a `BsonWriter` / `BsonReader` here, that's almost certainly a layering mistake.
- **vs Query.** `MongoClientWrapper.Execute(MongoExecutableQuery)` is the seam — Query area produces the `MongoExecutableQuery`, Storage executes it via the driver. The wrapper doesn't translate; the visitors don't execute.
- **vs Query — bulk `ExecuteUpdate`/`ExecuteDelete` (EF9+).** `MongoBulkOperationExecutor` runs server-side bulk writes (`deleteMany`/`updateMany`, single-command or transactional two-phase) from a `MongoBulkPlan` the Query pipeline builds. Unlike the read seam (which crosses as data), the plan carries `Func<QueryContext, …>` translation delegates that the executor invokes at runtime — so a translation failure surfaces from a Storage frame (`TranslateBulkOrThrow` maps it to EF's canonical "could not be translated"). The executor resolves `IMongoClientWrapper`/`IDiagnosticsLogger` from the `QueryContext`; it does **not** translate.
- **Two transaction-orchestration paths exist — keep them in sync.** `MongoDatabaseWrapper.SaveChanges` starts its implicit transaction directly via `MongoTransaction.Start` (and honors `AutoTransactionBehavior.WhenNeeded`, count-based). The bulk two-phase path (`MongoBulkOperationExecutor.RunInBulkTransaction`) goes through `database.BeginTransaction()` (so phase-1 reads see `Database.CurrentTransaction`) and always begins for two-phase; `MapBulkTransactionFailure` is the single decision point that maps a standalone-deployment failure to an actionable error, both when the transaction is started and when one is thrown from inside the body (phase 1 or phase 2). A change to transaction policy (a new `AutoTransactionBehavior`, retry, standalone handling) must be applied to **both**.
- **vs the driver.** Storage is allowed to call `IMongoClient`, `IMongoDatabase`, `IMongoCollection<BsonDocument>`, `IClientSessionHandle`, and `IndexKeysDefinitionBuilder` directly. No other area should.

## Common pitfalls

- **Owned-entity root promotion** (`MongoDatabaseWrapper.GetAllChangedRootEntries`). Owned entries are replaced by their document root, and an Unchanged root with a modified owned child is promoted to Modified. Don't filter the entry list before promotion.
- **Cross-collection consistency is per-collection.** Each collection gets its own `BulkWrite`. Even inside an implicit transaction, you're trusting the transaction — not the bulk — for cross-collection atomicity. Don't reason about `BulkWrite` as if it were the unit of atomicity.
- **Write order within a collection is deletes, then updates, then inserts** (`MongoUpdateBatch.CreateBatches`), because EF Core supplies the entries Added, Modified, Deleted and an insert would otherwise reach the server before the delete or update that frees the unique-indexed value it takes. The grouping covers the whole update list (one batch per collection, in order of first appearance), not just consecutive updates. Among the updates, `MongoUniqueValueOrderer` puts one that moves a unique index value away before the one that takes it (best effort: values compare as EF Core compares keys, so a case-insensitive collation or a multikey array is not seen, and keys with a `null` are skipped). Two updates that swap values are a cycle and fail with a duplicate key error, as the relational providers fail with a circular dependency. A delete and an add with the same primary key is not an ordering problem (EF pairs them into one replace, EF-490).
- **A failed bulk write is reported as `DbUpdateConcurrencyException` when a delete or update before the failed write matched nothing** (`TryCreateConcurrencyExceptionForFailedWrite`): with deletes first, a delete that failed its concurrency check leaves the document holding the unique value a later insert then collides with, and the failed check is the cause. It goes through the same logging and `ThrowingConcurrencyException` interception as a count mismatch; the thrown exception keeps the driver exception as its inner exception, but the logged one does not (the driver's message holds the duplicate key's values). If an interceptor suppresses it, the original driver exception is thrown, since the write did fail.
- **`AutoTransactionBehavior.Never` disables optimistic concurrency.** Concurrency tokens still go into the WHERE clause, but without a transaction the row-version increment isn't guaranteed atomic with the read of the original.
- **Concurrency-filter values are *original* values** (`entry.GetOriginalValue(property)`), not current. Switching to current values silently corrupts conflict detection.
- **A conflict goes through EF's update logger before it throws** (`AssertWritesApplied[Async]`): it logs `CoreEventId.OptimisticConcurrencyException` and runs `ISaveChangesInterceptor.ThrowingConcurrencyException[Async]`, and an interceptor that suppresses it makes `SaveChanges` carry on, counting the unapplied operations as applied (as the relational providers do). Keep the sync and async paths in step, and keep entity values, keys and tokens out of the exception text: it is logged with no sensitive-data gate.
- **RowVersion increments before serialization.** If serialization fails, the in-memory value is already advanced. Callers should expect that on retry-after-failure they may need to re-read the entity. The ordering inside `MongoUpdate.ConvertModified` is `CreateWhereFilter` (captures original concurrency-token values) → `SetStoreGeneratedValues` (increments the in-memory row version) → `WriteEntity` (serializes the post-increment value into the `$set` update); reordering breaks the contract that the WHERE clause matches the pre-increment value while the `$set` writes the post-increment one.
- **A row version is only generated for a non-nullable `int`/`uint`/`long`/`ulong` or a `byte[]`** (`RowVersion.IsRowVersion`). A `byte[]` is the same counter as a `ulong`, held as 8 big-endian bytes (empty/null counts as 0, any other length throws on write, before the in-memory value changes); it is stored as binary in `_version` (unless an element name is configured, as `CamelCaseElementNameConvention` does), like the numeric types. Any other `IsRowVersion`/`[Timestamp]` property (or concurrency token with `ValueGenerated.OnAddOrUpdate`) would never change, so `MongoModelValidator.ValidateRowVersionTypes` rejects it (otherwise a concurrency check that never fails). A new generated type must be added to `RowVersion.IsRowVersion` (which the validator's check derives from), to `RowVersion.GetRowVersion` (which generates the value; any type it does not special-case must be an `INumber<T>`) and to `RowVersion.SupportedTypeDescription` (the list the validator's message gives).
- **An entity removed and another added with the same primary key is one `ReplaceOne`** (`MongoUpdate.ConvertReplaced`, EF-490). EF Core pairs the entries (the Added entry's `SharedIdentityEntry` is the Deleted one) and leaves the Deleted one out of the entries to save, as the relational providers then send one `UPDATE`; the provider only sees the Added entry, so inserting collides on `_id`. The replace's filter is the key plus the *removed* entry's original concurrency token values (a changed or deleted document is a conflict, never an upsert), the replacement is the new entity's whole document (nothing of the old one survives), and the row version continues from the replaced one (`ContinueRowVersions`) so a stale context can't match a restarted version (only when the removed entity has a row version of the same name and type: with another shape the new entity's version simply starts again). Only an Added entry paired with a Deleted one is a replace; a Deleted entry paired with a Modified one (`Remove` then `Update` of the same key) is still just a `$set` of the modified properties, as before. It is counted as modified (`MongoUpdate.IsUpdate`: `MongoUpdateBatch.Modified`, the match-count check, the log counts) and reported as the Added entry; `MongoUpdate.Replaced` holds the removed one.
- **`SaveChanges` counts updates by matched documents, not modified ones** (`AssertWritesApplied`). MongoDB reports a `$set` or replace that writes the values already stored as `matched=1, modified=0`; the relational providers return the matched row, and the concurrency check already treats a match as applied.
- **Implicit transactions roll back on Dispose.** If `SaveChanges` throws before the explicit commit, `MongoTransaction.Dispose` aborts. Don't add `try { Commit() } catch` that swallows — let it propagate.
- **Idempotency of `EnsureCreated`.** It re-applies seeds and re-creates indexes; duplicate-key errors during seeding are tolerated by design. Tighten that contract carefully.
- **Multi-EF type-mapping shifts.** `MongoTypeMappingSource` has `#if EF8 || EF9` branches for dictionary comparers (EF10 reworked the comparer signatures). Changes need to compile under all three.

## How to test

- Unit tests (helpers, value converters): `tests/MongoDB.EntityFrameworkCore.UnitTests/Storage/`.
- Functional tests (transactions, EnsureCreated, index creation): `tests/MongoDB.EntityFrameworkCore.FunctionalTests/Storage/`.
- Update-path tests (SaveChanges with various entity states, concurrency, owned entities): `tests/MongoDB.EntityFrameworkCore.FunctionalTests/Update/`.

```bash
dotnet test MongoDB.EFCoreProvider.sln -c "Debug EF10" --no-build \
  --filter "FullyQualifiedName~Storage|FullyQualifiedName~Update"
```
