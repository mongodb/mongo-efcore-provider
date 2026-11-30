# MongoDB EF Core Provider Breaking Changes

Please note that this provider **does not follow traditional semantic versioning** of limiting breaking changes to major version numbers. This is because the major version number is used to align with releases of Entity Framework Core.

In order to evolve the provider as we introduce new features, we will be using the minor version number for breaking and significant changes to our EF Core provider. Please bear this in mind when upgrading to newer versions of the MongoDB EF Core Provider and ensure you read the release notes and this document for the latest in breaking change information.

### Models that use complex types now fail validation

#### Old behavior

Complex properties and complex types (`ComplexProperty`, `[ComplexType]`, and complex collections in EF Core 10 and later) were not rejected when the model was built. The provider did not support them, so the complex-typed members were ignored and were not stored in or read from documents.

#### New behavior

Building a model that contains a complex property now throws a `NotSupportedException` from model validation, naming the entity type and property.

#### Why

Complex types are not yet supported. Silently ignoring them hid the fact that data was not being persisted. The check will be removed when complex type support is added.

#### Mitigations

Because the members were ignored before, ignore them explicitly to keep the previous behavior: call `Ignore` on the property in `OnModelCreating` (for example `modelBuilder.Entity<Order>().Ignore(o => o.Address)`), or apply `[NotMapped]` to the property or its type.

### Range, sort and aggregate queries over a numeric property stored as a string now fail on non-numeric stored values

#### Old behavior

For a `int`, `long`, `double` or `decimal` property (nullable or not) stored as a BSON string — through `HasBsonRepresentation(BsonType.String)` or `HasConversion<string>()` — range comparisons, sorting and aggregates ran against the stored string. `Sum` returned `0`, `Min`/`Max`/`OrderBy` compared lexicographically (`"10"` sorts before `"9"`), and `Where(e => e.Price > 50)` matched the wrong documents. A stored value that was not a number was silently ignored or misordered.

#### New behavior

These operations convert the stored string to the property's CLR type on the server (`$convert`), so results are numerically correct. A stored value that is not a valid number (for example `""`, `"abc"`, `"1,000"` or `" 5 "`) now causes the query to fail with a server error. Null and missing values are unaffected. Equality, inequality, `Equals` and `Contains` still compare the stored form and are unchanged.

#### Why

The previous results were silently wrong. Failing on malformed data is preferred to hiding it.

#### Mitigations

Documents written by EF Core always hold valid numbers and are unaffected. If other tools wrote non-numeric values to the property, clean them up first, or filter them out of the query. Range, sort and aggregate predicates over these properties can no longer use an index on the field.

### `ToUpper`, `ToLower`, `ToUpperInvariant`, `ToLowerInvariant` and `Substring` of a null or missing string now produce `null`

#### Old behavior

When a string property that was `null` (or absent from the document) was passed to `ToUpper()`, `ToLower()`, `ToUpperInvariant()`, `ToLowerInvariant()` or `Substring(...)` anywhere the result is returned as data — a `Select` projection, a grouping key, an aggregate selector, a join result selector — MongoDB's `$toUpper`, `$toLower` and `$substrCP` operators returned an empty string. A null value was indistinguishable from an empty string in the results, and `Distinct()` merged the two.

#### New behavior

These calls now return `null` for a null or missing operand, as other EF Core providers do. Stored documents are unchanged; only query results are affected. A chain such as `s.ToUpper().Substring(0, 2)` is guarded once, on its root.

Calls inside predicate lambdas (`Where`, `Any`, `All`, `Count`, `First`/`Single`/`Last` with a predicate, ...) are not rewritten: the empty string cannot surface as data there, and rewriting would defeat the index-friendly forms the driver renders for comparisons such as `ToUpper() == "X"`.

#### Why

The old behavior silently turned null data into an empty string.

#### Mitigations

Code that relied on receiving `""` should handle `null`, for example `(x.S ?? "").ToUpper()` or `x.S == null ? "" : x.S.ToUpper()` in the projection, or `?? ""` / `string.IsNullOrEmpty` on the client. In particular, a further operator applied to the result of one of these calls can now receive `null`: for example `Select(x => x.S.ToUpper().Length)` previously returned `0` for a null `S` and now fails with a server error (`$strLenCP requires a string argument`) instead of returning a wrong value. Also check `Distinct`/`GroupBy` counts over these projections.

### Entity types with their own `DbSet` are no longer embedded when reached by a navigation

#### Old behavior

When an entity type was reached by a reference or collection navigation, it was always configured as an *owned* (embedded) type — stored as a sub-document inside the principal document — even when that same type had its own `DbSet<T>` on the context. A navigation to such a type therefore produced a nested/embedded document rather than a relationship between two collections.

#### New behavior

When the navigated type is already registered in the model as an independent (non-owned) entity — typically because it has its own `DbSet<T>` — it is no longer auto-configured as owned. It is instead treated as a separate entity stored in its own collection, with a foreign key introduced on the dependent. This is what enables cross-collection `Include` / navigation support.

Types that do **not** have their own `DbSet`, and types you explicitly configure with `OwnsOne` / `OwnsMany`, continue to be embedded exactly as before.

The public helper `MongoRelationshipDiscoveryConvention.ShouldBeOwnedType(Type, IConventionModel)` reflects this change: it now returns `false` for a type that is already present in the model as a non-owned (root) entity.

#### Why

To support relationships that span MongoDB collections (the cross-collection `Include` feature). A type that has its own `DbSet` is, by the application's own configuration, a root collection; also embedding it is ambiguous and prevents querying it as a separate collection.

#### Mitigations

If you relied on the previous embed-by-default behavior for a type that *also* has a `DbSet`, configure the relationship explicitly as owned so it continues to be embedded:

```c#
modelBuilder.Entity<Order>().OwnsOne(o => o.ShippingAddress);
```

(or `OwnsMany` for collection navigations). If you want the new separate-collection behavior, no change is required. Models whose embedded types never had their own `DbSet` are unaffected, and the stored documents for those types are unchanged.

### The connection string is no longer written to logs

#### Old behavior

`MongoOptionsExtension.Info.LogFragment`, logged at debug level on `DbContext` initialization, included the connection string with only the password redacted — leaking the username, hosts, and all query-string options.

#### New behavior

`LogFragment` no longer includes the connection string at all; it now reports only `MongoClient`, `ClientSettings`, and `DatabaseName`.

#### Why

A password-only redaction still discloses the account and deployment topology, and can miss other secrets a connection string may carry — such as an AWS secret access key passed via `authMechanismProperties` for `MONGODB-AWS` auth. Logs are also routinely shipped to third parties.

#### Mitigations

Use `DatabaseName` to distinguish contexts, or log non-sensitive parts of the connection string yourself if you need it. `PopulateDebugInfo`'s connection-string hash (`Mongo:ConnectionString`) is unchanged.

### Removing an entity and adding another with the same key in one `SaveChanges` now replaces the stored document

#### Old behavior

When one `SaveChanges` removed an entity and added another with the same primary key, EF Core tracks the two entries as a pair and passes only the added one to the provider. The provider inserted it, so the insert collided with the document still in the collection and failed with `MongoBulkWriteException` (`E11000`, duplicate key on `_id`). The one case that worked was removing an entity that was not stored: for example `Attach` a stub, `Remove` it and `Add` an entity with the same key for a document that did not exist inserted that document.

#### New behavior

The pair is saved as one `ReplaceOne`, as the relational providers save it as one `UPDATE`. The filter is the key and the original concurrency token values of the removed entity, and the replacement is the whole document of the added entity: properties and owned entities that only the old document had are gone. A row version continues from the one it replaces. The write counts as a modification: it is logged as one modified document, and a document that was changed or deleted since it was loaded fails the concurrency check with `DbUpdateConcurrencyException` (reporting the added entity), never an insert. The code that used to throw `MongoBulkWriteException` now succeeds, and the stub case above now throws `DbUpdateConcurrencyException`.

#### Why

Saving a replacement of an entity under the same key is valid in EF Core and worked with the relational providers, but could not be expressed at all with this provider.

#### Mitigations

Code that removed a stub and added an entity to write a document whether or not it exists should check for the document first (`AnyAsync`), or catch `DbUpdateConcurrencyException` and add the entity. Code that caught the duplicate key error from a remove and add of the same key can drop the handler.

### `SaveChanges` now counts updates by the documents they matched, not the documents they changed

#### Old behavior

The number `SaveChanges` returned counted an update only if the server reported the document as modified. An entity whose update wrote the values the document already held, such as one set to `EntityState.Modified` without a change, matched its document but was reported as modified by MongoDB as `0`, so `SaveChanges` returned 0 for it.

#### New behavior

An update counts when it matches its document, whether or not the stored values change, so such a `SaveChanges` returns 1. This is what the relational providers return (the matched row of an `UPDATE`) and what the concurrency check already treated as applied. Inserts and deletes are counted as before.

#### Why

EF Core documents the result as the number of state entries written to the database, and the same save reported different numbers depending on whether the stored values happened to be the same. The replace of a document with an identical one (see above) would also have returned 0.

#### Mitigations

Code that relied on a return value of 0 to tell that nothing changed should compare the entity's values, or check for modified properties, before saving.

### `Random.Next`, `Guid.NewGuid` and `EF.Functions.Random` calls inside an `ExecuteUpdate` setter value lambda now throw

#### Old behavior

A call to `Random.Next(...)` (on any `Random` instance), to `Guid.NewGuid()`, or to `EF.Functions.Random()` inside a **value lambda** of an `ExecuteUpdate` `SetProperty` was evaluated **once** per
execution, and the single result was written to every matched document, whether or not the lambda also read the row:

```c#
context.Orders.ExecuteUpdate(s => s.SetProperty(o => o.Status, o => Guid.NewGuid().ToString()));   // one Guid for every document
context.Orders.ExecuteUpdate(s => s.SetProperty(o => o.Priority, o => o.Priority + Random.Shared.Next(0, 10)));   // one offset for every document
```

#### New behavior

These calls throw `InvalidOperationException`, before anything is written. The text below is the translation-failure detail: it follows EF's
"could not be translated" message, and on EF11 it is the inner exception:

> The setter for 'Order.Status' calls 'Guid.NewGuid', which returns a different value on each call. A bulk update evaluates the setter value once per execution, not once per document, so every matched document would receive the same value. Evaluate the call before the update and pass the result in as a variable if one value for all documents is intended; a distinct value per document needs SaveChanges or one update per document.

Unchanged:

* A value that is not a lambda, `SetProperty(o => o.Status, Guid.NewGuid().ToString())`: it reads as one value for every document, and on EF10 and later
  the C# compiler evaluates it inside your delegate, so the provider only sees the result. It behaves like a variable computed first.
* `DateTime.Now` and `DateTime.UtcNow`: they are evaluated afresh on every execution of the update.
* `Random.NextDouble()`, `NextSingle()`, `NextInt64(...)` and `Guid.CreateVersion7()`: EF Core evaluates these into a query parameter before the
  provider sees the setter, so they still write one value to every matched document without a diagnostic.

#### Why

A value lambda reads as a per-document value, and relational providers evaluate such a function per row, so the same code there writes a
different value to each row. Writing one value to every document without a diagnostic is almost never what the caller meant.

#### Mitigations

If one value for every matched document is intended, evaluate it before the update and use the variable, or pass it as a plain argument:

```c#
var status = Guid.NewGuid().ToString();
context.Orders.ExecuteUpdate(s => s.SetProperty(o => o.Status, status));
```

For a value that differs per document, load the entities and set the property in `SaveChanges`, or issue one `ExecuteUpdate` per document.

### Bulk `ExecuteUpdate`/`ExecuteDelete`: diagnostics payloads, execution strategy and rejected sources and setters changed

#### Old behavior

- `Where` with `OrderBy`/`ThenBy`/`Distinct` was executed as a transactional two-phase operation.
- A setter on the primary key was sent to the server, which rejected it (`MongoWriteException`). A setter on the type discriminator
  was written, changing the type of every matched document.
- `OfType<TDerived>()` was rejected, and a bulk operation on a derived-type `DbSet` was not scoped by the discriminator, so it affected
  every document in the hierarchy's collection.
- `MongoBulkDeleteEventData`/`MongoBulkUpdateEventData` carried no strategy, command or matched count, one `Executing` event was raised per
  operation, and the log message did not include the strategy or command. On the two-phase path `Elapsed` was measured from the start of
  phase 2, and the `Executed` bulk update message reported only `Modified=...`.

#### New behavior

- `Where` with `OrderBy`/`ThenBy`/`Distinct` runs as a single `deleteMany`/`updateMany`. It no longer needs a transaction and is atomic per
  document only. `Skip`/`Take` and `OfType<TDerived>()` use the two-phase operation, which writes in batches of up to 50,000 ids inside
  one transaction.
- A setter on the primary key or the discriminator is rejected before anything is written (`InvalidOperationException`).
- `OfType<TDerived>()` is supported and scoped by the discriminator. A bulk operation on a derived-type `DbSet` is rejected
  (`InvalidOperationException`); query the root type and narrow it with `OfType<TDerived>()` instead.
- The event data types gained `Strategy`, `Command` (redacted to `?` unless sensitive-data logging is on), `LogSensitiveData` and, for updates,
  `MatchedCount`. The `Executing` log message now reads `Strategy=..., Targets=..., Command=...`, and the `Executed` bulk update message
  adds `Matched=...`. A large two-phase operation raises one `Executing` event per batch (each with its own `TargetCount`) and one
  `Executed` event. On the two-phase path `Elapsed` on both events is measured from before phase 1, so it includes the read that collects
  the target ids. The old event data constructors are kept.

The `MongoQueryContext` and `MongoQueryContextFactory` constructors gained an overload that takes the `Update`-category logger; the old
constructors remain and resolve the logger themselves.

#### Why

A transaction for an ordering or `Distinct` that does not change which documents match was unnecessary cost and made those operations fail on
standalone deployments. Writing the primary key or discriminator corrupted documents, and a derived-type `DbSet` deleted or updated documents of
other types. The diagnostics changes make the operation observable.

#### Mitigations

If you depended on ordering or `Distinct` running in a transaction, open an explicit transaction around the call. Replace a bulk operation on a
derived-type `DbSet` with one on the root type narrowed by `OfType<TDerived>()`. If you subscribe to the events, expect more than one
`Executing` event for a large two-phase operation and read the totals from `Executed`.

## Breaking changes in 8.4.0 / 9.1.0 / 10.0.0

### The element name for discriminators may have changed

#### Old behavior

Discriminator properties not explicitly configured with an element name may not be mapped to `_t`. For example, `modelBuilder.Entity<Foo>().HasDiscriminator<string>("_t")` when used with `CamelCaseElementNameConvention` would result in an a discriminator field called `T` in BSON documents. This means that you may get exceptions because EF Core assumes the discriminator is mapped to `_t`.

#### New behavior

Discriminator properties are always mapped to `_t` unless an explicit element name is provided.

#### Why

By convention, discriminators in MongoDB document should be called `_t` to ensure interoperability between different tools, etc. This is similar to how the document ID is always in `_id`.

#### Mitigations

Consider updating discriminators in all documents to `_t` to conform with convention. If this is not possible, then the element name for a discriminator property can be explicitly configured. For example:

```c#
modelBuilder.Entity<Foo>().Property<string>("_t").HasElementName("T");
```

Note that, by default, discriminator properties in shadow state are called "Discriminator", so you may need to do this:

```c#
modelBuilder.Entity<Foo>().Property<string>("Discriminator").HasElementName("discriminator");
```

## Breaking changes in 8.3.0 / 9.0.0

Nullable properties configured with an alternative BSON representation either by the `[BsonRepresentation]` attribute or `HasBsonRepresentation()` fluent API were not being applied in previous versions. This has been fixed but you will remedy the discrepancy one of two ways:

### Continue to use the default representation

If it is not critical you use the alternative BSON representation you can do this by simply removing the configuration from your application before it starts.

or

### Update affected elements to new representation

As part of your upgrade process you can use the [updateMany](https://www.mongodb.com/docs/manual/reference/method/db.collection.updateMany/) method per affected MongoDB collection to rewrite any affected nullable properties/elements into the desired BSON representation using the `$convert`  operation.

An example of converting a `dateOfBirth` element in a collection named `people` from a BSON `date` into a BSON `int` representation would look like this:

```js
db.people.updateMany(
   { dateOfBirth: { $type: "date" } },
   [
      {
         $set: {
            dateOfBirth: {
               $convert: {
                  input: "$dateOfBirth",
                  to: "int",
                  onNull: null
               }
            }
         }
      }
   ]
)
```

## Breaking changes in 8.2.0

No explicit breaking changes are intended in this EF Core Provider release but the underlying [MongoDB.Driver has many breaking changes in the 3.0 release](https://www.mongodb.com/docs/drivers/csharp/v3.0/upgrade/v3/#version-3.0-breaking-changes). If you are using the MongoDB C# Driver explicitly you will likely be affected there and even if not you should ensure compatibilty with your application and data.

## Breaking changes in 8.1.0

This release sees a number of breaking changes deemed necessary to implement the new features and provide for a robust provider experience. They are:

- MongoDB transactions are now required by default
- Guid binary format is changing
- CreateDatabase recommended at start-up
- IMongoClientWrapper interface changes
- Convention tweaks

Please see the following sections for more details.

### MongoDB transactions are now required by default

The MongoDB EF Core Provider 8.1.0 introduces optimistic concurrency support and automatic transactions inside `SaveChanges` and `SaveChangesAsync` to ensure all changes commit together or rollback together as part of the "unit of work" philosophy of Entity Framework Core.

To ensure data integrity transactions are enabled by default in 8.1.0 which means a MongoDB server configuration that supports transactions is required.

If you are already running MongoDB 5.0 or above in load balanced, sharded, or replica set configurations you should be unaffected by this change.

If, however, you are running MongoDB Server:

- With a version prior to 5.0 you will need to upgrade, this provider is not supported with MongoDB versions prior to 5.0
- In standalone mode (perhaps for local development) you can reconfigure your standalone server to a single-instance replica set
- In a container environment switch to a single-instance replica set container if one is available

To reconfigure a standalone server please follow the [Convert a Standalone MongoDB to a Replica Set guide](https://www.mongodb.com/docs/manual/tutorial/convert-standalone-to-replica-set/).

Alternatively, if you are absolutely sure you do not wish to use transactions, (and therefore not use optimistic concurrency) then you can disable automatic transactions inside `SaveChanges` and `SaveChangesAsync` by setting `Database.AutoTransactionBehavior = AutoTransactionBehavior.Never` on your `DbContext` subclass as part of the setup.

### Guid binary format is changing

The default version for Guid storage in the MongoDB .NET/C# Driver and in prior versions of EF Core Provider is the `CSharpLegacy` binary format which has a number of issues when being read by different drivers. To alleviate this problem we are switching to the `Standard` format which does not suffer from these problems.

If your database exists specifically for your EF Core provider application and has data already in use we recommend you write a script to convert the Guids from the `CSharpLegacy` to `Standard` format. If your database is already using Guids and is shared with other non-EF Core Provider applications we recommend you switch them all to the `Standard` Guid format and not rely on any other kind of binary serialization format to avoid such incompatibilities.

Please also note that because the EF Core Provider relies on the MongoDB .NET/C# Driver to perform the low-level operations that the `BsonDefaults.GuidRepresentationMode` will be set to `GuidRepresentationMode.V3` when using the new 8.1.0 or later versions of this provider. Using the MongoDB C# Driver in your application at the same time must also use this mode.

### CreateDatabase recommended at start-up

Previous versions of this provider did not actually create either the database or collections inside `CreateDatabase` or `CreateDatabaseAsync` and instead left them to be implicitly created as documents were written.

With the move to transactional `SaveChanges` this is no longer recommended as it may cause snapshot issues in some server configurations.

Instead it is recommended you call `EnsureCreated` or `EnsureCreatedAsync` during your application start-up. This will call `CreateDatabase` (even if it already exists) which will create any missing expected collections based on the configured metadata for your `DbContext` subclass. This will not affect any existing collections or data and is recommended to avoid a `SaveChanges` or `SaveChangesAsync` operation from causing schema changes during a transaction which can result in snapshot exceptions on some configurations.

### IMongoClientWrapper interface changes

Transactions and database creation work has meant that the `IMongoClientWrapper` interface has changed. It is not recommended you implement this interface yourself as it exists solely to provide EF service registration for the concrete implementation `MongoClientWrapper` class.

### Convention tweaks

- The previously undocumented `CamelCaseElementNameConvention` was incorrectly using the class name and not the property name
- Some other conventions were not sealed and had virtual methods that made no sense, these have been corrected
- Some conventions took unnecessary constructor arguments for unneeded dependencies, these have been removed


