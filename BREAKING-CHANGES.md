# MongoDB EF Core Provider Breaking Changes

Please note that this provider **does not follow traditional semantic versioning** of limiting breaking changes to major version numbers. This is because the major version number is used to align with releases of Entity Framework Core.

In order to evolve the provider as we introduce new features, we will be using the minor version number for breaking and significant changes to our EF Core provider. Please bear this in mind when upgrading to newer versions of the MongoDB EF Core Provider and ensure you read the release notes and this document for the latest in breaking change information.

### `DateTime` values must have `Kind=Utc`; `Unspecified` and `Local` throw unless `AllowNonUtcDateTimes()` is set

#### Old behavior

A `DateTime` with `Kind=Unspecified` or `Kind=Local` was converted to UTC with `DateTime.ToUniversalTime()` when stored, and when used as a query constant or parameter. `Unspecified` was treated as the host machine's local time zone, so the stored instant depended on the time zone of the machine running the application. Values were read back with `Kind=Utc`, so on a non-UTC host an `Unspecified` value did not round-trip: with a host in `Europe/London` on 24 Oct 2008 (BST, UTC+1), `new DateTime(2008, 10, 24)` was stored as `2008-10-23T23:00:00Z` and read back as `2008-10-23 23:00:00`.

#### New behavior

The provider throws `InvalidOperationException` ("Cannot write DateTime ...") when it would convert a `DateTime` with `Kind=Unspecified` or `Kind=Local` to BSON, or hand one to the driver to convert. The message names the property (where there is one) and the kind, and points at the opt-out. Reading is unchanged.

**Rejected**

- Writes: inserts, updates, replaces and deletes, including owned entities, `DateTime?`, and collections or arrays of `DateTime` (the message names the property holding the elements). Every `DateTime` value written is checked, changed or not, except for the gaps below:
  - An added entity writes all its properties. A modified entity writes its key and the properties marked as modified; only an unchanged property of the modified entity itself is not written, and so not checked.
  - Whenever a document is written (its root entity is added or modified, or an owned entity in it changed), every property of every owned entity in it is written, so an `Unspecified` value on an owned entity throws even if it was not changed.
  - The filter that finds the document to update, replace or delete holds the key and the original values of the concurrency tokens, and they are checked too. So a disconnected `Remove`, `Attach` or `Update` of an entity whose `DateTime` key or concurrency token is `Unspecified` throws, even when the new value is `Utc`. The message still says "Cannot write DateTime", although the rejected value is the filter's.
  - A tracked `DateTime` whose only change is its `Kind` (same ticks) is not detected as a change by EF Core, because `DateTime` equality ignores `Kind`. A property of the modified entity itself is then not written, and not checked; a property of an owned entity is written, and checked, whenever its document is written.
- `HasData` seed data, which `EnsureCreated` writes through the same path. An `Unspecified` seed value throws on the first `EnsureCreated`, after the collections have been created and before the indexes. The database then exists, so a later `EnsureCreated` does not seed it: drop the database, and use `Utc` seed values (or `AllowNonUtcDateTimes()`), before calling `EnsureCreated` again.
- Query constants and parameters wherever they appear in a query: compared with a property, next to a computed value such as `e.Date.AddDays(1)`, as the receiver of a method such as `start.AddDays(e.Count)`, compared with `DateTimeOffset.UtcDateTime`, in a projection, a conditional or a `??`, and each element of a list of `DateTime` or `DateTime?` values used with `Contains`. In a list of objects (`object[]`, `IEnumerable<object>`) used with `Contains`, each element that is a `DateTime` is checked too, but must be `Utc` (the `Local` exemption below does not apply, and the message names no property). A list that is not a collection, such as an iterator, an `IOrderedEnumerable<T>` or a sequence class of the application's own, is enumerated once, into a list that is checked and sent in its place, so code in it runs once and a sequence that can be enumerated only once still works. A collection (anything implementing `ICollection<T>` or `IReadOnlyCollection<T>`, such as an array, a `List<T>` or a `HashSet<T>`) is checked and sent as it is. (A sequence of a type of its own is sent as the list only where it is passed directly to a LINQ method such as `Contains` or `Any`. Where it is the receiver of a `Contains` method of its own class, it is sent as it is and enumerated again by the driver after the check: code in it runs twice, and a sequence that can be enumerated only once reaches the driver empty, so the query matches nothing, with no error. Materialize such a sequence first, with `ToList()`.)
- `DateTime` values that the query computes without reading the documents, which the driver evaluates (see below).
- `ExecuteUpdate` and `ExecuteDelete` filters, and `ExecuteUpdate` setter values, including values inside a setter that reads the document such as `s.SetProperty(o => o.Due, o => start.AddDays(o.Days))` (EF Core 9 and later).
- So `DateTime.Now`, `DateTime.Today` and `DateTime.Parse("2008-10-24T12:00:00Z")`, which returns `Kind=Local`, are rejected anywhere a `DateTime` is sent, including in a projection, except where compared directly with a `Local`-kind property (below).
- A property configured with `HasDateTimeKind(DateTimeKind.Utc)` or `HasDateTimeKind(DateTimeKind.Unspecified)` still rejects `Unspecified` and `Local` values; only `HasDateTimeKind(DateTimeKind.Local)` is exempt (below).
- The rejection can be reported before an unrelated translation error in the same query; once the value is `Utc`, the other error is reported.

Queries that compare two `DateTime` values from the documents (for example `e.Date > e.Other`, `e.Date.AddDays(1) > e.Other`, `e.Optional ?? e.Date`) are unaffected.

**Accepted (exemptions)**

- A scalar `DateTime` property configured with `HasDateTimeKind(DateTimeKind.Local)` (or `[BsonDateTimeOptions(Kind = DateTimeKind.Local)]`) keeps accepting `Local` values. `Unspecified` is still rejected for it. This applies to the property's own value only: it does not apply to the elements of a collection or array property, or to a `DateTime` produced by a value converter, neither of which ever honored those settings. In a query, a `Local` value is accepted where it is compared directly with such a property (`==`, `!=`, `<`, `<=`, `>`, `>=`, `Equals`, or as an element of a list used with `Contains`), as in `o.LocalCreated < DateTime.Now`; anywhere else (for example next to `o.LocalCreated.AddDays(1)`, or in a projection, a conditional or a `??`) it must be `Utc`. When one owned type is owned in several places, the configuration of the ownership the query goes through applies (`o.Billing.When` or `o.Visits.Any(v => v.When > x)`); if the provider cannot tell which one it is, as for an element taken out of a collection (`o.Visits[0].When`, `o.Visits.First().When`, `ElementAt`) or a sequence built from two ownerships configured differently (`o.Visits.Concat(o.Calls)`, `Union`), the value gets that treatment only if every ownership of the type configures the property the same way (otherwise it must be `Utc`), and the message then names no property.
- For a `DateTime` property with a value converter, a query value compared with it is checked after conversion, as for a write: only when the provider type is `DateTime`. Writes check the converted value of a property of any type whose provider type is `DateTime`.
- A value compared with `DateTimeOffset.DateTime` or `DateTimeOffset.Date` may also be `Unspecified`, whether it is a constant, a parameter or a value the driver evaluates (such as `new DateTime(2020, 1, 2)` or `DateTimeOffset.UtcNow.DateTime` written in the query): it is compared as the same wall-clock value, with no time zone conversion. `Local` is rejected there. With `AllowNonUtcDateTimes()` a value the driver evaluates there is still converted through the host's time zone, as before, which was wrong because the other side is a wall-clock value; so for such a value the default options now send a different, correct, instant.
- `DateTime.MinValue` and `DateTime.MaxValue` (and so `default(DateTime)`) are accepted whatever their kind.

**Not checked (gaps)**

- Writes of `DateTime` values inside a `Dictionary<string, DateTime>`, and of `DateTime` members of a struct, whether the struct is the property's type or the element type of a collection or array property (`List<Period>`, `Period[]`). The provider creates the dictionary serializer without a value serializer, and serializes a struct with the driver's class map serializer, so the driver uses the `DateTime` serializer from its own registry: an `Unspecified` or `Local` value is not rejected and is converted through the host's time zone, as before. Tests pin this behavior for a dictionary and a struct property. In a query, a value compared with a member of such a value (`o.Span.Start == x`, `o.Map["k"] == x`) is checked, and must be `Utc`; only a whole struct value (`o.Span == new Period { ... }`, `o.Span.Equals(...)`) is not.
- A query constant or captured variable of any other type that holds a `DateTime`, such as a tuple, an anonymous type, a struct or a class instance, is not looked inside (an owned entity compared with `==` or `Equals` is compared property by property, so its values are checked).
- Query values compared with a property whose type is not `DateTime` but whose value converter produces a `DateTime`, such as a `DateTimeOffset` or `string` property converted to `DateTime`. Writes of such a property are checked, but a query value compared with it is converted and sent through the host's time zone without a check. Use a converter that produces `Utc` values.
- The `min` and `max` bounds given to `IsEncryptedForRange` for a `DateTime` property. They are written into the generated Queryable Encryption schema, not into documents, and are still converted through the host's time zone; the provider's own test uses an `Unspecified` bound (`new DateTime(1900, 01, 01)`). Use `Utc` bounds.

**Evaluated by the driver**

`DateTime` values that a query computes without reading the documents, which the driver evaluates on the client, such as `new DateTime(2008, 10, 24)` or `DateTime.Now` written in the query, are checked too. The evaluated value is what counts: `DateTime.Now.ToUniversalTime()` and `DateTime.UtcNow` are accepted, `DateTime.Now.AddDays(-1)` is not. Such a value is evaluated once per execution, by the provider, and sent as a constant (if the expression throws, it may have been evaluated twice, once for the check and once by the driver, before the same exception surfaces); a sequence of them, such as `new[] { DateTime.Now }`, is checked and then evaluated again by the driver, so code in it runs twice per execution. A sequence that can be enumerated only once, used inside such an expression (as in `oneShot.Concat(more).Contains(e.Date)` or `oneShot.Select(...)`), is therefore enumerated twice: the driver sees it empty, so the query matches nothing, with no error, where it matched rows before. Materialize such a sequence first, with `ToList()`, or use `AllowNonUtcDateTimes()`. An expression that the driver evaluates whole (one with no lambda and no reference to the documents) and whose value is a number, `bool`, `char`, `string`, enum, `decimal`, `Guid`, `TimeSpan`, `DateOnly`, `TimeOnly` or `DateTimeOffset` (or a nullable one), such as `DateTime.Now.Year` or `DateTime.Now - start`, is not checked, because no `DateTime` is sent. An expression with a lambda in it, such as `dates.Any(d => d > DateTime.Now)`, is still checked inside, and so is an expression of any other type, such as a tuple, an anonymous type, an `object` or an array, that may hold a `DateTime`: the `DateTime` values written in it, such as `DateTime.Now` in `new object[] { DateTime.Now }`, are checked (a captured variable of such a type is not looked inside; see above).

#### Why

A BSON date is an absolute UTC instant. A value whose kind is not `Utc` is ambiguous, and converting it with the host's time zone made stored data and query results depend on where the application ran. Npgsql takes the same position for `timestamp with time zone`.

#### Mitigations

Use `DateTime.UtcNow`, `DateTime.SpecifyKind(value, DateTimeKind.Utc)` or `value.ToUniversalTime()`. For elements of a collection or array, use `Utc` values. To keep the old behavior exactly, including conversion through the host's local time zone and `Unspecified` treated as local, set `AllowNonUtcDateTimes()` for the context:

```csharp
// Before: depended on the host time zone
order.OrderDate = new DateTime(2008, 10, 24);

// After: explicit
order.OrderDate = new DateTime(2008, 10, 24, 0, 0, 0, DateTimeKind.Utc);

// Or restore the previous conversion for a context
optionsBuilder.UseMongoDB(connectionString, databaseName, o => o.AllowNonUtcDateTimes());
```

The option is held by the internal service provider. With `UseInternalServiceProvider`, set `AllowNonUtcDateTimes` the same way for every context that shares the service provider: using a context configured differently from the first one throws `InvalidOperationException`. An application that registers its own `BsonSerializerFactory` instance in that service provider does not get the opt-out: the public parameterless constructor now creates a factory that rejects non-`Utc` values, and the provider keeps an instance that is already registered, so writes and queries keep rejecting them whatever `AllowNonUtcDateTimes()` says.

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
- No event was raised for the read that collects the target ids of a two-phase operation, none when an operation failed (only the `Executing`
  event was raised), and none when a two-phase operation found no targets.

#### New behavior

- `Where` with `OrderBy`/`ThenBy`/`Distinct` runs as a single `deleteMany`/`updateMany`. It no longer needs a transaction and is atomic per
  document only. `Skip`/`Take` and `OfType<TDerived>()` use the two-phase operation, which writes in batches of up to 50,000 ids inside
  one transaction.
- A setter on the primary key or the discriminator is rejected before anything is written (`InvalidOperationException`).
- `OfType<TDerived>()` is supported and scoped by the discriminator. A bulk operation on a derived-type `DbSet` is rejected
  (`InvalidOperationException`); query the root type and narrow it with `OfType<TDerived>()` instead.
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

If you depended on ordering or `Distinct` running in a transaction, open an explicit transaction around the call. Replace a bulk operation on a
derived-type `DbSet` with one on the root type narrowed by `OfType<TDerived>()`. If you subscribe to the events, expect more than one
`Executing`/`Executed` pair for a two-phase operation (one for `ReadTargets`, one per `WriteTargets` batch), filter on `Phase`, and sum the
counts of the `WriteTargets` `Executed` events for the totals. Subscribe to `BulkDeleteFailed`/`BulkUpdateFailed` to see an operation that
throws.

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


