# EF-491: Utc-only `DateTime` Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The provider throws `InvalidOperationException` when it would convert a `DateTime` with `Kind=Unspecified` or `Local` to BSON, with a context option `AllowNonUtcDateTimes()` that restores today's host-time-zone conversion.

**Architecture:** A validating serializer (`UtcDateTimeSerializer`) wraps the driver's `DateTimeSerializer`. `BsonSerializerFactory` becomes option-aware (its serializer-creating methods become instance methods that read a flag from a new singleton options service), and every serializing call site uses the injected factory. Read-only call sites use a non-validating factory instance, so deserialization is untouched.

**Tech Stack:** C# / .NET (EF8 `net8.0`, EF9 `net8.0`, EF10 `net10.0`, EF11 `net11.0`), EF Core provider APIs, MongoDB C# driver 3.14.1, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-04-utc-only-datetime-design.md`

## Global Constraints

- Branch is `EF-491` (cut from `upstream/main` at `dfc4aff5`). Every commit subject starts `EF-491: `. No worktrees. Do not touch other branches.
- `src/` is `<Nullable>enable</Nullable>`; preserve file BOMs (several files start with a BOM — edit in place, do not rewrite whole files).
- No per-EF-version `#if` for this feature; it applies on EF8, EF9, EF10 and EF11.
- Public surface added is exactly: `MongoOptionsExtension.AllowNonUtcDateTimes`, `MongoOptionsExtension.WithAllowNonUtcDateTimes(bool)`, `MongoDbContextOptionsBuilder.AllowNonUtcDateTimes(bool allow = true)`. `BsonSerializerFactory` keeps its public parameterless constructor and its existing public members. Everything else added is `internal`.
- The opt-out must restore today's behaviour exactly (the unwrapped driver `DateTimeSerializer` instances).
- The check applies on writes only. `Deserialize` is unchanged.
- Run tests with `MONGODB_URI` and `ATLAS_URI` unset (`env -u MONGODB_URI -u ATLAS_URI dotnet test ...`).
- Never use xUnit `Skip` to hide a failure. Spec-test baselines go green via `// Fails` plus an entry in `docs/failing-spec-tests.md`.
- Build/test commands: `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF10"`; run one class with `dotnet test <project> -c "Debug EF10" --no-build --filter "FullyQualifiedName~ClassName"`. Test projects always target `net10.0` (expected). EF11 `SpecificationTests` run through their own `.exe` (see `AGENTS.md`).

## Review Focus

Inputs the spec implies but no obvious task exercises; each has a pinning test in the task named.

1. **A bad entity among good ones writes nothing.** `MongoUpdate.CreateAll(...)` is `.ToList()`ed before any batch is sent, so one non-Utc entity must fail the whole save with zero documents written (Task 4).
2. **An unmodified non-Utc property on a modified entity does not throw.** `WriteEntity` filters to `IsModified` properties for `Modified` entries; only written values are validated (Task 4).
3. **`SaveChangesAsync` rejects too**, same exception (Task 4).
4. **`default(DateTime)`, `MinValue`, `MaxValue` with `Unspecified` kind are accepted** (Task 2 unit, Task 4 functional).
5. **`HasDateTimeKind(Local)` property: `Local` accepted, `Unspecified` rejected** (Task 2 unit, Task 5 functional).
6. **A `DateTime?` that is `null` is never validated**; a non-null non-Utc `DateTime?` is rejected (Task 4).
7. **Two contexts in one process, one with the opt-out and one without, behave independently** (separate service providers via `ShouldUseSameServiceProvider`) (Task 1 unit, Task 4 functional).
8. **Known gap (document, do not fix):** `Dictionary<string, DateTime>` values are serialized by the driver's registry serializer, not the factory, so they are not validated (BREAKING-CHANGES.md notes it, Task 7).

---

### Task 1: The `AllowNonUtcDateTimes` option

**Files:**
- Modify: `src/MongoDB.EntityFrameworkCore/Infrastructure/MongoOptionsExtension.cs`
- Modify: `src/MongoDB.EntityFrameworkCore/Infrastructure/MongoDbContextOptionsBuilder.cs`
- Test: `tests/MongoDB.EntityFrameworkCore.UnitTests/Infrastructure/MongoOptionsExtensionTest.cs`

**Interfaces:**
- Consumes: nothing from earlier tasks.
- Produces: `bool MongoOptionsExtension.AllowNonUtcDateTimes { get; }`; `virtual MongoOptionsExtension MongoOptionsExtension.WithAllowNonUtcDateTimes(bool allowNonUtcDateTimes)`; `virtual MongoDbContextOptionsBuilder MongoDbContextOptionsBuilder.AllowNonUtcDateTimes(bool allow = true)`. The flag is part of `ShouldUseSameServiceProvider` and `GetServiceProviderHashCode`.

- [ ] **Step 1: Write the failing tests**

Append to `MongoOptionsExtensionTest` (the class is `public static`, tests are `public static`):

```csharp
    [Fact]
    public static void AllowNonUtcDateTimes_defaults_to_false_and_can_be_set()
    {
        Assert.False(new MongoOptionsExtension().AllowNonUtcDateTimes);
        Assert.True(new MongoOptionsExtension().WithAllowNonUtcDateTimes(true).AllowNonUtcDateTimes);
    }

    [Fact]
    public static void AllowNonUtcDateTimes_survives_cloning_through_other_With_methods()
    {
        var options = new MongoOptionsExtension()
            .WithAllowNonUtcDateTimes(true)
            .WithDatabaseName("MyDatabase");

        Assert.True(options.AllowNonUtcDateTimes);
    }

    [Fact]
    public static void AllowNonUtcDateTimes_makes_service_providers_differ()
    {
        var strict = new MongoOptionsExtension().WithConnectionString("mongodb://localhost:1234").WithDatabaseName("D");
        var lenient = strict.WithAllowNonUtcDateTimes(true);

        Assert.False(strict.Info.ShouldUseSameServiceProvider(lenient.Info));
        Assert.True(strict.Info.ShouldUseSameServiceProvider(strict.WithDatabaseName("D").Info));
        Assert.NotEqual(strict.Info.GetServiceProviderHashCode(), lenient.Info.GetServiceProviderHashCode());
    }

    [Fact]
    public static void AllowNonUtcDateTimes_can_be_set_through_the_options_builder()
    {
        var builder = new DbContextOptionsBuilder().UseMongoDB(
            "mongodb://localhost:1234", "MyDatabase", o => o.AllowNonUtcDateTimes());

        Assert.True(builder.Options.FindExtension<MongoOptionsExtension>()!.AllowNonUtcDateTimes);

        var unset = new DbContextOptionsBuilder().UseMongoDB("mongodb://localhost:1234", "MyDatabase");
        Assert.False(unset.Options.FindExtension<MongoOptionsExtension>()!.AllowNonUtcDateTimes);

        var off = new DbContextOptionsBuilder().UseMongoDB(
            "mongodb://localhost:1234", "MyDatabase", o => o.AllowNonUtcDateTimes().AllowNonUtcDateTimes(false));
        Assert.False(off.Options.FindExtension<MongoOptionsExtension>()!.AllowNonUtcDateTimes);
    }
```

- [ ] **Step 2: Run to verify they fail to compile**

Run: `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF10"`
Expected: FAIL — `AllowNonUtcDateTimes` / `WithAllowNonUtcDateTimes` not defined.

- [ ] **Step 3: Implement**

In `MongoOptionsExtension.cs`:

1. In the copy constructor add `AllowNonUtcDateTimes = copyFrom.AllowNonUtcDateTimes;`.
2. After `WithQueryableEncryptionSchemaMode` add:

```csharp
    /// <summary>
    /// Whether <see cref="DateTime"/> values with <see cref="DateTimeKind.Unspecified"/> or <see cref="DateTimeKind.Local"/>
    /// are converted to UTC through the host's local time zone when stored, instead of being rejected.
    /// </summary>
    public bool AllowNonUtcDateTimes { get; private set; }

    /// <summary>
    /// Specify whether <see cref="DateTime"/> values that are not <see cref="DateTimeKind.Utc"/> are accepted.
    /// </summary>
    /// <param name="allowNonUtcDateTimes">
    /// <see langword="true"/> to convert <see cref="DateTimeKind.Unspecified"/> and <see cref="DateTimeKind.Local"/> values
    /// to UTC through the host's local time zone; <see langword="false"/> (the default) to throw for them.
    /// </param>
    /// <returns>The <see cref="MongoOptionsExtension"/> to continue chaining configuration.</returns>
    public virtual MongoOptionsExtension WithAllowNonUtcDateTimes(bool allowNonUtcDateTimes)
    {
        var clone = Clone();
        clone.AllowNonUtcDateTimes = allowNonUtcDateTimes;
        return clone;
    }
```

3. In `ExtensionInfo.GetServiceProviderHashCode` use `HashCode.Combine(Extension.ConnectionString, Extension.DatabaseName, Extension.AllowNonUtcDateTimes)`.
4. In `ShouldUseSameServiceProvider` append `&& Extension.AllowNonUtcDateTimes == otherInfo.Extension.AllowNonUtcDateTimes`.
5. In `PopulateDebugInfo` add `AddDebugInfo(debugInfo, nameof(AllowNonUtcDateTimes), Extension.AllowNonUtcDateTimes);`.

In `MongoDbContextOptionsBuilder.cs` add (needs `using Microsoft.EntityFrameworkCore.Infrastructure;` — already imported for `DbContextOptionsBuilder`-adjacent types; add it if missing):

```csharp
    /// <summary>
    /// Allows <see cref="DateTime"/> values with <see cref="DateTimeKind.Unspecified"/> or <see cref="DateTimeKind.Local"/> to be
    /// stored, converting them to UTC through the host's local time zone as earlier versions did. By default such values
    /// throw <see cref="InvalidOperationException"/>, because the stored instant would depend on the time zone of the machine
    /// running the application.
    /// </summary>
    /// <param name="allow"><see langword="true"/> to allow them (the default when called); <see langword="false"/> to reject them.</param>
    /// <returns>The same builder so that multiple calls can be chained.</returns>
    public virtual MongoDbContextOptionsBuilder AllowNonUtcDateTimes(bool allow = true)
    {
        var extension = (OptionsBuilder.Options.FindExtension<MongoOptionsExtension>() ?? new MongoOptionsExtension())
            .WithAllowNonUtcDateTimes(allow);

        ((IDbContextOptionsBuilderInfrastructure)OptionsBuilder).AddOrUpdateExtension(extension);
        return this;
    }
```

- [ ] **Step 4: Run tests**

Run: `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF10" && dotnet test tests/MongoDB.EntityFrameworkCore.UnitTests -c "Debug EF10" --no-build --filter "FullyQualifiedName~MongoOptionsExtensionTest"`
Expected: PASS, including the four new tests.

- [ ] **Step 5: Commit**

```bash
git add src/MongoDB.EntityFrameworkCore/Infrastructure/MongoOptionsExtension.cs src/MongoDB.EntityFrameworkCore/Infrastructure/MongoDbContextOptionsBuilder.cs tests/MongoDB.EntityFrameworkCore.UnitTests/Infrastructure/MongoOptionsExtensionTest.cs
git commit -m "EF-491: Add the AllowNonUtcDateTimes context option"
```

---

### Task 2: `UtcDateTimeSerializer`

**Files:**
- Create: `src/MongoDB.EntityFrameworkCore/Serializers/UtcDateTimeSerializer.cs`
- Test: `tests/MongoDB.EntityFrameworkCore.UnitTests/Serializers/UtcDateTimeSerializerTests.cs`

**Interfaces:**
- Consumes: nothing (standalone).
- Produces: `internal sealed class UtcDateTimeSerializer : StructSerializerBase<DateTime>, IRepresentationConfigurable<UtcDateTimeSerializer>` with constructor `UtcDateTimeSerializer(DateTimeSerializer inner, bool allowLocal, string? propertyName)`. `Serialize` throws `InvalidOperationException` for a rejected value; `Deserialize` delegates. Accepts: `Utc`; `Local` only when `allowLocal`; any kind when the value is `DateTime.MinValue` or `DateTime.MaxValue`.

- [ ] **Step 1: Write the failing tests**

`tests/MongoDB.EntityFrameworkCore.UnitTests/Serializers/UtcDateTimeSerializerTests.cs` (copy the license header from a neighbouring test file):

```csharp
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.EntityFrameworkCore.Serializers;

namespace MongoDB.EntityFrameworkCore.UnitTests.Serializers;

public class UtcDateTimeSerializerTests
{
    private static BsonValue Write(UtcDateTimeSerializer serializer, DateTime value)
    {
        var document = new BsonDocument();
        using (var writer = new BsonDocumentWriter(document))
        {
            writer.WriteStartDocument();
            writer.WriteName("v");
            serializer.Serialize(BsonSerializationContext.CreateRoot(writer), value);
            writer.WriteEndDocument();
        }

        return document["v"];
    }

    private static UtcDateTimeSerializer Strict(string? property = null)
        => new(DateTimeSerializer.Instance, allowLocal: false, property);

    private static UtcDateTimeSerializer AllowingLocal(string? property = null)
        => new(DateTimeSerializer.LocalInstance, allowLocal: true, property);

    [Fact]
    public void Utc_value_is_written_unchanged()
    {
        var value = new DateTime(2008, 10, 24, 1, 2, 3, DateTimeKind.Utc);

        var written = Write(Strict(), value);

        Assert.Equal(BsonType.DateTime, written.BsonType);
        Assert.Equal(value, written.ToUniversalTime());
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Non_utc_value_throws_naming_the_property_the_kind_and_the_opt_out(DateTimeKind kind)
    {
        var value = DateTime.SpecifyKind(new DateTime(2008, 10, 24), kind);

        var exception = Assert.Throws<InvalidOperationException>(() => Write(Strict("Order.OrderDate"), value));

        Assert.Contains("Order.OrderDate", exception.Message);
        Assert.Contains($"Kind={kind}", exception.Message);
        Assert.Contains("AllowNonUtcDateTimes", exception.Message);
    }

    [Fact]
    public void Message_without_a_property_omits_the_property_clause()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => Write(Strict(), DateTime.SpecifyKind(new DateTime(2008, 10, 24), DateTimeKind.Unspecified)));

        Assert.DoesNotContain("property", exception.Message);
    }

    [Fact]
    public void Local_is_accepted_when_allowed_but_unspecified_is_not()
    {
        var local = DateTime.SpecifyKind(new DateTime(2008, 10, 24, 12, 0, 0), DateTimeKind.Local);
        Assert.Equal(local.ToUniversalTime(), Write(AllowingLocal("P"), local).ToUniversalTime());

        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        var exception = Assert.Throws<InvalidOperationException>(() => Write(AllowingLocal("P"), unspecified));
        Assert.Contains("Kind=Unspecified", exception.Message);
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Utc)]
    public void MinValue_and_MaxValue_are_accepted_whatever_the_kind(DateTimeKind kind)
    {
        Write(Strict(), DateTime.SpecifyKind(DateTime.MinValue, kind));
        Write(Strict(), DateTime.SpecifyKind(DateTime.MaxValue, kind));
    }

    [Fact]
    public void Deserialize_delegates_to_the_inner_serializer()
    {
        var document = new BsonDocument("v", new BsonDateTime(new DateTime(2008, 10, 24, 1, 2, 3, DateTimeKind.Utc)));
        using var reader = new BsonDocumentReader(document);
        reader.ReadStartDocument();
        reader.ReadName("v");

        var value = Strict().Deserialize(BsonDeserializationContext.CreateRoot(reader));

        Assert.Equal(new DateTime(2008, 10, 24, 1, 2, 3, DateTimeKind.Utc), value);
        Assert.Equal(DateTimeKind.Utc, value.Kind);
    }

    [Fact]
    public void WithRepresentation_keeps_the_check_and_changes_the_representation()
    {
        var configured = (UtcDateTimeSerializer)((IRepresentationConfigurable)Strict("P")).WithRepresentation(BsonType.String);

        Assert.Equal(BsonType.String, configured.Representation);
        Assert.Equal(BsonType.String, Write(configured, new DateTime(2008, 10, 24, 0, 0, 0, DateTimeKind.Utc)).BsonType);
        Assert.Throws<InvalidOperationException>(
            () => Write(configured, DateTime.SpecifyKind(new DateTime(2008, 10, 24), DateTimeKind.Unspecified)));
    }

    [Fact]
    public void Serializers_with_the_same_configuration_are_equal()
    {
        Assert.Equal(Strict("P"), Strict("P"));
        Assert.NotEqual(Strict("P"), AllowingLocal("P"));
        Assert.Equal(Strict("P").GetHashCode(), Strict("P").GetHashCode());
    }
}
```

- [ ] **Step 2: Run to verify failure**

Run: `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF10"`
Expected: FAIL — `UtcDateTimeSerializer` not defined.

- [ ] **Step 3: Implement**

`src/MongoDB.EntityFrameworkCore/Serializers/UtcDateTimeSerializer.cs` (license header copied from `BsonSerializerFactory.cs`):

```csharp
using System;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

namespace MongoDB.EntityFrameworkCore.Serializers;

/// <summary>
/// Wraps the driver's <see cref="DateTimeSerializer"/> so that only <see cref="DateTimeKind.Utc"/> values are written.
/// </summary>
/// <remarks>
/// A BSON date is an absolute UTC instant, but the driver converts a <see cref="DateTimeKind.Unspecified"/> or
/// <see cref="DateTimeKind.Local"/> value with the host machine's time zone, so what is stored (or sent in a query) would depend
/// on where the application runs. Reading is unchanged.
/// </remarks>
internal sealed class UtcDateTimeSerializer
    : StructSerializerBase<DateTime>, IRepresentationConfigurable<UtcDateTimeSerializer>
{
    private readonly DateTimeSerializer _inner;
    private readonly bool _allowLocal;
    private readonly string? _propertyName;

    /// <param name="inner">The driver serializer that does the reading and writing.</param>
    /// <param name="allowLocal">
    /// <see langword="true"/> for a property that was configured for local time (<c>HasDateTimeKind(DateTimeKind.Local)</c>),
    /// which keeps accepting <see cref="DateTimeKind.Local"/> values.
    /// </param>
    /// <param name="propertyName">The property being serialized, for the error message, or <see langword="null"/>.</param>
    public UtcDateTimeSerializer(DateTimeSerializer inner, bool allowLocal, string? propertyName)
    {
        ArgumentNullException.ThrowIfNull(inner);

        _inner = inner;
        _allowLocal = allowLocal;
        _propertyName = propertyName;
    }

    /// <inheritdoc />
    public BsonType Representation => _inner.Representation;

    /// <inheritdoc />
    public override DateTime Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
        => _inner.Deserialize(context, args);

    /// <inheritdoc />
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, DateTime value)
    {
        Validate(value);
        _inner.Serialize(context, args, value);
    }

    /// <inheritdoc />
    public UtcDateTimeSerializer WithRepresentation(BsonType representation)
        => new(_inner.WithRepresentation(representation), _allowLocal, _propertyName);

    IBsonSerializer IRepresentationConfigurable.WithRepresentation(BsonType representation)
        => WithRepresentation(representation);

    private void Validate(DateTime value)
    {
        if (value.Kind == DateTimeKind.Utc
            || (value.Kind == DateTimeKind.Local && _allowLocal)
            || value == DateTime.MinValue
            || value == DateTime.MaxValue)
        {
            return;
        }

        var target = _propertyName == null ? "" : $" for property '{_propertyName}'";
        var supported = _allowLocal ? "DateTimeKind.Utc or DateTimeKind.Local" : "DateTimeKind.Utc";
        throw new InvalidOperationException(
            $"Cannot write DateTime{target} with Kind={value.Kind}; only {supported} is supported, because a BSON date is a UTC "
            + "instant and converting from an unspecified or local kind depends on the time zone of the machine running the "
            + "application. Use DateTime.UtcNow, DateTime.SpecifyKind(value, DateTimeKind.Utc) or value.ToUniversalTime(). "
            + "To keep converting through the host's time zone, call AllowNonUtcDateTimes() in the UseMongoDB options.");
    }

    /// <inheritdoc />
    public override bool Equals(object? obj)
        => obj is UtcDateTimeSerializer other
           && _allowLocal == other._allowLocal
           && _propertyName == other._propertyName
           && _inner.Equals(other._inner);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_inner, _allowLocal, _propertyName);
}
```

Note on the "omits the property clause" test: the message must not contain the word `property` when no property name is given. The sentence above has none of those characters outside the `target` clause — verify by running the test; reword if the test fails.

- [ ] **Step 4: Run tests**

Run: `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF10" && dotnet test tests/MongoDB.EntityFrameworkCore.UnitTests -c "Debug EF10" --no-build --filter "FullyQualifiedName~UtcDateTimeSerializerTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/MongoDB.EntityFrameworkCore/Serializers/UtcDateTimeSerializer.cs tests/MongoDB.EntityFrameworkCore.UnitTests/Serializers/UtcDateTimeSerializerTests.cs
git commit -m "EF-491: Add a serializer that only accepts Utc DateTime values"
```

---

### Task 3: Make `BsonSerializerFactory` instance-based (no behaviour change)

Pure refactor: the serializer-creating methods become instance methods so a later task can give them state. All existing tests must stay green, and no `DateTime` is validated yet.

**Files:**
- Modify: `src/MongoDB.EntityFrameworkCore/Serializers/BsonSerializerFactory.cs`
- Modify: `src/MongoDB.EntityFrameworkCore/Serializers/EntitySerializer.cs:101`
- Modify: `src/MongoDB.EntityFrameworkCore/Serializers/MongoEFDiscriminator.cs:68`
- Modify: `src/MongoDB.EntityFrameworkCore/Infrastructure/QueryableEncryptionSchemaGenerator.cs:169`
- Modify: `src/MongoDB.EntityFrameworkCore/Storage/BsonBinding.cs:216,234,263`
- Modify: `src/MongoDB.EntityFrameworkCore/Storage/MongoUpdate.cs` (thread a factory), `src/MongoDB.EntityFrameworkCore/Storage/MongoDatabaseWrapper.cs:80,125`
- Modify: `src/MongoDB.EntityFrameworkCore/Query/Visitors/MongoEFToLinqTranslatingExpressionVisitor.cs:410,498`
- Modify: `src/MongoDB.EntityFrameworkCore/Query/Visitors/MongoShapedQueryCompilingExpressionVisitor.cs:673,682-688`
- Test: existing suites (no new tests); `tests/MongoDB.EntityFrameworkCore.UnitTests/Storage/MongoUpdateReplaceTests.cs` must still compile unchanged.

**Interfaces:**
- Consumes: nothing.
- Produces:
  - `BsonSerializerFactory` instance methods (all `internal`): `IBsonSerializer CreateTypeSerializer(Type type, IReadOnlyProperty? property = null)`, `IBsonSerializer CreateTypeSerializer(IReadOnlyProperty property)`, `BsonSerializationInfo GetPropertySerializationInfo(IReadOnlyProperty property)`.
  - `internal BsonSerializerFactory(Func<bool> allowNonUtcDateTimes)`; the public parameterless constructor delegates with `() => false`.
  - `internal static readonly BsonSerializerFactory NonValidating` (`allowNonUtcDateTimes` always `true`): used by read-only call sites.
  - `MongoUpdate.CreateAll(IEnumerable<IUpdateEntry> entries, BsonSerializerFactory? serializerFactory = null)` (null means `new BsonSerializerFactory()`).

- [ ] **Step 1: Factory changes**

In `BsonSerializerFactory.cs`:

1. Add fields/constructors after the `_entitySerializersCache` field:

```csharp
    private readonly Func<bool> _allowNonUtcDateTimes;

    /// <summary>
    /// Creates a <see cref="BsonSerializerFactory"/> that only accepts <see cref="DateTimeKind.Utc"/> <see cref="DateTime"/> values.
    /// </summary>
    public BsonSerializerFactory()
        : this(() => false)
    {
    }

    internal BsonSerializerFactory(Func<bool> allowNonUtcDateTimes)
    {
        _allowNonUtcDateTimes = allowNonUtcDateTimes;
    }

    /// <summary>
    /// For call sites that only read: reading is never validated, so this never wraps a <see cref="DateTime"/> serializer.
    /// </summary>
    internal static readonly BsonSerializerFactory NonValidating = new(() => true);
```

2. Remove `static` from `CreateTypeSerializer(Type, IReadOnlyProperty?)`, `CreateTypeSerializer(IReadOnlyProperty)`, `CreateValueConverterSerializer`, `GetNullableSerializer` and `GetPropertySerializationInfo`. Keep `GetArraySerializer`, `GetCollectionSerializer`, `GetDictionarySerializer`, `ApplyBsonRepresentation`, `CreateBinaryVectorSerializer`, `CreateGenericSerializer`, `GetBsonType` static. Their recursive calls to `CreateTypeSerializer` stay as plain calls (now instance calls). `GetDateTimeSerializer` stays static for now.
3. `_entitySerializersCache`/`GetEntitySerializer` are already instance.

- [ ] **Step 2: Update the call sites**

- `EntitySerializer.cs:101`: `_bsonSerializerFactory.GetPropertySerializationInfo(property)`.
- `MongoEFToLinqTranslatingExpressionVisitor.cs:410` and `:498`: `_bsonSerializerFactory.CreateTypeSerializer(efProperty)` / `(memberProperty)` (the surrounding methods are instance methods; if the compiler reports a static context, make that method non-static).
- `MongoShapedQueryCompilingExpressionVisitor.cs`:
  - `GetSetElementKey` (line ~673): `BsonSerializerFactory.NonValidating.GetPropertySerializationInfo(property)` — it only reads the element name/path.
  - `SerializeConstant` (line ~682): add a `BsonSerializerFactory bsonSerializerFactory` parameter and call `bsonSerializerFactory.GetPropertySerializationInfo(setter.Property)`; update the two callers in `BuildUpdate` (lines ~623 and ~646) to pass the `bsonSerializerFactory` parameter that `BuildUpdate` already has.
- Read-only: `BsonBinding.cs:216,234`: `BsonSerializerFactory.NonValidating.GetPropertySerializationInfo(property)`; `:263`: `BsonSerializerFactory.NonValidating.CreateTypeSerializer(type)`. `MongoEFDiscriminator.cs:68`: `BsonSerializerFactory.NonValidating.CreateTypeSerializer(_discriminatorProperty)`. `QueryableEncryptionSchemaGenerator.cs:169`: `BsonSerializerFactory.NonValidating.CreateTypeSerializer(property)`.
- `MongoUpdate.cs`: thread a `BsonSerializerFactory serializerFactory` parameter through every static helper that eventually calls `WriteProperty`, as the **first** parameter after existing ones is awkward, so add it as the **last required** parameter: `CreateAll(entries, serializerFactory = null)`, `Create`, `ConvertAdded`, `ConvertDeleted`, `ConvertModified`, `ConvertReplaced`, `CreateWhereFilter`, `WriteConcurrencyTokens`, `WriteEntity`, `WriteNonKeyProperties`, `WriteKeyProperties`, `WriteOwnedEntities`, `WriteProperty`. `WriteProperty` becomes:

```csharp
    private static void WriteProperty(
        IBsonWriter writer, object? value, IProperty property, BsonSerializerFactory serializerFactory)
    {
        var serializationInfo = serializerFactory.GetPropertySerializationInfo(property);
        writer.WriteName(serializationInfo.ElementPath?.Last() ?? serializationInfo.ElementName);
        var root = BsonSerializationContext.CreateRoot(writer);
        serializationInfo.Serializer.Serialize(root, value);
    }
```

  and `CreateAll` becomes:

```csharp
    public static IEnumerable<MongoUpdate> CreateAll(
        IEnumerable<IUpdateEntry> entries, BsonSerializerFactory? serializerFactory = null)
    {
        serializerFactory ??= new BsonSerializerFactory();
        return entries.Select(entry => Create(entry, serializerFactory)).OfType<MongoUpdate>();
    }
```

- `MongoDatabaseWrapper.cs`: add a lazily resolved field and use it at both `CreateAll` calls. Do **not** change the public constructor (it is public API):

```csharp
    private BsonSerializerFactory? _bsonSerializerFactory;

    private BsonSerializerFactory BsonSerializerFactory
        => _bsonSerializerFactory ??= _currentDbContext.Context.GetService<BsonSerializerFactory>();
```

  (`GetService<T>` is `Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService`; add `using MongoDB.EntityFrameworkCore.Serializers;`.) Both call sites become `MongoUpdate.CreateAll(rootEntries, BsonSerializerFactory)`.

- [ ] **Step 3: Build and run the whole fast suite**

Run: `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF10" && env -u MONGODB_URI -u ATLAS_URI dotnet test tests/MongoDB.EntityFrameworkCore.UnitTests -c "Debug EF10" --no-build`
Expected: build clean; unit tests PASS (identical to before — nothing validates yet).

Then: `env -u MONGODB_URI -u ATLAS_URI dotnet test tests/MongoDB.EntityFrameworkCore.FunctionalTests -c "Debug EF10" --no-build`
Expected: PASS. (Healthy run is ~5 minutes; if it hangs far longer, a testcontainer died — stop and investigate.)

- [ ] **Step 4: Commit**

```bash
git add -u src tests
git commit -m "EF-491: Make serializer creation instance-based so it can carry options"
```

---

### Task 4: Validate on write, driven by the context option

**Files:**
- Create: `src/MongoDB.EntityFrameworkCore/Infrastructure/MongoSingletonOptions.cs` (holds `IMongoSingletonOptions` and `MongoSingletonOptions`)
- Modify: `src/MongoDB.EntityFrameworkCore/Extensions/MongoServiceCollectionExtensions.cs:183`
- Modify: `src/MongoDB.EntityFrameworkCore/Serializers/BsonSerializerFactory.cs` (`GetDateTimeSerializer`)
- Test: `tests/MongoDB.EntityFrameworkCore.UnitTests/Serializers/BsonSerializerFactoryDateTimeTests.cs`, `tests/MongoDB.EntityFrameworkCore.FunctionalTests/Serialization/NonUtcDateTimeTests.cs`

**Interfaces:**
- Consumes: `MongoOptionsExtension.AllowNonUtcDateTimes` (Task 1), `UtcDateTimeSerializer` (Task 2), `BsonSerializerFactory(Func<bool>)` and instance `CreateTypeSerializer` (Task 3).
- Produces: `internal interface IMongoSingletonOptions : ISingletonOptions { bool AllowNonUtcDateTimes { get; } }`; DI registration so the singleton `BsonSerializerFactory` reads the flag lazily; `GetDateTimeSerializer` returns a `UtcDateTimeSerializer` unless the flag is set.

- [ ] **Step 1: Write the failing unit tests**

`BsonSerializerFactoryDateTimeTests.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.EntityFrameworkCore.Serializers;

namespace MongoDB.EntityFrameworkCore.UnitTests.Serializers;

public class BsonSerializerFactoryDateTimeTests
{
    private class Entity
    {
        public int Id { get; set; }
        public DateTime When { get; set; }
        public DateTime? MaybeWhen { get; set; }
        public List<DateTime> Whens { get; set; } = [];
        public DateTime[] WhenArray { get; set; } = [];
    }

    private static IReadOnlyEntityType Model(Action<ModelBuilder>? configure = null)
    {
        var builder = new ModelBuilder();
        builder.Entity<Entity>();
        configure?.Invoke(builder);
        return builder.FinalizeModel().FindEntityType(typeof(Entity))!;
    }

    [Fact]
    public void Default_factory_returns_the_validating_serializer_for_DateTime_and_its_wrappers()
    {
        var entityType = Model();
        var factory = new BsonSerializerFactory();

        Assert.IsType<UtcDateTimeSerializer>(factory.CreateTypeSerializer(entityType.FindProperty("When")!));
        Assert.IsType<NullableSerializer<DateTime>>(factory.CreateTypeSerializer(entityType.FindProperty("MaybeWhen")!));
        Assert.IsType<UtcDateTimeSerializer>(factory.CreateTypeSerializer(typeof(DateTime)));
        Assert.Contains(nameof(UtcDateTimeSerializer), ElementSerializerTypeNames(factory, entityType, "Whens"));
        Assert.Contains(nameof(UtcDateTimeSerializer), ElementSerializerTypeNames(factory, entityType, "WhenArray"));
    }

    // The driver's collection and array serializers expose their element serializer as "ItemSerializer"; if a driver
    // version names it differently, print the serializer's property names once and use the right one here.
    private static IEnumerable<string> ElementSerializerTypeNames(
        BsonSerializerFactory factory, IReadOnlyEntityType entityType, string propertyName)
    {
        var serializer = factory.CreateTypeSerializer(entityType.FindProperty(propertyName)!);
        return serializer.GetType().GetProperties()
            .Where(p => p.Name == "ItemSerializer")
            .Select(p => p.GetValue(serializer)!.GetType().Name);
    }

    [Fact]
    public void Opt_out_returns_the_driver_serializers_unchanged()
    {
        var entityType = Model();
        var factory = new BsonSerializerFactory(() => true);

        Assert.Same(DateTimeSerializer.Instance, factory.CreateTypeSerializer(entityType.FindProperty("When")!));
        Assert.Same(DateTimeSerializer.Instance, factory.CreateTypeSerializer(typeof(DateTime)));
    }

    [Fact]
    public void Opt_out_is_read_each_time_not_captured_at_construction()
    {
        var allow = false;
        var factory = new BsonSerializerFactory(() => allow);
        Assert.IsType<UtcDateTimeSerializer>(factory.CreateTypeSerializer(typeof(DateTime)));

        allow = true;
        Assert.Same(DateTimeSerializer.Instance, factory.CreateTypeSerializer(typeof(DateTime)));
    }

    [Fact]
    public void Local_kind_property_gets_a_serializer_that_accepts_Local()
    {
        var entityType = Model(b => b.Entity<Entity>().Property(e => e.When).HasDateTimeKind(DateTimeKind.Local));
        var serializer = new BsonSerializerFactory().CreateTypeSerializer(entityType.FindProperty("When")!);

        var local = DateTime.SpecifyKind(new DateTime(2008, 10, 24, 12, 0, 0), DateTimeKind.Local);
        var document = new MongoDB.Bson.BsonDocument();
        using var writer = new MongoDB.Bson.IO.BsonDocumentWriter(document);
        writer.WriteStartDocument();
        writer.WriteName("v");
        serializer.Serialize(MongoDB.Bson.Serialization.BsonSerializationContext.CreateRoot(writer), local);
        writer.WriteEndDocument();

        Assert.Equal(local.ToUniversalTime(), document["v"].ToUniversalTime());
    }

    [Fact]
    public void NonValidating_never_wraps()
    {
        Assert.Same(DateTimeSerializer.Instance, BsonSerializerFactory.NonValidating.CreateTypeSerializer(typeof(DateTime)));
    }
}
```

- [ ] **Step 2: Write the failing functional tests**

`tests/MongoDB.EntityFrameworkCore.FunctionalTests/Serialization/NonUtcDateTimeTests.cs`. Follow `DateAndTimeSerializationTests` (`: BaseSerializationTests(database)`, `Database.CreateCollection<T>()`, `SingleEntityDbContext.Create(collection, ...)`). Helpers and tests:

```csharp
using Microsoft.EntityFrameworkCore;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Serialization;

public class NonUtcDateTimeTests(TemporaryDatabaseFixture database) : BaseSerializationTests(database)
{
    private static readonly DateTime Unspecified = new(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified);
    private static readonly DateTime Local = new(2008, 10, 24, 12, 0, 0, DateTimeKind.Local);
    private static readonly DateTime Utc = new(2008, 10, 24, 12, 0, 0, DateTimeKind.Utc);

    private class Order : BaseIdEntity
    {
        public DateTime OrderDate { get; set; }
        public DateTime? ShippedDate { get; set; }
        public string Status { get; set; } = "new";
    }

    private static void AssertRejected(Action action)
    {
        // The driver may wrap what the serializer throws, so look for ours anywhere in the chain.
        var exception = Record.Exception(action);
        Assert.NotNull(exception);
        for (var e = exception; e != null; e = e.InnerException)
        {
            if (e is InvalidOperationException && e.Message.Contains("AllowNonUtcDateTimes"))
            {
                return;
            }
        }

        Assert.Fail($"Expected the non-Utc DateTime rejection but got: {exception}");
    }

    private static Action<DbContextOptionsBuilder> AllowNonUtc(IMongoCollection<Order> collection)
        => o => o.UseMongoDB(
            collection.Database.Client, collection.Database.DatabaseNamespace.DatabaseName, m => m.AllowNonUtcDateTimes());

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Insert_throws_for_non_utc(DateTimeKind kind)
    {
        var collection = Database.CreateCollection<Order>();
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new Order {OrderDate = DateTime.SpecifyKind(Utc, kind)});

        AssertRejected(() => db.SaveChanges());
        Assert.Equal(0, collection.CountDocuments(FilterDefinition<Order>.Empty));
    }

    [Fact]
    public async Task InsertAsync_throws_for_non_utc()
    {
        var collection = Database.CreateCollection<Order>();
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new Order {OrderDate = Unspecified});

        var exception = await Record.ExceptionAsync(() => db.SaveChangesAsync());
        Assert.NotNull(exception);
        Assert.Contains("AllowNonUtcDateTimes", exception.ToString());
    }

    [Fact]
    public void Insert_of_utc_round_trips_exactly_with_Kind_Utc()
    {
        var collection = Database.CreateCollection<Order>();
        using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Entities.Add(new Order {OrderDate = Utc});
            db.SaveChanges();
        }

        using var read = SingleEntityDbContext.Create(collection);
        var order = read.Entities.Single();
        Assert.Equal(Utc, order.OrderDate);
        Assert.Equal(DateTimeKind.Utc, order.OrderDate.Kind);
    }

    [Fact]
    public void A_bad_entity_among_good_ones_writes_nothing()
    {
        var collection = Database.CreateCollection<Order>();
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new Order {OrderDate = Utc});
        db.Entities.Add(new Order {OrderDate = Unspecified});
        db.Entities.Add(new Order {OrderDate = Utc});

        AssertRejected(() => db.SaveChanges());
        Assert.Equal(0, collection.CountDocuments(FilterDefinition<Order>.Empty));
    }

    [Fact]
    public void Update_to_non_utc_throws_and_leaves_the_stored_value()
    {
        var collection = Database.CreateCollection<Order>();
        using (var seed = SingleEntityDbContext.Create(collection))
        {
            seed.Entities.Add(new Order {OrderDate = Utc});
            seed.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection);
        var order = db.Entities.Single();
        order.OrderDate = Unspecified;

        AssertRejected(() => db.SaveChanges());

        using var read = SingleEntityDbContext.Create(collection);
        Assert.Equal(Utc, read.Entities.Single().OrderDate);
    }

    [Fact]
    public void Unmodified_non_utc_property_is_not_validated_when_another_property_changes()
    {
        var collection = Database.CreateCollection<Order>();
        using (var seed = SingleEntityDbContext.Create(collection))
        {
            seed.Entities.Add(new Order {OrderDate = Utc});
            seed.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection);
        var order = db.Entities.Single();
        order.OrderDate = Unspecified;
        db.Entry(order).Property(e => e.OrderDate).IsModified = false;
        order.Status = "shipped";

        db.SaveChanges();

        using var read = SingleEntityDbContext.Create(collection);
        var stored = read.Entities.Single();
        Assert.Equal("shipped", stored.Status);
        Assert.Equal(Utc, stored.OrderDate);
    }

    [Fact]
    public void Nullable_null_is_accepted_and_non_utc_value_is_rejected()
    {
        var collection = Database.CreateCollection<Order>();
        using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Entities.Add(new Order {OrderDate = Utc, ShippedDate = null});
            db.SaveChanges();
        }

        using var bad = SingleEntityDbContext.Create(collection);
        bad.Entities.Add(new Order {OrderDate = Utc, ShippedDate = Unspecified});
        AssertRejected(() => bad.SaveChanges());
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Utc)]
    public void Default_MinValue_and_MaxValue_are_accepted(DateTimeKind kind)
    {
        var collection = Database.CreateCollection<Order>();
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new Order {OrderDate = default});
        db.Entities.Add(new Order {OrderDate = DateTime.SpecifyKind(DateTime.MinValue, kind)});
        db.Entities.Add(new Order {OrderDate = DateTime.SpecifyKind(DateTime.MaxValue, kind)});

        db.SaveChanges();
    }

    [Fact]
    public void Opt_out_restores_conversion_through_the_host_time_zone()
    {
        var collection = Database.CreateCollection<Order>();
        using (var db = SingleEntityDbContext.Create(collection, optionsBuilderAction: AllowNonUtc(collection)))
        {
            db.Entities.Add(new Order {OrderDate = Unspecified});
            db.Entities.Add(new Order {OrderDate = Local});
            db.SaveChanges();
        }

        var stored = collection.Find(FilterDefinition<Order>.Empty).ToList().Select(o => o.OrderDate).ToList();
        Assert.Contains(Unspecified.ToUniversalTime(), stored);
        Assert.Contains(Local.ToUniversalTime(), stored);
    }

    [Fact]
    public void A_context_with_the_opt_out_and_one_without_behave_independently()
    {
        var collection = Database.CreateCollection<Order>();
        using var lenient = SingleEntityDbContext.Create(collection, optionsBuilderAction: AllowNonUtc(collection));
        using var strict = SingleEntityDbContext.Create(collection);

        lenient.Entities.Add(new Order {OrderDate = Unspecified});
        lenient.SaveChanges();

        strict.Entities.Add(new Order {OrderDate = Unspecified});
        AssertRejected(() => strict.SaveChanges());
    }
}
```

If `BaseIdEntity` is not accessible or has a different shape, copy the pattern from `DateAndTimeSerializationTests.cs` (`class DateTimeEntity : BaseIdEntity`). If the repo's tests use `Assert.Fail` unavailable in this xUnit version, use `throw new Xunit.Sdk.XunitException(...)`.

- [ ] **Step 3: Run to verify they fail**

Run: `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF10" && env -u MONGODB_URI -u ATLAS_URI dotnet test tests/MongoDB.EntityFrameworkCore.UnitTests -c "Debug EF10" --no-build --filter "FullyQualifiedName~BsonSerializerFactoryDateTimeTests"`
Expected: FAIL (default factory returns the driver serializer). Functional: `--filter "FullyQualifiedName~NonUtcDateTimeTests"` FAIL for the rejection tests.

- [ ] **Step 4: Implement the singleton options**

`src/MongoDB.EntityFrameworkCore/Infrastructure/MongoSingletonOptions.cs` (license header; EF's `ISingletonOptions` is how a singleton service reads an option that is part of the service-provider key):

```csharp
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.Infrastructure;

internal interface IMongoSingletonOptions : ISingletonOptions
{
    bool AllowNonUtcDateTimes { get; }
}

internal sealed class MongoSingletonOptions : IMongoSingletonOptions
{
    public bool AllowNonUtcDateTimes { get; private set; }

    public void Initialize(IDbContextOptions options)
        => AllowNonUtcDateTimes = options.FindExtension<MongoOptionsExtension>()?.AllowNonUtcDateTimes ?? false;

    public void Validate(IDbContextOptions options)
    {
        var allow = options.FindExtension<MongoOptionsExtension>()?.AllowNonUtcDateTimes ?? false;
        if (allow != AllowNonUtcDateTimes)
        {
            throw new InvalidOperationException(
                "A call to 'UseMongoDB' changed AllowNonUtcDateTimes, but the internal service provider is cached and shared, "
                + "so the change cannot take effect. Configure it the same way for every context that shares the service provider.");
        }
    }
}
```

In `MongoServiceCollectionExtensions.cs`, replace `.TryAddSingleton(new BsonSerializerFactory())` with:

```csharp
                    .TryAddSingleton<IMongoSingletonOptions, MongoSingletonOptions>()
                    .TryAddSingleton<BsonSerializerFactory>(p =>
                    {
                        var options = p.GetRequiredService<IMongoSingletonOptions>();
                        return new BsonSerializerFactory(() => options.AllowNonUtcDateTimes);
                    })
```

`ServiceCollectionMap.TryAddSingleton<TService>(Func<IServiceProvider, TService>)` exists, so this compiles as written. `IMongoSingletonOptions` is initialized by EF's `ISingletonOptionsInitializer` when the service provider is built, and the factory reads the flag lazily on each call, so there is no ordering concern.

- [ ] **Step 5: Implement selection in the factory**

Replace `GetDateTimeSerializer` in `BsonSerializerFactory.cs`:

```csharp
    private DateTimeSerializer GetDriverDateTimeSerializer(IReadOnlyProperty? property)
        => property?.GetDateTimeKind() switch
        {
            DateTimeKind.Local => DateTimeSerializer.LocalInstance,
            DateTimeKind.Utc => DateTimeSerializer.UtcInstance,
            _ => DateTimeSerializer.Instance
        };

    private IBsonSerializer GetDateTimeSerializer(IReadOnlyProperty? property)
    {
        var driverSerializer = GetDriverDateTimeSerializer(property);
        if (_allowNonUtcDateTimes())
        {
            return driverSerializer;
        }

        var propertyName = property == null ? null : $"{property.DeclaringType.DisplayName()}.{property.Name}";
        return new UtcDateTimeSerializer(
            driverSerializer, allowLocal: property?.GetDateTimeKind() == DateTimeKind.Local, propertyName);
    }
```

The `_ when type == typeof(DateTime) => GetDateTimeSerializer(property)` arm now returns `IBsonSerializer`; the switch's other arms already return `IBsonSerializer`. Also change the `GetNullableSerializer(Type elementType, IReadOnlyProperty? property)` path unchanged — it passes the property so a nullable `DateTime?` gets the property's name and kind.

- [ ] **Step 6: Run the new tests**

Run: `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF10" && env -u MONGODB_URI -u ATLAS_URI dotnet test tests/MongoDB.EntityFrameworkCore.UnitTests -c "Debug EF10" --no-build --filter "FullyQualifiedName~BsonSerializerFactoryDateTimeTests"` then the functional filter `NonUtcDateTimeTests`.
Expected: PASS. If `Opt_out_restores_conversion...` fails because the cached options do not carry the opt-out, confirm the `UseMongoDB(...)` inside `optionsBuilderAction` runs in `OnConfiguring` and that the flag is in `ShouldUseSameServiceProvider` (Task 1).

- [ ] **Step 7: Prove the guard discriminates, by mutation**

Temporarily change `Validate` in `UtcDateTimeSerializer` to `return;` at the top, rebuild, run `NonUtcDateTimeTests` and `UtcDateTimeSerializerTests`. Expected: the rejection tests FAIL (insert/update/mutation set). Then temporarily make `GetDateTimeSerializer` always return `driverSerializer`, rerun: the same functional tests FAIL. Revert both changes (`git diff` must show neither) before committing. Record in the task report which tests failed under each mutation.

- [ ] **Step 8: Commit**

```bash
git add src/MongoDB.EntityFrameworkCore/Infrastructure/MongoSingletonOptions.cs src/MongoDB.EntityFrameworkCore/Extensions/MongoServiceCollectionExtensions.cs src/MongoDB.EntityFrameworkCore/Serializers/BsonSerializerFactory.cs tests/MongoDB.EntityFrameworkCore.UnitTests/Serializers/BsonSerializerFactoryDateTimeTests.cs tests/MongoDB.EntityFrameworkCore.FunctionalTests/Serialization/NonUtcDateTimeTests.cs
git commit -m "EF-491: Reject non-Utc DateTime values unless AllowNonUtcDateTimes is set"
```

---

### Task 5: Queries, `ExecuteUpdate`, owned types, collections, Local exemption

**Files:**
- Test: `tests/MongoDB.EntityFrameworkCore.FunctionalTests/Serialization/NonUtcDateTimeQueryTests.cs` (new)
- Modify (only if a test reveals a gap): `src/MongoDB.EntityFrameworkCore/...` at the call site the failing test points at.

**Interfaces:**
- Consumes: everything from Tasks 1–4.
- Produces: functional coverage of every in-scope path; fixes for any path that bypasses the factory.

- [ ] **Step 1: Write the tests**

Same helpers as Task 4 (`AssertRejected`, `Unspecified`/`Local`/`Utc`, `AllowNonUtc`) — copy them into the new class, or extract a small internal `NonUtcDateTimeTestHelpers` static class in `FunctionalTests/Serialization/` used by both files (preferred; update Task 4's file in the same commit). Entities and tests:

```csharp
    private class Order : BaseIdEntity
    {
        public DateTime OrderDate { get; set; }
        public DateTime? ShippedDate { get; set; }
        public List<DateTime> Reminders { get; set; } = [];
        public DateTime[] Milestones { get; set; } = [];
        public Shipment Shipment { get; set; } = null!;
        public List<Line> Lines { get; set; } = [];
    }

    [Owned] private class Shipment { public DateTime Dispatched { get; set; } }
    [Owned] private class Line { public DateTime Packed { get; set; } }
```

(Use `modelBuilder.Entity<Order>(b => { b.OwnsOne(o => o.Shipment); b.OwnsMany(o => o.Lines); })` through `SingleEntityDbContext.Create`'s `modelBuilderAction` if `[Owned]` attributes are not the repo's pattern in neighbouring tests.)

Tests (each a `[Fact]`, using `SingleEntityDbContext.Create(collection, ...)` and a seeded Utc order unless stated):

1. `Where_constant_non_utc_throws`: `db.Entities.Where(o => o.OrderDate == new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified)).ToList()` inside `AssertRejected`; `Where_constant_utc_matches`: same with `Utc` returns the seeded order.
2. `Where_parameter_non_utc_throws` / `..._local_throws`: capture `var when = Unspecified;` and `Where(o => o.OrderDate > when)`.
3. `Where_nullable_parameter_non_utc_throws`: `DateTime? when = Unspecified; Where(o => o.ShippedDate == when)`.
4. `Where_Contains_list_of_non_utc_throws`: `var dates = new List<DateTime> {Utc, Unspecified}; Where(o => dates.Contains(o.OrderDate))`. If this does **not** throw, the driver serializes the list elements itself; record that in the test as `Assert.Throws` replaced by a documented gap comment and add it to the BREAKING-CHANGES known-gap note (Task 7). Do not silently drop the test.
5. `Where_async_non_utc_throws`: `await db.Entities.Where(...).ToListAsync()` rejected.
6. `ExecuteUpdate_setter_non_utc_throws`: `db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.OrderDate, Unspecified))` (guard with `#if !EF8` the way `ExecuteUpdateTests` does — copy its guard) — `AssertRejected`; and the Utc value works; and a **self-referencing** setter (`o => o.OrderDate.AddDays(1)`) still works for stored Utc values.
7. `Owned_entity_and_owned_collection_non_utc_throw`: add an order whose `Shipment.Dispatched` is `Unspecified` → rejected; whose `Lines[1].Packed` is `Local` → rejected; all-Utc works and round-trips.
8. `DateTime_collection_and_array_elements_non_utc_throw`: `Reminders = [Utc, Unspecified]` rejected; `Milestones = [Utc, Local]` rejected; all-Utc round-trips.
9. `Local_kind_property_accepts_local_and_rejects_unspecified`: model `Property(o => o.OrderDate).HasDateTimeKind(DateTimeKind.Local)`; insert `Local` OK (read back equals `Local.ToUniversalTime()` as UTC instant); insert `Unspecified` rejected.
10. `BsonDateTimeOptions_local_attribute_accepts_local`: entity with `[BsonDateTimeOptions(Kind = DateTimeKind.Local)] public DateTime When` — `Local` accepted.
11. `DateTime_with_value_converter_to_DateTime_is_validated`: `HasConversion(v => v.AddDays(1), v => v.AddDays(-1))` on a `DateTime` property; a converter output with `Unspecified` kind (`v => DateTime.SpecifyKind(v, DateTimeKind.Unspecified)`) is rejected, a `Utc`-producing converter works.

- [ ] **Step 2: Run**

Run: `env -u MONGODB_URI -u ATLAS_URI dotnet test tests/MongoDB.EntityFrameworkCore.FunctionalTests -c "Debug EF10" --no-build --filter "FullyQualifiedName~NonUtcDateTime"` after a build.
Expected: PASS. Any failure means a path serializes `DateTime` without the factory; fix it at the cause:
- A query path that creates serializers statically: route it through `_bsonSerializerFactory` (the visitors already have it).
- A converter path (`CreateValueConverterSerializer` calls `CreateTypeSerializer(converter.ProviderClrType)` **without** the property): pass the property through (`CreateTypeSerializer(converter.ProviderClrType, property)`), so a converter's `DateTime` provider type is named in the message.
- If the driver wraps the exception so the message is unreachable even through `InnerException`, make the failing path catch nothing; instead validate at the earliest EF-owned point (`SerializeConstant`, the translating visitor's constant handling) and add a test for it.

- [ ] **Step 3: Prove discrimination by mutation**

Mutate (a) `GetDateTimeSerializer` to return the driver serializer for `property == null` (collection elements) and confirm test 8 fails; (b) `EntitySerializer.TryGetMemberSerializationInfo` back to `BsonSerializerFactory.NonValidating.GetPropertySerializationInfo(property)` and confirm tests 1–3 fail; (c) `SerializeConstant` to `NonValidating` and confirm test 6 fails. Revert all.

- [ ] **Step 4: Commit**

```bash
git add -u src tests
git add tests/MongoDB.EntityFrameworkCore.FunctionalTests/Serialization
git commit -m "EF-491: Cover non-Utc DateTime handling in queries, ExecuteUpdate and nested values"
```

---

### Task 6: Triage the rest of the suites

**Files:**
- Modify: existing tests whose `DateTime` values are `Unspecified` or `Local` without a `Local`-kind property.
- Modify (decision step below): `tests/MongoDB.EntityFrameworkCore.SpecificationTests/Utilities/MongoTestStore.cs:42`
- Modify: `docs/superpowers/specs/2026-12-04-utc-only-datetime-design.md` (record the outcome)

**Interfaces:**
- Consumes: Tasks 1–5.
- Produces: all four test projects green on EF8, EF9, EF10, EF11.

- [ ] **Step 1: Run every suite and collect failures**

Run (EF10 first): `env -u MONGODB_URI -u ATLAS_URI dotnet test MongoDB.EFCoreProvider.sln -c "Debug EF10" --no-build 2>&1 | tee .scratch/ef491-ef10-run1.log`
(Use a unique subdir under `.scratch/` such as `.scratch/ef491/` if more than one agent is running.) Classify each failure positively, never by assumption: a failure caused by this change contains `AllowNonUtcDateTimes` in its message. List them by project and class.

- [ ] **Step 2: Fix the tests you own**

For FunctionalTests/UnitTests failures whose literal is `Unspecified`/`Local` (for example `DateTime.Now`, `new DateTime(y, m, d)`): change the value to `DateTimeKind.Utc` (`DateTime.UtcNow`, `new DateTime(..., DateTimeKind.Utc)`), or, where the test is about local-time behaviour, give the property `HasDateTimeKind(DateTimeKind.Local)`. Do not edit assertions about the stored instant.

- [ ] **Step 3: Decide for the inherited EF Core spec tests**

The Northwind seed already forces `DateTimeKind.Utc` (`NorthwindQueryMongoFixture.cs:89`), but EF Core's inherited test bodies use `new DateTime(1998, 1, 1)` literals (`Unspecified`) that this repo cannot edit. If every `SpecificationTests` failure from Step 1 is an inherited test body failing with the new message, opt the spec test store out in one place and comment why:

```csharp
    public override DbContextOptionsBuilder AddProviderOptions(DbContextOptionsBuilder builder)
        // EF Core's inherited specification tests use DateTime literals with Kind=Unspecified, which we cannot edit; the
        // provider's Utc-only check is covered by FunctionalTests/Serialization/NonUtcDateTime*Tests.
        => builder.UseMongoDB(TestServer.Client, Name, o => o.AllowNonUtcDateTimes());
```

If instead any failure is in a test the repo owns (an override with its own literal), fix the literal to `DateTimeKind.Utc` rather than opting out for it. If a mix exists, still opt the store out but fix the owned literals. After the change, `Where_Join_Exists`/`Where_Join_Exists_Inequality` literals in `NorthwindMiscellaneousQueryMongoTest.cs` (lines 1433–1449) are changed to `new DateTime(2008, 10, 24, 0, 0, 0, DateTimeKind.Utc)` so their (currently unreached) MQL baselines would not depend on the host zone.

Record the outcome in the spec's "Specification tests" paragraph: the spec fixture opts out because of inherited `Unspecified` literals, and the two owned overrides use `Utc` (this refines the spec, which assumed baselining with `// Fails`).

- [ ] **Step 4: Re-run all suites on all four versions**

Invoke the `/test-all` skill (or run per version: `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF8|EF9|EF10"` then `dotnet test ... --no-build`, and for EF11 build then run the `SpecificationTests` `.exe` per `AGENTS.md`). Expected: no new failures versus a clean `upstream/main` baseline. If any failure exists on `upstream/main` too (check with `git stash`-free means: run the same filter on a fresh checkout of `dfc4aff5` in a **temp dir outside the repo** only if the user approves — otherwise report them as pre-existing candidates, not as fixed).

- [ ] **Step 5: Commit**

```bash
git add -u tests docs
git commit -m "EF-491: Use Utc DateTime values in existing tests and opt the inherited spec tests out"
```

---

### Task 7: Breaking-change entry and final verification

**Files:**
- Modify: `BREAKING-CHANGES.md` (new entry first, directly after the intro paragraphs, above the `byte[]` row version entry)

**Interfaces:**
- Consumes: Tasks 1–6.
- Produces: the user-facing documentation and the final verification evidence.

- [ ] **Step 1: Write the entry** (match the existing `#### Old behavior` / `#### New behavior` / `#### Why` / `#### Mitigations` shape)

```markdown
### `DateTime` values must have `Kind=Utc`; `Unspecified` and `Local` throw unless `AllowNonUtcDateTimes()` is set

#### Old behavior

A `DateTime` with `Kind=Unspecified` or `Kind=Local` was converted to UTC with `DateTime.ToUniversalTime()` when stored, and when used as a query constant or parameter. `Unspecified` was treated as the host machine's local time zone, so the stored instant depended on the time zone of the machine running the application. Values were read back with `Kind=Utc`, so on a non-UTC host an `Unspecified` value did not round-trip: with a host in `Europe/London` on 24 Oct 2008 (BST, UTC+1), `new DateTime(2008, 10, 24)` was stored as `2008-10-23T23:00:00Z` and read back as `2008-10-23 23:00:00`.

#### New behavior

The provider throws `InvalidOperationException` when it would convert a `DateTime` with `Kind=Unspecified` or `Kind=Local` to BSON. The message names the property (where there is one) and the kind, and points at the opt-out. This applies to inserts and updates (including owned entities and collections or arrays of `DateTime`), to query constants and parameters, and to `ExecuteUpdate` setter values.

- A property configured with `HasDateTimeKind(DateTimeKind.Local)` (or `[BsonDateTimeOptions(Kind = DateTimeKind.Local)]`) keeps accepting `Local` values. `Unspecified` is still rejected for it.
- `DateTime.MinValue` and `DateTime.MaxValue` (and so `default(DateTime)`) are accepted whatever their kind.
- Reading is unchanged.
- Not covered: `DateTime` values inside a `Dictionary<string, DateTime>`, which the driver serializes itself.

#### Why

A BSON date is an absolute UTC instant. A value whose kind is not `Utc` is ambiguous, and converting it with the host's time zone made stored data and query results depend on where the application ran. Npgsql takes the same position for `timestamp with time zone`.

#### Mitigations

Use `DateTime.UtcNow`, `DateTime.SpecifyKind(value, DateTimeKind.Utc)` or `value.ToUniversalTime()`. To keep the old behaviour, including conversion through the host's local time zone:

```csharp
// Before: depended on the host time zone
order.OrderDate = new DateTime(2008, 10, 24);

// After: explicit
order.OrderDate = new DateTime(2008, 10, 24, 0, 0, 0, DateTimeKind.Utc);

// Or restore the previous conversion for a context
optionsBuilder.UseMongoDB(connectionString, databaseName, o => o.AllowNonUtcDateTimes());
```
```

If Task 5 test 4 found that a `Contains` over a list of `DateTime` is not validated, add that to the "Not covered" bullet.

- [ ] **Step 2: Full-suite verification on all four EF versions**

Run `/test-all`. Evidence required in the report: per-version counts for UnitTests, FunctionalTests, SpecificationTests; the exact command output lines; any failure listed by name and classified (this change vs pre-existing). EF11 `SpecificationTests` via the `.exe`.

- [ ] **Step 3: Re-run the mutation proofs from Tasks 4 and 5 against the final tree** (one mutation each, revert, confirm `git diff` is empty afterwards).

- [ ] **Step 4: Final review**

Run `git diff upstream/main --stat` and confirm: the public-surface additions match the Global Constraints exactly (check with `dotnet build` and a grep for new `public` members), no BOM was lost (`git diff` shows no first-line change in files that started with a BOM), `.scratch/` is untracked and not committed.

- [ ] **Step 5: Commit**

```bash
git add BREAKING-CHANGES.md
git commit -m "EF-491: Document the Utc-only DateTime breaking change"
```

Do not push and do not open a PR without being asked.
