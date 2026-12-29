# MongoDB EF Core Provider Breaking Changes

Please note that this provider **does not follow traditional semantic versioning** of limiting breaking changes to major version numbers. This is because the major version number is used to align with releases of Entity Framework Core.

In order to evolve the provider as we introduce new features, we will be using the minor version number for breaking and significant changes to our EF Core provider. Please bear this in mind when upgrading to newer versions of the MongoDB EF Core Provider and ensure you read the release notes and this document for the latest in breaking change information.

## Breaking changes in the next release

### Vector index names that would collide are now qualified

This affects only models with more than one vector index of the same name in one collection, with every query provider.

#### Old behavior

The default name of a vector index is the property name followed by `VectorIndex`, so vector indexes on same-named properties of different owned types got the same name. Only one of them was created, with no error.

#### New behavior

- When default names would collide, each index on an owned type is prefixed with its path, for example `Front_VecVectorIndex` and `Back_VecVectorIndex`. An index on the document root keeps `VecVectorIndex`. A default name is also prefixed when it matches an explicit name given to a different index. Names that don't collide are unchanged.

#### Why

Index names must be unique within a collection, so the other indexes could never be created.

#### Mitigations

- Create the new indexes, for example with `Database.CreateMissingVectorIndexes`, before querying. The index created under the old name is not removed, so drop it once it is no longer used.
- Queries that pass the old name in `VectorQueryOptions.IndexName` must be updated.
- To choose the names yourself, or to keep the existing index, name each index in `HasIndex`.

### `WaitForVectorIndexes` and `WaitForSearchIndexes` throw when the timeout expires

#### Old behavior

If the timeout expired between two status checks, the wait could return normally while an index was still building. This includes the wait made by `EnsureCreated`.

#### New behavior

The wait throws `InvalidOperationException` ("Index creation timed out...") if an index is not ready at the timeout.

#### Why

A normal return means the indexes are ready to query.

#### Mitigations

Pass a longer timeout, or `TimeSpan.Zero` to wait without one.

### Queryable Encryption schemas now describe value-converted properties and shared collections as they are stored

This affects only models that use Queryable Encryption, with every query provider.

#### Old behavior

- The schema declared an encrypted property with a value converter as its CLR type, not the type the converter stores. For example, an enum with `HasConversion<string>()` was declared as `int`. Inserting a non-null value into such a property failed, because the stored value did not match the schema.
- The schema was generated for each entity type instead of for each collection. If more than one entity type in a collection had encrypted properties, including inherited ones, the first query or save threw `ArgumentException` ("An item with the same key has already been added").
- If one entity type encrypted an element and another in the same collection stored that element as a different type, the model was accepted. Saving a value from the second entity type then failed.

#### New behavior

- `QueryableEncryptionSchemaGenerator.GenerateSchemas`, and the schema the provider gives the client, declare the `bsonType` that the converter stores. An explicit BSON representation still takes precedence. Properties without a converter, or whose converter stores the same BSON type, are unchanged.
- One schema is generated for each collection, merging the encrypted elements of every entity type stored in it.
- Model validation throws `InvalidOperationException` when entity types sharing a collection:
  - encrypt the same element differently,
  - use the same data key for different elements,
  - store an element that another of them encrypts as a different BSON type, or
  - store an array where another of them has a nested encrypted element.
- Range encryption is validated against the stored type, so it is now accepted for a string stored as an `int` and rejected for an enum stored as a string.

An unencrypted property on an element that another entity type encrypts is still accepted when both store the same BSON type. Its value is encrypted too, as before.

#### Why

The schema has to match the stored documents, and MongoDB applies it to a collection and not to an entity type. The mismatches failed when data was saved, and are now either corrected or reported when the model is built.

#### Mitigations

- Recreate any collection that was created with the wrong `bsonType`. The server keeps the schema a collection was created with, so inserts into it fail with `Document failed validation` (code 121) until it is recreated.
- If validation now rejects the model, give the conflicting properties different element names with `HasElementName`, or configure them identically. An application that only read the data, or never saved the conflicting entity type, could run with such a model before.
||||||| parent of fe5f3af3 (EF-528: Document the driver 3.14.2 integer division change as a breaking change)

### Integer division in a query is now truncated on the server

This applies when the query runs on the driver's LINQ provider: the default `DriverLinq` query provider, and any query that `Native` hands to it. The native translator already truncated integer division.

#### Old behavior

The MongoDB C# driver 3.14.1 translated `a / b` over integer operands to a bare `$divide`, which returns a double. The query then behaved differently from C#:

- A projection of an integer quotient into an `int` property (for example `new { A = o.Id / (o.Id / 2) }`) threw `FormatException` ("Truncation resulted in data loss") when the fractional result was read back.
- An integer quotient inside a larger expression, such as a `DateTime` add or an aggregate, was computed with the fractional part retained.

#### New behavior

The provider now depends on driver 3.14.2, which truncates integral division toward zero and returns the C# result type (driver ticket CSHARP-6314). The same queries now run, return the truncated value, and the generated MQL wraps the `$divide` in a conversion (`$toInt` or `$toLong`). Casting an integer quotient to `double`, as in `(double)(a / b)`, now returns the truncated value, as in C#. `ulong` operands stored as `Int64` above 2^53 are divided with double precision.

#### Why

The previous results differed from the same expression evaluated in memory, and some queries failed when they should have run. The behavior comes from the driver, and the provider cannot opt out of it while depending on 3.14.2 or later.

#### Mitigations

Results that relied on the fractional part of an integer division change. Cast an operand to `double` or `decimal` before dividing (`(double)a / b`) to keep the fraction. Queries that used to throw `FormatException` for this reason can have the workaround removed. The MQL for these queries changes, so an index or a test that matches the old pipeline text needs updating.

## Breaking changes in 8.5.0 / 9.2.0 / 10.1.0

The default `MongoQueryProvider` is `DriverLinq`, the driver's LINQ provider that earlier releases use. The entries below are changes from the latest release that apply by default. Each says which query providers it affects; where it says "every query provider" or "default and `DriverLinq`", `DriverLinq` is affected too, so selecting it does not restore the previous behavior.

Differences that appear only if you opt in to the `Native` or `NativeOnly` query provider are not changes from earlier releases. They are listed in [Opting in to the native query provider](#opting-in-to-the-native-query-provider) below.

### Commands that write to the database throw `NotSupportedException` when an ambient `System.Transactions` transaction exists

#### Old behavior

Inside a `TransactionScope` (or any other ambient `Transaction.Current`) the provider ignored the scope:

- `SaveChanges` and `SaveChangesAsync` wrote in the provider's own implicit MongoDB transaction, or with no transaction (or in the explicit transaction, if one had been started with `Database.BeginTransaction()` before the scope).
- `ExecuteUpdate` and `ExecuteDelete` (and their async versions) that run as a single command wrote outside the scope, in the explicit transaction if one was open.
- `EnsureCreated` and `EnsureCreatedAsync` created the collections, indexes and seed data.
- `EnsureDeleted`, `EnsureDeletedAsync`, `CreateIndex`, `CreateMissingIndexes`, `CreateMissingVectorIndexes`, `CreateMissingSearchIndexes` and their async versions ran outside the scope.

Disposing the scope without calling `Complete()` did not undo any of it. `ExecuteUpdate` and `ExecuteDelete` queries that need two phases (for example with `Take`) already threw `InvalidOperationException` ("An ambient transaction has been detected...") when they had to start their own transaction. With `AutoTransactionBehavior.Never` they threw a different `InvalidOperationException`, and when an explicit transaction was already open they joined it and ran.

#### New behavior

`SaveChanges`, `SaveChangesAsync`, `ExecuteUpdate`, `ExecuteDelete`, `EnsureCreated`, `EnsureDeleted`, `IMongoDatabaseCreator.CreateIndex`, `IMongoDatabaseCreator.CreateMissingIndexes`, `IMongoDatabaseCreator.CreateMissingVectorIndexes`, `IMongoDatabaseCreator.CreateMissingSearchIndexes` and their async versions throw `NotSupportedException` ("The MongoDB EF Core Provider does not support ambient transactions...") when `Transaction.Current` is set, before anything is written or created, whatever the `AutoTransactionBehavior` and even if an explicit transaction is open. The async methods report this through the returned `Task`. `EnsureCreated` throws even when the database already exists and there is nothing to create. This includes the two-phase `ExecuteUpdate` and `ExecuteDelete`, which now throw `NotSupportedException` instead of `InvalidOperationException`.

Not changed:

- `Database.BeginTransaction()` under a scope still throws `InvalidOperationException`.
- A `SaveChanges` with nothing to save does not reach the provider, so it still succeeds under a scope.
- `WaitForVectorIndexes` and `WaitForSearchIndexes` (and their async versions) only poll the server and are not guarded.

#### Why

The MongoDB driver has no `System.Transactions` integration, so the scope can neither commit nor roll back the writes. Code that relied on the scope for atomicity got neither, and no error.

#### Mitigations

Use an explicit transaction (`context.Database.BeginTransaction()`) or the implicit transaction that `SaveChanges` creates, and remove the `TransactionScope`. If a scope has to stay in place for other resources, run the MongoDB calls inside `new TransactionScope(TransactionScopeOption.Suppress)`, accepting that they are not part of the scope. Call `EnsureCreated` outside any scope.

### A `byte[]` row version is now generated and stored as `_version`; a row version of any other unsupported type is rejected

#### Old behavior

A property configured with `IsRowVersion()` or `[Timestamp]` (or, equivalently, as a concurrency token with `ValueGeneratedOnAddOrUpdate()`, which EF cannot tell apart) was accepted whatever its type. The provider generated row versions only for a non-nullable `int`, `uint`, `long` or `ulong` (it increments the value on every write and stores it as `_version`). Any other type, such as the `byte[]` used with SQL Server `rowversion`, was treated as an ordinary property that nothing ever changed, stored under its own element name, so the concurrency check in the update filter always matched and a conflicting `SaveChanges` succeeded without a `DbUpdateConcurrencyException`.

#### New behavior

- A `byte[]` row version is generated by the provider. It holds an 8-byte big-endian unsigned counter, the same counter as a `ulong` row version: an empty or `null` value (a new entity) is stored as 1, and every write stores the previous value plus one. It is stored as binary (subtype 0) in the `_version` element, like the numeric row versions, instead of under the property's own element name. An element name configured for the property (`HasElementName`, `[BsonElement]`, `[Column]`, or `CamelCaseElementNameConvention`, which gives `version`) takes precedence over `_version`, as it already did for the numeric row versions.
- The value is generated by the provider, so do not assign it. A `byte[]` row version that is neither empty nor exactly 8 bytes (for example a `Guid.NewGuid().ToByteArray()` that an application assigned to work around the old behavior) is refused with `InvalidOperationException` when `SaveChanges` runs, and nothing is written. An 8-byte value is read as the counter and incremented. A counter that has reached the maximum (all bytes `0xFF`) throws `OverflowException`; the numeric row versions wrap instead.
- The model validator throws `NotSupportedException` for a row version of any other type (including a nullable `int?`, a `Guid`, an enum), naming the property and the supported types.
- EF represents a row version as a concurrency token with `ValueGenerated.OnAddOrUpdate`, and cannot tell the two apart. So a property configured as a concurrency token (`IsConcurrencyToken()`, `[ConcurrencyCheck]`) **and** as `ValueGeneratedOnAddOrUpdate()` whose type the provider cannot update automatically (anything other than a non-nullable `int`, `uint`, `long`, `ulong` or a `byte[]`) also fails validation with `NotSupportedException`. This includes a token that the application keeps up to date itself, for example a `DateTime` or `Guid` that it sets on every update. That configuration worked before, because the provider writes current values and filters on original values. A plain concurrency token of any type, without `ValueGeneratedOnAddOrUpdate()`, is still accepted.

#### Why

A row version that never changed gave a false sense of optimistic-concurrency protection: it never detected a conflict. `byte[]` is the shape relational users expect, and it is only a 64-bit counter, so the provider can generate it. Failing at startup for the types it still cannot generate is safer than losing an update silently.

#### Mitigations

Existing documents are not migrated. A `byte[]` row version that was stored under the property's own element name is no longer read from it: the property now reads `_version`. If the property is non-nullable (nullable reference types enabled), a document without `_version` cannot be materialized ("Document element is missing for required non-nullable property"). If it is nullable, such a document loads with a `null` version and its first update stamps `_version` as 1, leaving the old element in the document. To keep using the old element, map the property to it (`HasElementName("Version")`, `[BsonElement]` or `[Column]`); the stored value must then be `null`, empty or exactly 8 bytes, and the counter continues from it. Or add a `_version` element holding an 8-byte big-endian binary value to the documents. A model that uses `CamelCaseElementNameConvention` already stored a row version under its camel-case name, so it is not affected by the element name change.

For a row version of an unsupported type, use a non-nullable `int`, `uint`, `long`, `ulong` or a `byte[]`. Remove any code that assigns a `byte[]` row version.

If validation now fails for a concurrency token configured with `ValueGeneratedOnAddOrUpdate()` because the provider cannot update its type automatically, remove `ValueGeneratedOnAddOrUpdate()` (and `IsRowVersion()` or `[Timestamp]`, which imply it), keep the property as a plain concurrency token, and set the token manually on every update. The update filter compares the token's original value, so a conflict is only detected if every writer changes the value. For example:

```csharp
// Before: fails validation, because the provider cannot generate a DateTime row version
modelBuilder.Entity<Order>().Property(e => e.LastUpdated).IsConcurrencyToken().ValueGeneratedOnAddOrUpdate();

// After: a plain concurrency token that the application sets on every update
modelBuilder.Entity<Order>().Property(e => e.LastUpdated).IsConcurrencyToken();

order.LastUpdated = DateTime.UtcNow;
await context.SaveChangesAsync();
```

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

One consequence is visible through a predicate if you select `MongoQueryProvider.Native`: the native query translator treats a null or missing string as not equal to `""` (as SQL does), so `Where(x => x.S.Substring(0, 0) == "")` no longer keeps rows whose `S` is null or missing, where `MongoQueryProvider.DriverLinq` still does.

#### Why

The old behavior silently turned null data into an empty string.

#### Mitigations

Code that relied on receiving `""` should handle `null`, for example `(x.S ?? "").ToUpper()` or `x.S == null ? "" : x.S.ToUpper()` in the projection, or `?? ""` / `string.IsNullOrEmpty` on the client. In particular, a further operator applied to the result of one of these calls can now receive `null`: for example `Select(x => x.S.ToUpper().Length)` previously returned `0` for a null `S` and now fails with a server error (`$strLenCP requires a string argument`) instead of returning a wrong value. Also check `Distinct`/`GroupBy` counts over these projections.

### A correlated subquery count that is not the navigation's foreign key is no longer answered with the foreign-key count

#### Old behavior

A subquery such as `db.Orders.Where(o => o.CustomerId == c.Code).Count()` (or the one EF Core makes of a `GroupJoin` with `g.Count()`) inside a `Select`, projected over a type that has a single collection navigation to the subquery's entity type, was bound to that navigation **whatever the subquery's predicate compared**. It returned the count of orders joined by the navigation's foreign key (`CustomerId == Id`) instead of the count the query asked for: wrong rows, with no error. A `GroupJoin` keyed on `Name == Tag`, a subquery with an unrelated filter, and a correlation on a non-key outer member were all affected.

#### New behavior

Only a subquery whose predicate is exactly the navigation's foreign-key correlation (either operand order, with EF's null guard on the key) binds to the navigation. Any other shape throws `InvalidOperationException` ("The LINQ expression 'DbSet<...>()' could not be translated") in every query provider.

#### Why

The previous result was wrong, not merely different. Refusing is the safe behavior until such correlations are supported (see `docs/superpowers/specs/2026-10-08-native-referenced-collection-aggregates-design.md`).

#### Mitigations

Query through the navigation (`c.Orders.Count`) when the correlation is the foreign key. For another correlation, use an explicit `Join` and count after it, or evaluate on the client.

### Querying a derived entity type now returns only that type

#### Old behavior

In a table-per-hierarchy mapping, `db.Set<Dog>()` (or a join onto it) did not filter by discriminator, so it read every document in the shared collection. Materialization then failed for documents of a sibling type (`Unable to materialize entity instance of type 'Dog'. No discriminators matched the discriminator value 'Cat'`), or, when the query projected only scalar values, returned the sibling's values as if they were the derived type's.

#### New behavior

`Set<Dog>()` is treated as `Set<Animal>().OfType<Dog>()`: only documents of `Dog` and its subtypes are returned, in every query provider, as a root, a join side or a subquery.

#### Why

Querying a derived type returning only that type is what EF Core means by it, and what `OfType<Dog>()` already did.

The same scoping applies to `ExecuteUpdate` and `ExecuteDelete` on a derived `DbSet` (see the bulk operations entry below). `VectorSearch` cannot be scoped this way, because `$vectorSearch` must be the first stage and cannot filter on the discriminator, so `Set<Dog>().VectorSearch(...)` now throws `InvalidOperationException`; use `Set<Animal>().VectorSearch(...).OfType<Dog>()`.

#### Mitigations

A query that relied on reading sibling documents through the derived set must query the base type (`Set<Animal>()`) instead.

### `EndsWith` with a constant no longer matches a value that ends in a newline

#### Old behavior

`Where(x => x.Text.EndsWith(".pdf"))` matched a document whose `Text` was `"a.pdf\n"`, a value that ends in a newline after the term, as well as `"a.pdf"`. The query was rendered by the driver's LINQ provider as an end-anchored regular expression whose anchor also matches before a final newline.

#### New behavior

The term is matched as an exact suffix, so only values that really end with it match: `"a.pdf\n"` no longer does. Overloads that threw before now work: `EndsWith(term, StringComparison.Ordinal)` and `EndsWith(term, StringComparison.OrdinalIgnoreCase)` previously threw `ExpressionNotSupportedException`, and a term containing a NUL character previously threw `ArgumentException`.

#### Why

A suffix test that also matches a value with extra trailing characters answered a different question from the one the query asked.

#### Mitigations

If stored values can carry a trailing newline and the old match was intended, normalize them, or match the newline explicitly: `x.Text.EndsWith(".pdf") || x.Text.EndsWith(".pdf\n")`.

### A join with a filtered inner side now throws instead of returning unfiltered rows

#### Old behavior

On EF Core 10, a `Join` (or `GroupJoin`/`LeftJoin`) whose inner source had its own `Where` **and** an `Include` silently ignored that `Where`:

```csharp
from c in db.Customers
join o in db.Orders.Where(o => o.OrderID < 10500).Include(o => o.Customer) on c.CustomerID equals o.CustomerID
select new { c, o }
```

returned every order of each matching customer, including those with `OrderID >= 10500`. The same join **without** the `Include` failed with `ExpressionNotSupportedException`.

#### New behavior

The default query provider, `MongoQueryProvider.DriverLinq`, cannot honor a filter on a join's inner source, so it now throws an exception whose message names the unsupported query shape instead of returning unfiltered rows. The same applies to a `Native`-mode query that falls back to driver-LINQ after the native translator declines for a different reason.

With the opt-in `Native` or `NativeOnly` query provider the filter is honored: it is applied inside the join's `$lookup`, so only the filtered rows are joined, with or without an `Include`. Left joins keep the outer row with a `null` inner when no inner row passes the filter, and a parameter in the filter is read on each execution.

The same applies when the filtered entity is reached by following two or more reference navigations (for example `r.Mid.Secret.Canary`, or `Include(r => r.Mid).ThenInclude(m => m.Secret)`) and the joined entity has a `HasQueryFilter` (such as a tenant or soft-delete filter). The default provider previously dropped those filters and returned the other tenants' or deleted rows; it now throws, and `Native`/`NativeOnly` apply the filters.

#### Why

The previous result was wrong: the query returned rows that its own `Where` excluded. Throwing is safer than returning them, and the native translator returns what the LINQ query means, which is also what EF Core's in-memory provider returns.

#### Mitigations

If your application depended on the unfiltered result, remove the `Where` from the join's inner source and filter after the join, or apply the filter you actually want explicitly. Queries that already filtered the inner source correctly (for example by filtering after the join) are unaffected. To have the filter honored, select `MongoQueryProvider.Native`.

### A `null` or missing value for a required property of a composite-key entity now throws

#### Old behavior

An entity with a composite primary key whose stored document held `null` (or no element) for a required (non-nullable) property was materialized with the property left at its default.

#### New behavior

Such an entity is read like any other entity, so the read throws `InvalidOperationException` ("Document element is null for required non-nullable property ..."), as it already did for entities with a single-property key.

#### Why

The data contradicts the model, and reading it silently hid that.

#### Mitigations

Make the property nullable, or fix the stored documents.

### A missing or `null` embedded array now materializes as an empty collection, not `null`

#### Old behavior

When a stored document had no field at all for an embedded (owned) collection, or had that field explicitly set to BSON `null`, the provider created no collection for the navigation. What you observed then depended on your own class: a navigation declared as a plain `public List<Post> Posts { get; set; }` read back as `null`, while one declared `public List<Post> Posts { get; set; } = []` read back as an empty collection, because the field initializer had already supplied one.

Projecting the collection directly made the `null` unambiguous and usable, since no field initializer was involved: `Select(b => b.Posts)` returned `null` for those documents, so `posts is null` was a reliable test for "the stored array was absent or `null`", as distinct from "the stored array was present but empty".

#### New behavior

A missing or explicitly-`null` embedded array now materializes as an **empty** collection on every read path — whole-entity queries, `Include`, and projections alike — regardless of how the navigation property is declared. The collection is created through the navigation's own collection accessor, so a `HashSet<T>` or custom collection navigation gets its declared type.

The distinction between "the stored array was absent or `null`" and "the stored array was present but empty" is therefore no longer observable through a materialized collection navigation.

Nullable primitive collection *properties* (for example `List<string>? Tags`) are unaffected and still read back as `null`, because they map through a property serializer with its own nullability semantics rather than as a collection navigation.

**This can change stored documents, through a read-modify-write cycle.** The write path itself is unchanged: assigning `null` to a collection navigation and saving still persists `null`. But if you load an entity, change anything about it, and call `SaveChanges`, what gets written back for the collection navigation is now the empty collection that materialization produced, where it used to be the `null` that materialization produced. Measured, for a tracked load of one document, an edit to an unrelated scalar property, and `SaveChanges` — identical in both query providers:

| Stored `Posts` before the cycle | Written back, previous versions | Written back, this version |
|---|---|---|
| field absent | `"Posts": null` | `"Posts": []` |
| `"Posts": null` | `"Posts": null` | `"Posts": []` |
| `"Posts": []` | `"Posts": []` | `"Posts": []` |

So loading, mutating and saving entities whose embedded arrays are ragged will normalize those arrays **in the database**. Note this is not new *document-rewriting* behavior — the previous versions already replaced an absent field with `"Posts": null` on the same cycle; what changed is the value written. It follows from the read change described above, and nothing about how a collection is serialized changed.

#### Why

Empty-not-null is Entity Framework Core's contract for a collection navigation, independent of the CLR type's nullability or its field initializer. The previous behavior made the materialized result depend on the application's field initializer, which meant two models over the same documents disagreed, and different read paths over the same document could disagree with each other. It also made a projected count of such a collection throw `ArgumentNullException` instead of returning `0`.

#### Mitigations

If you need to tell an absent or `null` stored array apart from a present-but-empty one, ask the database rather than the materialized collection. A LINQ predicate cannot express it (`!b.Posts.Any()` is true for all three states), so query the documents through the driver, where the stored shape is visible:

```c#
var collection = client.GetDatabase("mydb").GetCollection<BsonDocument>("Blogs");
var absentOrNull = collection.Find(
        Builders<BsonDocument>.Filter.Or(
            Builders<BsonDocument>.Filter.Exists("Posts", false),
            Builders<BsonDocument>.Filter.Eq("Posts", BsonNull.Value)))
    .ToList();
```

Use the same `IMongoClient` your `DbContext` is configured with, or a new `MongoClient` against the same connection string. If you were relying on `Select(b => b.Posts)` returning `null`, replace that test with the above.

Do that check **before** the documents pass through a read-modify-write cycle, because that cycle normalizes them (see *New behavior*). If you need the ragged stored shape preserved, avoid round-tripping those entities through the change tracker: update only the fields you actually want to change, either with `ExecuteUpdate` (whose setter API differs between EF Core versions — see the EF Core docs for the form your version takes) or with a driver update, which leaves the array field untouched:

```c#
collection.UpdateOne(
    Builders<BsonDocument>.Filter.Eq("_id", id),
    Builders<BsonDocument>.Update.Set("Title", "New title"));
```

Otherwise, treat the normalization as a one-time migration of the documents you save, and take whatever record of the distinction you need — a backup, or an audit query using the `Find` above — before saving.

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

`LogFragment` no longer includes the connection string at all; it now reports only `MongoClient`, `ClientSettings`, and `DatabaseName` (and `QueryProvider` when it is not the default).

#### Why

A password-only redaction still discloses the account and deployment topology, and can miss other secrets a connection string may carry — such as an AWS secret access key passed via `authMechanismProperties` for `MONGODB-AWS` auth. Logs are also routinely shipped to third parties.

#### Mitigations

Use `DatabaseName` to distinguish contexts, or log non-sensitive parts of the connection string yourself if you need it. `PopulateDebugInfo`'s connection-string hash (`Mongo:ConnectionString`) is unchanged.

### `ToUpper`/`ToLower` in a projection are applied client-side

#### Old behavior

`Select(x => x.Text.ToUpper())` / `ToLower()` (including over a `Trim`, `Substring` or `Replace` receiver) ran on the server as `$toUpper`/`$toLower`: a `null` value yielded `""`, and only ASCII characters were mapped.

#### New behavior

The raw string is projected and the case mapping is applied client-side, in **every** query provider, including `DriverLinq`: `null` yields `null`, and non-ASCII characters map as in .NET (`"é"` → `"É"`). A value-reading operator after such a projection (for example `.Distinct()`) routes through the driver's LINQ provider and keeps the old server-side mapping (`null` → `""`, ASCII-only).

#### Mitigations

`UseQueryProvider(MongoQueryProvider.DriverLinq)` does **not** restore the old behavior. To keep the old `null` → `""` result, coalesce explicitly: `x.Text == null ? "" : x.Text.ToUpper()`.

### Server-side date parts and calendar adds over a `HasDateTimeKind(DateTimeKind.Local)` property now throw

#### Old behavior

For a `DateTime` property configured with `HasDateTimeKind(DateTimeKind.Local)`, any `DateTime` member other than `Kind` (`Hour`, `Date`, `Year`, `Month`, `Day`, `DayOfWeek`, ...) and `AddYears`/`AddMonths`/`AddDays` were evaluated by the server on the stored UTC instant:

```c#
context.Orders.Select(o => o.LocalDate.Hour);
context.Orders.Where(o => o.LocalDate.AddDays(1) > cutoff);
```

The entity materializes as local time, so the server-computed value matched the C# value only on a UTC host, and for `AddDays`/`AddMonths`/`AddYears` only away from DST changes and month/day boundaries. Otherwise the query silently returned a wrong value or wrong rows.

#### New behavior

These queries throw `InvalidOperationException` (default and `DriverLinq` query providers; `NativeOnly` also throws, with a message naming the property) naming the property. `AddHours`/`AddMinutes`/`AddSeconds`/`AddMilliseconds`, comparisons, and all of the above on `Utc`-kind or unconfigured `DateTime` properties are unchanged.

#### Mitigations

Use a `Utc`-kind (or default) property for the date arithmetic, or bring the rows to the client first: `context.Orders.AsEnumerable().Select(o => o.LocalDate.Hour)`.

### Ordering, relational comparisons and aggregates over a value-converted or string-represented property now throw

#### Old behavior

A relational comparison (`<`, `<=`, `>`, `>=`, `string.Compare`/`CompareTo`), an `OrderBy`/`ThenBy` key, or `Sum`/`Min`/`Max`/`Average`/`MinBy`/`MaxBy` over a property configured with a value converter or a non-default `BsonRepresentation` was evaluated by the server on the **stored** value:

```c#
modelBuilder.Entity<Order>().Property(o => o.Status).HasConversion<string>(); // an enum stored by name

context.Orders.OrderBy(o => o.Status);                    // sorted by name: Cancelled < Pending < Shipped
context.Orders.Where(o => o.Status > OrderStatus.Pending); // compared names, not values
context.Orders.Max(o => o.Status);                        // the greatest name
```

The same applied wherever such a comparison, key or aggregate appeared: inside an element predicate (`o.Lines.Any(l => l.Price > 50)`, a filtered `Count`), in a projection, in an `ExecuteUpdate`/`ExecuteDelete` filter, and when the property is reached through a computed expression (`p.Price ?? 0`, `cond ? p.Price : 0`, `-p.Price`, a projected member, `g.Key` of a `GroupBy` on the property, an element of a `Concat`/`Union`). The result silently differed from the .NET answer whenever the stored form does not order like the .NET value. Some such queries happened to return the right answer: an enum stored as its name sorted alphabetically (right only if the names are in value order), an order-preserving custom converter such as `v => v * 2` compared correctly (but `Sum` did not), and single-digit numbers stored as strings sorted correctly.

#### New behavior

These queries throw `NotSupportedException` naming the property (default and `DriverLinq` query providers; `NativeOnly` also throws, with a message naming the property). This includes computed shapes over the property (a member or method computed from its stored value, such as `p.Name.Length`, `p.When.Year` or `p.Price.ToString()`; a converted `bool` used for its truth in a key, such as `OrderBy(p => !p.Flag)`), and a key or operand the provider cannot trace back to its properties when such a property flows into it. Filters, equality comparisons and projections elsewhere in the query don't count, and a default-stored primitive collection (`p.Scores.Any(s => s > 5)`) is unaffected. It applies to **every custom value converter** not declared order-preserving (see Mitigations), whether or not it happens to preserve order, so the following now throw for comparisons, sorting and aggregates:

* strongly-typed ID value objects stored through a converter (`OrderBy(x => x.Id)` over `HasConversion(id => id.Value, v => new OrderId(v))`);
* enums stored as their names (`HasConversion<string>()` or `HasBsonRepresentation(BsonType.String)`);
* `DateTime` with `HasConversion<long>()` (EF's `DateTimeToBinaryConverter`, which is not order-exact);
* `Guid`, `DateTime` or `decimal` stored as strings, and any other `BsonRepresentation` not listed below;
* a fractional property stored as an integral type (`decimal`/`double` with `HasConversion<int>()`), which truncates;
* a relational comparison against a value on an integral **narrowing** converter (`HasConversion<int>()` on a `long`): `x.Big > 3_000_000_000L` would wrap the constant. Sorting and aggregates over such a property keep working.

Unchanged:

* An `int`, `long`, `double` or `decimal` property stored as a string (`HasBsonRepresentation(BsonType.String)`, `HasConversion<string>()`, or a numeric cast with a string representation). The server converts the stored string to the number, so comparisons, sorting and aggregates return numerically correct results (see the entry on numeric properties stored as strings). `MongoQueryProvider.NativeOnly` still refuses these shapes, because the native translator does not convert.
* Equality (`==`, `!=`, `Contains`) over any such property.
* A property the model declares order-preserving (see Mitigations), and EF Core's stateless `DateTimeToTicksConverter`, `TimeSpanToTicksConverter` and `BoolToZeroOneConverter`, whose stored order is the .NET order.
* Properties whose stored value is exactly the .NET value in a BSON type the server orders the same way:
    * a `BsonRepresentation` equal to the type's default (for example `[BsonRepresentation(BsonType.String)]` on a `string`);
    * a numeric (or enum) property stored as a numeric `BsonRepresentation` that holds every value exactly (for example `int` as `Int64`, `Double` or `Decimal128`; `decimal` as `Decimal128`);
    * a `string` stored as `ObjectId`, and an `ObjectId` stored as `String`;
    * EF Core's built-in numeric casting converter and enum-to-number converter to a type that holds every value exactly (for example `HasConversion<long>()` or `HasConversion<double>()` on an `int`, `HasConversion<long>()` on an enum), for comparisons, sorting and aggregates;
    * the integral narrowing converters above (`HasConversion<int>()` on a `long`), for sorting and aggregates only.

#### Mitigations

If the stored form does order like the .NET value (a strongly-typed id over a number, a scaling converter), declare it and the comparison, sort and `Min`/`Max` run on the server again:

```c#
modelBuilder.Entity<Order>().Property(o => o.Id).HasOrderPreservingStorage();

// or for every property of a type:
configurationBuilder.Properties<OrderId>().HaveConversion<OrderIdConverter>().HaveOrderPreservingStorage();
```

The declaration is a promise the provider cannot check: `a < b` must imply `Convert(a) < Convert(b)` in BSON order, or the results are wrong. It covers the bare property compared with a value, used as an `OrderBy`/`ThenBy` key, or passed to `Min`/`Max`. It does not cover `Sum`/`Average`, a function of the property, or a key that mixes the property with another value (`p.Id > p.Other`, `cond ? p.Id : 0`, `(long)p.Id`); those still throw.

Otherwise store the property in a form that orders like the .NET value (for example remove `HasConversion<string>()` from an enum or number, or use a numeric `BsonRepresentation`), or sort, compare or aggregate on the client: `context.Products.AsEnumerable().OrderBy(p => p.Price)`.

### String, member and arithmetic functions over a value-converted or represented property now throw

#### Old behavior

A server-side function computed from a property configured with a value converter or a non-default `BsonRepresentation` ran on the **stored** value, not the .NET value, in a filter, a projection or a group key:

```c#
// Name has HasConversion(v => "pfx-" + v, v => v.Substring(4)): "abcdef", "ab", "abc" are stored as "pfx-abcdef", "pfx-ab", "pfx-abc"
// Num has HasConversion(v => v * 2, v => v / 2)
context.Items.Where(x => x.Name.Contains("x"));       // matched every row ("pfx-" contains an x)
context.Items.Where(x => x.Name.StartsWith("ab"));    // matched no row
context.Items.Where(x => x.Name.Length == 2);         // matched no row
context.Items.Select(x => x.Name.Length);             // 10, 6, 7 instead of 6, 2, 3
context.Items.GroupBy(x => x.Name.Length);            // keys 6, 7, 10 instead of 2, 3, 6
context.Items.Where(x => x.Num % 2 == 1);             // matched no row
```

#### New behavior

These queries throw `NotSupportedException` naming the property (default and `DriverLinq` query providers; `NativeOnly` also throws, with a message naming the property). It covers a string method (`Contains`, `StartsWith`, `EndsWith`, `ToUpper`, `Substring`, `IndexOf`, ...), a member of a value (`Length`, a date part, `TotalMinutes`), arithmetic (`+`, `%`, unary `-`, ...) and `Math` functions computed from the property, including through a projected member or `g.Key`.

Unchanged:

* Reading the property (`Select(x => x.Name)`, an anonymous projection of it), equality (`==`, `!=`, `Contains` on a list of values) and `??`/`?:` over it.
* Properties stored as themselves, including a `BsonRepresentation` equal to the type's default, and numbers the server holds exactly: EF Core's numeric casting and enum-to-number converters, and a numeric `BsonRepresentation` that represents every value (for example `int` as `Int64`, `Double` or `Decimal128`).
* A string stored as `ObjectId` and an `ObjectId` stored as `String` still compare, sort and test for equality, but a string function over them now throws.
* `ToString()` of a property stored as that very string (EF Core's built-in enum, Guid or number to-string converters on a non-nullable property), and string functions of it (`x.Color.ToString().StartsWith("R")`). A nullable such property, or an enum with `BsonRepresentation(String)`, is not exempt and now throws.
* An `int`, `long`, `double` or `decimal` property stored as a string: the server converts the stored string to the number, so arithmetic and member access over it return numerically correct results (see the entry on numeric properties stored as strings).
* Arithmetic over EF Core's numeric casting converters, including integral narrowing (`long` stored as `int`).
* A string function applied to a top-level projected value (`Select(x => x.Name.ToUpper())`), which is evaluated on the client after the value is read.

#### Mitigations

Store the property in a form the function can run over, or bring the rows to the client first: `context.Items.AsEnumerable().Where(x => x.Name.Contains("x"))`. `HasOrderPreservingStorage()` does not apply to these functions: a converter that preserves order still changes the value the function would compute from.

### A value-converted `bool` tested by truthiness in a conditional now throws

#### Old behavior

A `bool` property with a value converter (for example `HasConversion<string>()`, which stores `"1"` and `"0"`) used as the test of a conditional inside a filter or a count predicate was evaluated by the server against the stored value. A stored string such as `"1"` or `"0"` is always truthy, so the first branch was always taken:

```c#
context.Items.Where(x => x.Flag ? x.Seq > 1 : x.Seq > 2);   // behaved as x.Seq > 1
context.Items.Where(x => (x.Flag ? 1 : 0) == 0);            // matched no row
context.Items.Count(x => (x.Flag ? 1 : 0) == 1);            // counted every row
```

#### New behavior

These queries throw `NotSupportedException` naming the property (default and `DriverLinq` query providers; `NativeOnly` also throws, with a message naming the property). Unchanged: `Where(x => x.Flag)`, `Where(x => !x.Flag)`, `Where(x => x.Flag == false)`, and conditionals over a default-stored `bool`.

#### Mitigations

Evaluate the conditional on the client after `AsEnumerable()`, or keep the `bool` default-stored. Any converted `bool` is refused, including one whose stored values would happen to test correctly (for example a `0`/`1` converter), as for `!x.Flag` operands elsewhere.

### Equality and `Contains` between two operands stored differently now throw

#### Old behavior

When both sides of an equality, or the list and the item of a `Contains`, were stored properties (not a constant or a parameter) whose converter or `BsonRepresentation` differed, the server compared the stored forms. The answer was wrong unless the two encodings happened to coincide:

```c#
// Scores is a default-stored List<int>; Num has HasConversion(v => v * 2, v => v / 2)
context.Items.Where(x => x.Scores.Contains(x.Num));          // matched where Scores held the doubled value
context.Items.Where(x => x.Scores.Any(s => s == x.Num));     // the same
```

#### New behavior

These throw `NotSupportedException` naming both properties. Operands stored alike (same converter and representation), and operands that both store the .NET value itself (for example `int` and a `long`-casting converter), are unchanged, as are comparisons against a constant, a parameter or a captured list, which go through the property's own serializer.

#### Mitigations

Store both operands the same way (sharing one converter instance), or compare on the client after `AsEnumerable()`. Operands that happened to encode alike but are configured differently, such as an enum stored as its name against a plain string property, are refused too.

### A case mapping under a retained projection now throws; owned references and scalars beside it read correctly

#### Old behavior

When `Distinct` or a set operation composes over a `Select` that mixes an owned reference with other leaves, the server returns the projected documents and the reader mis-read them:

```c#
context.Rows.Select(x => new { R = x.O }).Distinct();                      // R.W read null for every row
context.Rows.Select(x => new { R = x.O, V = x.S }).Distinct();             // V read null for every row
context.Rows.Select(x => new { R = x.O, V = x.S.ToUpper() }).Distinct();   // V read "" for a null S
```

#### New behavior

The owned reference and the plain scalar are read from the projected document under their member names and return the right values. The case mapping (`ToUpper`, `ToLower`) in the last query now throws `InvalidOperationException` for every row, including when no `S` is null (non-null values read correctly before): the server's `$toUpper` answers an empty string for a null source where .NET answers null, and the projected document no longer holds the raw value to apply it to. The guard matches a projected member that is directly a `ToUpper/ToLower` call, by member name in the query's `Select`s; `ToUpper().Length` and similar are not detected. It applies only when an entity reference (such as an owned reference) is in the projection, so the projection takes the mixed reader.

#### Mitigations

Apply the case mapping after `AsEnumerable()`, and deduplicate again if rows that differ only by case should merge: `context.Rows.Select(x => new { R = x.O, x.S }).Distinct().AsEnumerable().Select(a => new { a.R, V = a.S?.ToUpper() }).Distinct()`.

### `Random` and `Guid.NewGuid`/`Guid.CreateVersion7` calls inside a query now throw

#### Old behavior

A call to `Random.Next(...)`, `NextDouble()`, `NextSingle()` or `NextInt64(...)` (on any `Random` instance, including `Random.Shared` and a seeded `new Random(seed)`) or to `Guid.NewGuid()` or `Guid.CreateVersion7()` inside a predicate, ordering or projection was evaluated **once**, while the query was translated, and the single value was used for every row:

```c#
context.Orders.Where(o => o.Priority > Random.Shared.Next(0, 10));   // one random threshold for all rows
context.Orders.OrderBy(o => Random.Shared.Next());                   // not shuffled: every row got the same key
context.Orders.Select(o => new { o.Id, R = Random.Shared.Next() });  // the same number on every row
```

Some such queries happened to return the right answer because a per-row evaluation would have produced the same value anyway, for example a seeded `new Random(15).Next(...)` compared against a column, or `Guid.NewGuid() != Guid.Empty`, which is always true.

#### New behavior

These queries throw `InvalidOperationException` in the default and `DriverLinq` query providers (`NativeOnly` may instead throw a different exception type) with the message:

> The LINQ expression contains a call to 'Random.Next', which cannot be evaluated once per row on the server. Evaluate it before the query and pass the result in as a variable, or apply it client-side after AsEnumerable().

Unchanged:

* `DateTime.Now` and `DateTime.UtcNow`: they are evaluated afresh on every execution of the query.

#### Mitigations

Evaluate the value before the query and use the variable, which the query receives as a parameter:

```c#
var threshold = Random.Shared.Next(0, 10);
context.Orders.Where(o => o.Priority > threshold);
```

For a genuinely per-row value, bring the rows to the client first: `context.Orders.AsEnumerable().Select(o => new { o.Id, R = Random.Shared.Next() })`.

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
- No event was raised for the read that collects the target ids of a two-phase operation, none when an operation failed (only the `Executing`
  event was raised), and none when a two-phase operation found no targets.

#### New behavior

- `Where` with `OrderBy`/`ThenBy`/`Distinct` runs as a single `deleteMany`/`updateMany`. It no longer needs a transaction and is atomic per
  document only. `Skip`/`Take` and `OfType<TDerived>()` use the two-phase operation, which writes in batches of up to 50,000 ids inside
  one transaction.
- A setter on the primary key or the discriminator is rejected before anything is written (`InvalidOperationException`).
- `OfType<TDerived>()` is supported and scoped by the discriminator. A bulk operation on a derived-type `DbSet` is treated as the same
  operation on the root type narrowed with `OfType<TDerived>()`, so it affects only documents of the derived type and its subtypes (it uses
  the two-phase operation, like `OfType<TDerived>()`). A setter on a property declared only on the derived type is valid.
- The event data types gained `Strategy`, `Phase`, `Command` (redacted to `?` unless sensitive-data logging is on), `LogSensitiveData` and, for
  updates, `MatchedCount`. The `Executing` log message now reads `Strategy=..., Phase=..., Targets=..., Command=...` and the `Executed` message
  `Phase=..., Targets=..., Deleted=...` (`Matched=..., Modified=...` for an update). The old event data constructors are kept.
- Every database round trip now raises its own `Executing` event followed by exactly one `Executed` event, or a failure event if it throws
  (`MongoEventId.BulkDeleteFailed` / `BulkUpdateFailed`, payload `MongoBulkOperationErrorEventData` with the exception, strategy, phase,
  collection, elapsed time and, for a batch, its id count). `Phase` says which round trip an event describes: `Command` for a
  single-command operation; for a two-phase operation `ReadTargets` (the read that collects the `_id` of every target; its `Executed` event
  reports the ids found in `TargetCount`) and then `WriteTargets` once per batch of up to 50,000 ids. A two-phase operation that finds no
  targets raises only the `ReadTargets` pair. `Elapsed`, `DeleteCount`, `MatchedCount`, `ModifyCount` and `TargetCount` describe that one
  round trip, not the whole operation: sum the `WriteTargets` `Executed` events for the totals. Previously a two-phase operation raised a
  single `Executing`/`Executed` pair for the whole operation, with `Elapsed` measured from the start of phase 2. A failure to commit the transaction of a two-phase operation is not a bulk round trip; it is reported
  by `MongoEventId.TransactionError`.
- Each round trip is reported as it completes, so the `Executed` events of batches that succeeded before a later round trip failed have
  already been raised when the failure event arrives, and their writes are rolled back with the transaction: do not total the counts of an
  operation that ended in a failure event. A query shape the driver only rejects when the `ReadTargets` read is first enumerated is reported
  as a `ReadTargets` failure whose exception is EF's "could not be translated" error. The failure log message carries the exception's
  message only with sensitive-data logging; the exception itself is always on the event payload (the log record has no exception object
  attached).

The `MongoQueryContext` and `MongoQueryContextFactory` constructors gained an overload that takes the `Update`-category logger; the old
constructors remain and resolve the logger themselves.

#### Why

A transaction for an ordering or `Distinct` that does not change which documents match was unnecessary cost and made those operations fail on
standalone deployments. Writing the primary key or discriminator corrupted documents, and a derived-type `DbSet` deleted or updated documents of
other types. The diagnostics changes make the operation observable.

#### Mitigations

If you depended on ordering or `Distinct` running in a transaction, open an explicit transaction around the call. A bulk operation on a
derived-type `DbSet` now affects only that type; to affect the whole hierarchy, run it on the root type. If you subscribe to the events, expect more than one
`Executing`/`Executed` pair for a two-phase operation (one for `ReadTargets`, one per `WriteTargets` batch), filter on `Phase`, and sum the
counts of the `WriteTargets` `Executed` events for the totals. Subscribe to `BulkDeleteFailed`/`BulkUpdateFailed` to see an operation that
throws.

## Opting in to the native query provider

`MongoQueryProvider.Native` and `NativeOnly` use the provider's own query translator. They are opt-in, so the following are not breaking changes. They describe where the native translator answers a query differently from the driver's LINQ provider (the default).

### Query results can differ for a numeric cast in a `Where` clause

#### With the driver's LINQ provider (the default)

A numeric cast applied to a mapped property inside a `Where` clause — `(int)x.D`, `(double)x.Weight` — was translated by the MongoDB C# driver's LINQ provider, which for many shapes **silently dropped the cast** and filtered on the raw stored value instead:

```c#
context.Blogs.Where(x => (int)x.Score > 0);   // ran as though it were: x.Score > 0
```

#### With the `Native` query provider

The provider's own MQL translator now renders the cast explicitly, as `$toInt` / `$toLong` / `$toDouble` / `$toDecimal`, instead of handing the query to the driver's LINQ provider. Two observable consequences, compared with the driver's LINQ provider, for a query that ran successfully in the latest released `10.0.x` / `9.1.x` / `8.4.x`:

* **A narrowing cast compared against a constant now returns the C#-correct rows.** `Where(x => (int)x.D > 0)` over a document with `D = 0.5` previously matched (the cast was dropped, so `0.5 > 0` was evaluated); it no longer does, because `(int)0.5` is `0`. This is a deliberate correctness fix — the new result is the one C# itself produces for the same expression.

* **A value outside the target type's range now raises a server error** where rows were previously returned. `Where(x => (int)x.D > 0)` over a document storing `D = 1e30` fails with `MongoDB.Driver.MongoCommandException: … Conversion would overflow target type in $convert with no onError value: 1e+30`. **The failure aborts the whole query, not just the offending document** — the conversion is evaluated for every document the query scans, including documents that would never have matched the predicate — so no rows are returned at all. Unchecked C# would instead have produced an unspecified truncated value for that document.

#### Why

Dropping a cast answers a different question from the one the query asked, and does so silently. Rendering it explicitly makes a filtered query agree with what the same expression means in C#.

The overflow case is a deliberate choice between three answers that all differ: the previous behavior (rows, from a comparison the query did not ask for), unchecked C# (an unspecified value), and suppressing the error (a converted-to-`null` operand, which then participates in a BSON-ordering comparison and quietly moves the document into or out of the result depending on the operator). A loud failure is the only one of the three that cannot be mistaken for an answer, and a value that does not fit the cast's target type indicates a defect in the query or in the stored data.

#### Choosing

In preference order:

1. **Fix the expression or the data.** If the cast was incidental, remove it (`Where(x => x.D > 0)`) — that is the query the old behavior actually ran. If a stored value genuinely cannot fit the cast's target type, either widen the target (`(long)`, `(double)`) or correct the document.

2. **Use the driver's LINQ provider for the whole context**, which is the default and gives the previous behavior:

    ```c#
    optionsBuilder.UseMongoDB(connectionString, databaseName)
        .UseQueryProvider(MongoQueryProvider.DriverLinq);
    ```

    This routes every query through the driver's LINQ provider, as in earlier versions, and gives the old result for both consequences above.

Queries with no numeric cast in their filter are unaffected, as are casts whose stored values all fit the target type and whose truncation does not change the comparison's outcome. A relational comparison (`<`, `<=`, `>`, `>=`) whose cast is applied to a **nullable** property is also unaffected: that shape still routes through the driver's LINQ provider, so it keeps the old behavior described above rather than either new consequence.

### A document missing a field now compares equal to `null` in a projection or ordering

#### With the driver's LINQ provider (the default)

A null comparison used as a projected value or an ordering key — `Select(x => x.Text == null)`, `Select(x => x.NullableInt == null)`, `Select(x => string.IsNullOrEmpty(x.Text))`, `OrderBy(x => x.Text == null)` — answered `false` (and sorted as non-null) for a document with no element for that property at all, because the driver's aggregation `$eq` distinguishes a missing element from `null`.

#### With the `Native` query provider

A missing element is treated as `null`: those expressions answer `true` and sort as null for such documents. This matches LINQ-to-objects over the materialized entities, and the same comparison in a `Where`, which already matched missing elements.

#### Choosing

The default, `UseQueryProvider(MongoQueryProvider.DriverLinq)`, keeps the driver's behavior.

### `Equals(…, StringComparison.OrdinalIgnoreCase)` in a `Where` is Unicode-aware

#### With the driver's LINQ provider (the default)

`Where(x => x.Text.Equals("seattle", StringComparison.OrdinalIgnoreCase))` (and the static `string.Equals` form) ran as `$strcasecmp`, which folds ASCII characters only, so `"ÉCOLE"` did not match `"école"`.

`Where(x => x.Text.ToLower() == "seattle")` / `ToUpper() == "SEATTLE"` already ran as an anchored case-insensitive regex (`/^seattle$/is`), which also matched a value with a trailing newline (`"seattle\n"`).

#### With the `Native` query provider

A case-insensitive comparison against a constant is an anchored case-insensitive regex that folds non-ASCII characters too, so `"ÉCOLE"` now matches `"école"`. The regex is anchored with `\z`, so neither form matches a trailing newline any more: `"seattle\n"` no longer matches `ToLower() == "seattle"`.

#### Choosing

The default, `UseQueryProvider(MongoQueryProvider.DriverLinq)`, keeps the driver's behavior.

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


