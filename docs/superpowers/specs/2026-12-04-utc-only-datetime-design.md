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
  wherever it converts a `DateTime` to BSON.
- The opt-out is a **context option** (not an `AppContext` switch): `o.AllowNonUtcDateTimes()` on
  `MongoDbContextOptionsBuilder`. It restores today's behaviour exactly.
- Properties configured with `HasDateTimeKind(DateTimeKind.Local)` (or `BsonDateTimeOptions(Kind = Local)`) keep
  accepting `Local` values without the opt-out. `Unspecified` is still rejected for them.
- `DateTime.MinValue` and `DateTime.MaxValue` are always accepted (the driver already special-cases them).
- EF8, EF9, EF10 and EF11 all get the new default. No per-version `#if`.
- Date-only properties need no handling: `BsonDateTimeOptionsAttributeConvention` already throws
  `NotSupportedException` for `DateOnly = true`.

## Scope

In scope, on this branch (driver-LINQ query path only; the native translator is not on this base and will pick the
check up from the shared serializer when it rebases):

- `SaveChanges` inserts, updates and replaces, including owned and nested entities and collections or arrays of
  `DateTime`, and `DateTime?`.
- Query constants and parameters compared to a `DateTime` property.
- `ExecuteUpdate` setter values.
- Value converters whose provider type is `DateTime`.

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
- Callers that serialize get the injected factory: `EntitySerializer` (already has it), the shaped-query and
  LINQ-translating visitors (already have it), `MongoUpdate` write paths (reached through `MongoDatabaseWrapper`).
- Read-only callers (`BsonBinding`, `MongoEFDiscriminator`, `QueryableEncryptionSchemaGenerator`) never serialize a
  `DateTime`. They use a static non-validating path that preserves today's serializers.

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

## Error handling

Failure surfaces at serialization time: during `SaveChanges` the exception propagates before any batch is sent for
that entry; in queries it surfaces while building the filter. No partial-write concern beyond what
`SaveChanges` already has.

## Testing

Unit (`UnitTests`):
- `UtcDateTimeSerializer`: each `Kind` against default, Utc and Local property kinds; `MinValue`/`MaxValue`; message
  content; representation forwarding.
- Options: copy constructor, `ShouldUseSameServiceProvider` differs by flag, builder method, debug info.
- Factory: wrapper returned by default (including nullable, array, collection, converter provider type), unwrapped
  with the opt-out.

Functional (`FunctionalTests`), each asserting the opt-out restores current behaviour:
- Insert and update with `Unspecified` and `Local` throw; `Utc` round-trips.
- Owned entity, `DateTime?` and `DateTime` collection cases.
- Query constant and parameter with a non-Utc value throw; `Utc` matches.
- `ExecuteUpdate` setter with a non-Utc value throws (EF9+).
- `HasDateTimeKind(Local)` property accepts `Local`, rejects `Unspecified`.

Specification tests: EF Core's inherited test bodies use `DateTime` literals with `Kind=Unspecified` (for example
`new DateTime(1998, 1, 1)`), which this repo cannot edit. Every spec failure the check caused was such an inherited
body, so the spec test store (`MongoTestStore.AddProviderOptions`) opts out with `AllowNonUtcDateTimes()` and a
comment pointing at `FunctionalTests/Serialization/NonUtcDateTime*Tests` for the real coverage. This refines the
original plan to baseline with `// Fails`: nothing is baselined. The two owned overrides `Where_Join_Exists` and
`Where_Join_Exists_Inequality` use `DateTimeKind.Utc` literals so their MQL baselines no longer depend on the host zone.

Verification: full suite on EF8, EF9, EF10 and EF11 (`/test-all`) with `MONGODB_URI` and `ATLAS_URI` unset. Guard
tests are proven to discriminate by mutation (remove the check, confirm the tests fail).

## Docs

- `BREAKING-CHANGES.md`: new entry with a before/after example, the `HasDateTimeKind(Local)` exemption, and the
  opt-out.
- Docs page covering `DateTime` handling: state the Utc requirement and the option.

## Risks

- Behavioural break for apps using `DateTime.Now` or time-zone-less parsed values. Mitigated by the opt-out and the
  breaking-changes entry.
- The static-to-instance conversion touches several call sites; the full-suite run guards against a missed
  serialization path.
