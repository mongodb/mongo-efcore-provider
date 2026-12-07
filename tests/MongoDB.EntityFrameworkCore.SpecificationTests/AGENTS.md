---
area: Spec conformance & test infrastructure
scope: ["tests/MongoDB.EntityFrameworkCore.SpecificationTests/**", "tests/MongoDB.EntityFrameworkCore.FunctionalTests/Utilities/**", "tests/MongoDB.EntityFrameworkCore.FunctionalTests/Usings.cs"]
reviewer-agent: spec-conformance-reviewer
adjacent-areas: [all areas — every test mirrors src/ structure]
---

# Spec conformance & test infra — AGENTS.md

EF Core's provider-conformance suite plus shared functional-test infrastructure (`FunctionalTests/Utilities/`:
`TestServer`, `TemporaryDatabaseFixture(Base)`, `TestDatabaseNamer`, `DatabaseCleaner`, `NativeModeAssert`;
`TestMqlLoggerFactory` is in `SpecificationTests/Utilities/`). Per-area test folders belong to the matching `src/`
area. Connection and encryption env vars: see root `AGENTS.md`.

## Conventions

- **Test infrastructure is duplicated**: `SpecificationTests` no longer references `FunctionalTests`; each project
  carries its own copy of the server bootstrap and database namer (`TestServer`, `TestContainersTestServer`,
  `ExternalDatabaseTestServer`, `TestDatabaseNamer`, …) — keep the copies in sync when changing one.
- **Specification tests** inherit upstream `*TestBase<TFixture>`/`*FixtureBase<TModelCustomizer>` (package
  `Microsoft.EntityFrameworkCore.Specification.Tests`, matched to `Versions.props`); fixtures are
  `*MongoFixture<T>`, tests `*MongoTest`. Override the test method and assert MQL with `AssertMql(...)`; don't
  re-implement the upstream body. Permanently unsupported → `Skip` with a reason, never a silent return.
- **Known-failing spec tests** carry `// Fails:` (durable gap with a ticket). `// Failed:` is a legacy transitional
  marker; don't add new ones.
- **EF-version `#if`s**: upstream renamed `IModelCustomizer` → `ITestModelCustomizer` and `Seed()` → `SeedAsync()`
  between EF8 and EF9+. CI runs all three versions; use `/test-all` locally.
- **Isolation**: `TemporaryDatabaseFixtureBase.InitializeAsync()` takes a unique name from
  `TestDatabaseNamer.GetUniqueDatabaseName()` (assembly- and EF-version-specific prefix such as
  `EF10-FunctionalTest-` / `EF10-SpecTest-`; startup cleanup only drops its own assembly's prefix); collection
  names come from `[CallerMemberName]`. Never use fixed names. `DisposeAsync` is a no-op; stale `Test*` databases are removed only by manually running
  `DatabaseCleaner.CleanDatabase`.
- **Never make the Specification tests parallel** (`SpecificationTests/Usings.cs`, xUnit v2, disables it; tests share
  global MongoDB state). `FunctionalTests` (xUnit v3) does not disable it and relies on unique per-fixture
  databases. On MongoDB 5.0/6.0 CI runs the test projects, and their collections, one at a time
  (`evergreen/run-tests.sh`), because overlapping writes cause `Unable to read from a snapshot due to pending
  collection catalog changes` (code 246); don't run the projects concurrently against such a server. Heavy fixtures
  use `[CollectionDefinition]` + `[XUnitCollection]`; encryption and compatibility tests get their own collections.
- The container server is cached per test process (random port). `ATLAS_URI="Disabled"` skips Atlas tests.
- With `MONGODB_EF_QUERY_PROVIDER` unset the suites run under `DriverLinq`, the product default; the spec MQL baselines
  are therefore driver-shaped. A test the driver's LINQ provider cannot run asserts that failure under
  `MongoSpecTestHelpers.IsDriverLinq` and keeps its native expectation for the native modes. Running a spec suite under
  `Native` or `NativeOnly` needs `MONGODB_EF_SKIP_MQL_ASSERTIONS=1` (the differential runner sets it), because the
  baselines no longer match the native pipelines.
- `MONGODB_EF_QUERY_PROVIDER=Native|NativeOnly|DriverLinq` (case-insensitive) sets the query provider for every spec and
  functional context (`TestQueryProvider`, the single resolver); `NativeOnly` makes any fallback throw.
  `MONGODB_EF_NATIVE_ONLY=1` is an alias for `NativeOnly`. An unrecognised value, or the alias combined with a
  different `MONGODB_EF_QUERY_PROVIDER`, throws at startup. MQL shape alone does not prove a query went native.
- MQL assertions are field-order-sensitive; a new translator branch often needs baselines updated across many tests.
- After a `Mongo:*` annotation change, regenerate design-time compiled-model output under
  `FunctionalTests/Design/Generated/EF{8,9,10}/`. `Encryption/` is gated on `CRYPT_SHARED_LIB_PATH` (tests skip silently, with
  a run warning, when unset; enable via `eval "$(tests/tools/fetch-crypt-shared.sh)"`, see `CONTRIBUTING.md`); `Compatibility/`
  round-trips stored data across provider versions.

## Regenerating MQL baselines

```bash
EF_TEST_REWRITE_BASELINES=1 dotnet test tests/MongoDB.EntityFrameworkCore.SpecificationTests/MongoDB.EntityFrameworkCore.SpecificationTests.csproj \
  -c "Debug EF10" --no-build --filter "FullyQualifiedName~<Class>.<Method>"
```

When an `AssertMql` fails with the var set, `TestMqlLoggerFactory.AssertBaseline` rewrites that override in place
from captured MQL. **The test still reports failed** (the signal a rewrite happened); rebuild and rerun without the
var to confirm green.

- `AssertMql` runs after `await base.Test(...)`, so data/behavior failures never reach the rewriter — but it will
  record MQL for a test whose only remaining failure is the baseline, including a partial pipeline before an
  expected throw.
- Always scope with a tight `--filter`, then `git diff` and rebuild before trusting it: it can corrupt files or
  mis-place output, truncates at 9 statements, and needs to resolve source file+line from the stack trace.

## Test folder mirror

Test folders mirror `src/` (`UnitTests/`, `FunctionalTests/`, `SpecificationTests/`). Exceptions: `Storage/` functional tests also use `Update/`; `Serializers/` and `ChangeTracking/` use `Mapping/`/`Serialization/`; `Extensions/` and `Infrastructure/` use `Design/`; `ValueGeneration/` convention coverage is in `SpecificationTests/Metadata/Conventions/`.

## Native/driver differential runner

`tests/tools/native-parity-diff.sh <EF8|EF9|EF10> <outdir> [--gate]` runs the SpecificationTests and FunctionalTests projects twice (4 parallel `dotnet test` processes, each with its own Atlas-local container): once with `MONGODB_EF_QUERY_PROVIDER=DriverLinq`, once with `NativeOnly`; then `native-parity-diff.py` compares the TRX files. It needs a prior `Debug <ver>` build (`--no-build`) and unsets `MONGODB_URI`/`ATLAS_URI`/`MONGODB_EF_NATIVE_ONLY`.

- On Windows run it from **Git Bash**, not PowerShell: there `bash` resolves to WSL, which can't see the Windows `dotnet`/Docker. Python is the first of `python3`, `python`, `py` (override with `PYTHON=<cmd>`).
- Exits nonzero on a missing TRX, a test missing from one mode, or an unexpected outcome; `--gate` (or `NATIVE_PARITY_FAIL_ON_REGRESS=1`) also fails on any regress entry.
- Outputs `<outdir>/<ver>-<project>-regress.txt` (passes under DriverLinq, fails under NativeOnly: the native parity gaps) and `-improve.txt` (the reverse), with the first 400 characters of each failure message.
- It exports `MONGODB_EF_SKIP_MQL_ASSERTIONS=1` (`AssertBaseline` returns early; MQL legitimately differs between paths) and `MONGODB_EF_DIFFERENTIAL=1` (`IsNativeOnly` is false in both runs and `AssertRefusal*` accepts either exception type). Tests whose `IsNativeOnly` branches diverge in outcome are therefore NOT masked and show as regress/improve entries.
