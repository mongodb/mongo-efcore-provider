# EF-491: Only accept `DateTime` values with `Kind=Utc`

## Problem

A BSON date is an absolute UTC instant. When the provider writes a .NET `DateTime` whose `Kind` is `Unspecified` or
`Local`, the C# driver's `DateTimeSerializer` calls `DateTime.ToUniversalTime()`, which treats `Unspecified` as the
host machine's local time zone. The stored instant, and the MQL literal sent for query constants and parameters,
therefore depend on the time zone of the machine running the application. Values are read back with `Kind=Utc` by
default, so on a non-UTC host an `Unspecified` value does not round-trip.

Npgsql takes the closest comparable position: `DateTime` maps to `timestamp with time zone` and writing a non-`Utc`
kind throws. MongoDB has no equivalent of `timestamp without time zone`, so the same approach fits.

## Decisions (agreed)

- The provider throws `InvalidOperationException` for `DateTime` values with `Kind=Unspecified` or `Kind=Local`
  wherever it converts a `DateTime` to BSON, or hands one to the driver to convert (with the gaps listed in
  `BREAKING-CHANGES.md`).
- The opt-out is a **context option** (not an `AppContext` switch): `o.AllowNonUtcDateTimes()` on
  `MongoDbContextOptionsBuilder`. It restores today's behaviour exactly.
- Properties configured with `HasDateTimeKind(DateTimeKind.Local)` (or `BsonDateTimeOptions(Kind = Local)`) keep
  accepting `Local` values without the opt-out. `Unspecified` is still rejected for them.
- `DateTime.MinValue` and `DateTime.MaxValue` are always accepted (the driver already special-cases them).
- EF8, EF9, EF10 and EF11 all get the new default. No per-version `#if`.
- Date-only properties need no handling: `BsonDateTimeOptionsAttributeConvention` already throws
  `NotSupportedException` for `DateOnly = true`.

## Scope

In scope, on this branch (driver-LINQ query path only; the native translator is not on this base, and when it rebases it
must call the shared rule, `UtcDateTimeSerializer.Validate`, where it puts constants and parameter values into a query, as
the driver-LINQ translation does; see "Query values" below):

- `SaveChanges` inserts, updates and replaces, including owned and nested entities and collections or arrays of
  `DateTime`, and `DateTime?`.
- Query constants and parameters, wherever they appear in the query (compared with a property, next to a computed value
  such as `e.Date.AddDays(1)`, as the receiver of a method, in a `Contains` list, a projection or a conditional), and values
  the driver evaluates on the client (`new DateTime(...)`, `DateTime.Now`).
- `ExecuteUpdate` setter values, including values inside a setter that reads the document.
- Value converters whose provider type is `DateTime`: on writes for a property of any type; on query values only for a
  `DateTime` property (see "Query values").

Out of scope: `DateTimeOffset` (already unambiguous), `DateOnly`, reads (deserialization is unchanged).

## Design

### Option plumbing

- `MongoOptionsExtension` gains `bool AllowNonUtcDateTimes { get; }` and
  `virtual MongoOptionsExtension WithAllowNonUtcDateTimes(bool)`, following the existing `With*` clone pattern.
  Copied in the copy constructor.
- `ExtensionInfo.ShouldUseSameServiceProvider` includes the flag, because the serializer factory is a singleton per
  service provider. The flag is added to `PopulateDebugInfo` and `GetServiceProviderHashCode`.
- `MongoDbContextOptionsBuilder.AllowNonUtcDateTimes(bool allow = true)` returns the builder, updating the extension
  via `IMongoDbContextOptionsBuilderInfrastructure.OptionsBuilder` as other provider builders do.

### Serializer factory

- `BsonSerializerFactory` keeps its public parameterless constructor (unchanged public surface) and gains an internal
  constructor taking the `allowNonUtcDateTimes` flag. `AddEntityFrameworkMongoDB` registers the singleton from the
  context options so the flag reaches it.
- `CreateTypeSerializer(Type, IReadOnlyProperty?)`, `CreateTypeSerializer(IReadOnlyProperty)` and
  `GetPropertySerializationInfo` become instance methods, so the flag flows through every nested creation
  (nullable, array, collection, dictionary, value-converter provider type).
- Write paths get the injected factory: `MongoUpdate` (reached through `MongoDatabaseWrapper`; the factory parameter of
  `MongoUpdate.CreateAll` is required, so a caller cannot silently ignore the option) and the constant setter values of
  `ExecuteUpdate` (the shaped-query visitor's `SerializeConstant`).
- Everything else uses the static `BsonSerializerFactory.NonValidating`, which returns today's serializers: reading
  (`BsonBinding`), the field serializers handed to driver LINQ (`EntitySerializer.TryGetMemberSerializationInfo` and the
  LINQ-translating visitor's `Mql.Field` serializers; see "Query values"), discriminator values (`MongoEFDiscriminator`)
  and the generated Queryable Encryption schema (`QueryableEncryptionSchemaGenerator`). The last one does serialize a
  `DateTime`: the `min`/`max` bounds of `IsEncryptedForRange` on a `DateTime` property. Those bounds are schema metadata,
  not stored data, and are deliberately not validated, so an `Unspecified` bound is still converted through the host time
  zone (a known gap, listed in `BREAKING-CHANGES.md`; candidate for a follow-up ticket).

### Validating serializer

`UtcDateTimeSerializer` (internal) wraps the driver `DateTimeSerializer`:

- `Deserialize` delegates unchanged.
- `Serialize` checks `value.Kind` first. Accepted: `Utc`; `Local` only when constructed for a Local-kind property;
  any kind when the value is `DateTime.MinValue` or `DateTime.MaxValue`. Otherwise throws
  `InvalidOperationException`: names the property (when known) and the kind, and points to `AllowNonUtcDateTimes()`.
- Implements `IRepresentationConfigurable` (and forwards `WithRepresentation`) so `BsonRepresentation` handling in
  `ApplyBsonRepresentation` keeps working.
- Selection in the factory: with `allowNonUtcDateTimes` the existing `DateTimeSerializer` instances are returned
  untouched; otherwise the wrapper over the instance matching the property's `DateTimeKind`.
- Equality compares the inner serializer and the `Local` allowance, not the property name (which only feeds the message).
- The rule is one internal static, `UtcDateTimeSerializer.Validate(DateTime value, bool allowLocal, string? propertyName)`,
  which the serializer and the query translation share.

### Query values

The validating serializer is used only where the provider writes values itself. It cannot be the field serializer for
queries: driver LINQ requires both operands of a comparison, conditional (`?:`) or coalesce (`??`) to have equal
serializers, and it gives computed values such as `e.Date.AddDays(1)` the plain driver `DateTimeSerializer`, which no
wrapper can equal. With the wrapper as the field serializer, `e.Date == e.Other`, `e.Date.AddDays(1) > e.Other` and similar
queries could not be translated, and a value compared with a computed value was serialized by the driver's serializer
without any check. So the field serializers handed to driver LINQ are the driver's own (as before this change), and query
values are validated by `MongoEFToLinqTranslatingExpressionVisitor` where they enter the translated tree, which it does
for every execution with the `QueryContext`, so parameter values are known:

- every constant, every query parameter (replaced by its value there), and every `DateTime` expression that references
  nothing from the documents, which the driver would evaluate on the client (`new DateTime(2008, 10, 24)`, `DateTime.Now`,
  `DateTime.Now.AddDays(-1)`, `DateTime.Now.ToUniversalTime()`; the evaluated value is what is checked, not its parts).
  A `DateTime` or `DateTime?` value evaluated here replaces the expression in the translated tree as a constant, so it is
  evaluated once per execution and the value sent is the value checked (if the expression throws, it may have been
  evaluated twice, once for the check and once by the driver, before the same exception surfaces); a sequence is checked and left for the driver to
  evaluate again. An expression that the driver evaluates whole (no lambda, no reference to the documents) whose type is
  a primitive (a number, `bool`, `char`), an enum, `string`, `decimal`, `Guid`, `TimeSpan`, `DateOnly`, `TimeOnly` or
  `DateTimeOffset`, or a nullable one of these (`DateTime.Now.Year`, a `TimeSpan` difference, a `bool` comparison), is
  not checked: the driver sends only its value, so no `DateTime` is sent. An expression with a lambda in it
  (`dates.Any(d => d > DateTime.Now)`) is walked into and checked, and so is a value of any other type (a tuple, an
  anonymous type, `object`, an array) that may hold a `DateTime`;
- each element of a sequence of `DateTime` or `DateTime?` (a `Contains` list);
- this covers query filters and projections, the filters of `ExecuteUpdate`/`ExecuteDelete`, and the bodies of
  `ExecuteUpdate` setters that read the document, which are all translated through this visitor.

A value compared directly with a property (`==`, `!=`, `<`, `<=`, `>`, `>=`, `Equals`, or as an element of a `Contains`
list; the property is a `DateTime` or `DateTime?` property, and may be owned or shadow through `EF.Property`) is
serialized by the driver with that property's serializer, so it gets the property's treatment, as for a write: the
message names the property, a `Local` value is accepted when the property is configured as `Local`, and for a property
with a value converter the converted value is checked when it is a `DateTime` (and nothing is checked when it is not).
Not covered: a value compared with a property of another type whose converter produces a `DateTime` (a `DateTimeOffset`
or `string` property, say). The comparison is only recorded for `DateTime` properties and the visitor only inspects
`DateTime` values, so such a value is converted and sent without a check; writes of such a property are checked.
Everywhere else the value must be `Utc` (or `MinValue`/`MaxValue`). A value compared with
`DateTimeOffset.DateTime` or `.Date` may also be `Unspecified`: EF-473 takes it as the same wall-clock value, with no time
zone conversion. With `AllowNonUtcDateTimes()` the visitor checks nothing.

## Error handling

Failure surfaces before anything is sent: during `SaveChanges` the exception propagates from serialization before any
batch is sent for that entry; in queries and `ExecuteUpdate`/`ExecuteDelete` it surfaces while the query is translated for
the execution. No partial-write concern beyond what `SaveChanges` already has.

## Testing

Unit (`UnitTests`):
- `UtcDateTimeSerializer`: each `Kind` against default, Utc and Local property kinds; `MinValue`/`MaxValue`; message
  content; representation forwarding.
- Options: copy constructor, `ShouldUseSameServiceProvider` differs by flag, builder method, debug info.
- Factory: wrapper returned by default (including nullable, array, collection, converter provider type), unwrapped
  with the opt-out.

Functional (`FunctionalTests`), each shape also run with the opt-out to assert it restores current behaviour:
- Insert and update with `Unspecified` and `Local` throw; `Utc` round-trips.
- Owned entity, `DateTime?` and `DateTime` collection cases.
- Query constant and parameter with a non-Utc value throw; `Utc` matches.
- `ExecuteUpdate` setter with a non-Utc value throws (EF9+).
- `HasDateTimeKind(Local)` property accepts `Local`, rejects `Unspecified`.
- Query shapes with two `DateTime` operands (property against property, including nullable, owned and shadow; in
  `Where`, `Select`, `?:`, `??`, `OrderBy`; against `AddDays` results), with Utc data, return the right rows in strict mode
  and with the opt-out; non-Utc values next to driver-serialized operands (`e.Date.AddDays(1) > u`, `u.AddDays(e.Count)`,
  `DateTimeOffset.UtcDateTime`/`.DateTime`, self-referencing `ExecuteUpdate` setters) are rejected in strict mode and
  converted as before with the opt-out; a `Local` value is accepted only in a direct comparison with a `Local` property.

Specification tests: EF Core's inherited test bodies use `DateTime` literals with `Kind=Unspecified` (for example
`new DateTime(1998, 1, 1)`), which this repo cannot edit. Every spec failure the check caused was such an inherited
body, so the spec test store (`MongoTestStore.AddProviderOptions`) opts out with `AllowNonUtcDateTimes()` and a
comment pointing at `FunctionalTests/Serialization/NonUtcDateTime*Tests` for the real coverage. This refines the
original plan to baseline with `// Fails`: nothing is baselined. The two owned overrides `Where_Join_Exists` and
`Where_Join_Exists_Inequality` use `DateTimeKind.Utc` literals so their MQL baselines no longer depend on the host zone.

Verification: full suite on EF8, EF9, EF10 and EF11 (`/test-all`) with `MONGODB_URI` and `ATLAS_URI` unset. Guard
tests are proven to discriminate by mutation (remove the check, confirm the tests fail; put the validating serializer
back on query fields, confirm the two-operand query tests fail).

## Docs

- `BREAKING-CHANGES.md`: new entry with a before/after example, the `HasDateTimeKind(Local)` exemption, and the
  opt-out.
- Docs page covering `DateTime` handling: state the Utc requirement and the option.

## Risks

- Behavioural break for apps using `DateTime.Now` or time-zone-less parsed values. Mitigated by the opt-out and the
  breaking-changes entry.
- The static-to-instance conversion touches several call sites; the full-suite run guards against a missed
  serialization path.
