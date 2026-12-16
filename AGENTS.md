# AGENTS.md — MongoDB EF Core Provider

The MongoDB database provider for [Entity Framework Core](https://github.com/dotnet/efcore), built on the official
[MongoDB C# driver](https://github.com/mongodb/mongo-csharp-driver).

## Tech stack & layout

- **Multi-EF-version targeting via build *configurations*, not target frameworks:** `Debug|Release EF8`, `EF9`,
  `EF10`, `EF11` (EF8/EF9 build `net8.0`, EF10 `net10.0`, EF11 `net11.0`), selected by the `EF8`/`EF9`/`EF10`/`EF11`
  define constant (see the `.csproj`). EF and driver versions are pinned in `Versions.props`; `DRIVER_VERSION` overrides the driver.
- `src/` is `<Nullable>enable</Nullable>`. `EF1001` is suppressed: the provider intentionally uses EF internals.
- xUnit with **plain `Assert.*`** (no FluentAssertions). `UnitTests` and `FunctionalTests` use xUnit v3
  (`xunit.v3`); `SpecificationTests` uses xUnit v2 for EF8-EF10 and xUnit v3 for EF11 (`#if EF11`; EF11's Specification.Tests package is built on xUnit v3). `SpecificationTests` disables test parallelization
  (`Usings.cs`); `FunctionalTests` does not and relies on a unique database per fixture. CI runs the projects,
  and on MongoDB 5.0/6.0 the test collections, one at a time — see Testing.
- `tests/…UnitTests` (no database), `…FunctionalTests` (real MongoDB), `…SpecificationTests` (EF Core's conformance suite).

## Editing

- **Preserve file BOMs.** Annotate new `src/` types for nullability.
- **Warnings fail the build** in every project and configuration (`TreatWarningsAsErrors` in the root `Directory.Build.props`).
  `CS1591` (missing XML comment) and the NuGet audit warnings `NU1901`-`NU1904` are exempt.
  `CS0618` (obsolete API) is also exempt when `DRIVER_VERSION` overrides the pinned driver. Fix a new warning rather than
  suppressing it; add a `NoWarn` only with a comment saying why.
- Version-conditional code uses `#if EF8 || EF9` (legacy), `#if !EF8` (EF9+) and `#if EF10 || EF11` (EF10+); see
  `Storage/MongoTypeMappingSource.cs`, `Query/QueryingEnumerable.cs`.

## Commands

```bash
# Build / test one EF version (replace EF10 with EF8, EF9 or EF11)
dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF10"
dotnet test  MongoDB.EFCoreProvider.sln -c "Debug EF10" --no-build
dotnet test  MongoDB.EFCoreProvider.sln -c "Debug EF10" --no-build --filter "FullyQualifiedName~ClassName"
```

For all four EF versions in both query providers, run `./test-all.sh` (or `test-all.cmd`), or invoke the `/test-all` skill,
which just runs it. Parallelism is chosen from the memory Docker reports, counted in Atlas containers (`--parallel N`
overrides); it pulls the latest Atlas Local image first (`--no-pull` skips). EF11 needs the .NET 11 SDK.

**EF11 `SpecificationTests` run through their own executable, not `dotnet test`.** They use xUnit v3 4.x (EF11's Specification.Tests package requires it), which only supports Microsoft.Testing.Platform, and `dotnet test` on SDK 10+ rejects that unless the repo opts in via `global.json` (which would break the xUnit v2 projects on EF8-EF10). Build with `dotnet build MongoDB.EFCoreProvider.sln -c "Debug EF11"`, then run `tests/MongoDB.EntityFrameworkCore.SpecificationTests/bin/Debug EF11/net11.0/MongoDB.EntityFrameworkCore.SpecificationTests.exe` (accepts `-class`, `-method`, `-noColor`). A whole-solution `dotnet test -c "Debug EF11"` therefore reports an error for that one project.

## Testing

**Recommended: run with both `MONGODB_URI` and `ATLAS_URI` unset.** `TestServer` then has TestContainers boot a
`mongodb/mongodb-atlas-local` container per `dotnet test` process, so Atlas-gated tests (vector search) really run
and parallel runs/agents don't collide. Needs Docker and a one-time ~2 GB image pull.

Connection resolution (`FunctionalTests/Utilities/TestServer.cs`): default server from `MONGODB_URI` (else a
container); Atlas server (`IsAtlas`) from `ATLAS_URI` (else a container; Atlas tests run unless `ATLAS_URI` is
`"Disabled"`). A plain `mongod`/replica set can't run Atlas Search.

**Concurrency.** Each test relies on a uniquely-named database/collection and fixtures share global MongoDB
state. `SpecificationTests` runs serially within its process; `FunctionalTests` may run test collections in
parallel. Across *separate* processes the per-process containers keep runs isolated.

**MongoDB 5.0/6.0 snapshot errors.** On those servers overlapping writes intermittently fail with `Unable to
read from a snapshot due to pending collection catalog changes` (server code 246); 7.0+ is unaffected. So
`evergreen/run-tests.sh` runs each test project in turn with sequential test collections
(`-- xUnit.ParallelizeTestCollections=false`) when `MONGODB_VERSION` is `5.0` or `6.0`, and runs the solution
as usual otherwise. Don't run the test projects concurrently against a 5.0/6.0 server.

Each test gets a unique database via `TestDatabaseNamer.GetUniqueDatabaseName()`. Each test assembly has its
own copy with a distinct prefix that includes the EF version (`EF<n>-FunctionalTest-`, `EF<n>-SpecTest-`), so
concurrent processes never collide and the startup cleanup (which drops databases by prefix) never drops
another assembly's live databases. `[ModuleInitializer]` in `FunctionalTests/ModuleInitialization.cs`
registers BSON serializers at load.

A `[Theory]` variant needs its own collection: pass the variant values to `CreateCollection<T>(values: [...])` (or a
helper that does), because the default name is the test method's and is shared by every variant. When a behavior is
claimed to hold across an option (e.g. every `AutoTransactionBehavior`), parameterise the whole family of sibling tests
over it (sync, async, retry, escape hatch) through one shared helper, not just the first test.

| Feature area | Required env vars |
|---|---|
| CSFLE / Queryable Encryption | `CRYPT_SHARED_LIB_PATH` (unset ⇒ those tests skip silently) |
| MongoDB connection | `MONGODB_URI` or `ATLAS_URI` (otherwise Docker auto-spins) |
| Driver-version override | `DRIVER_VERSION` |

See `tests/MongoDB.EntityFrameworkCore.SpecificationTests/AGENTS.md` for baseline regeneration,
`MONGODB_EF_QUERY_PROVIDER` (query provider for all test suites; `MONGODB_EF_NATIVE_ONLY=1` is an alias for `NativeOnly`)
and fixture patterns.

## Versioning & breaking changes

The major version tracks the EF Core major, so **this project does not follow strict semver**: breaking changes
can land in minor releases. `BREAKING-CHANGES.md` is the running log.

Breaks are measured **against the latest released version of the assembly** (latest published NuGet package),
**not** `main`; an API added and changed within the unreleased cycle is not a break. Judge released behavior from
the tag, never inferred from the branch.

Releases are tagged `v<major>.<minor>.<patch>` (optionally `-preview.N`); `v8.*`/`v9.*`/`v10.*` ship in parallel.
Find the baseline via the GitHub release list, **not** local `git tag` (frequently stale):

```bash
gh release list --limit 1 --json tagName,isLatest        # absolute latest
gh release list --limit 100 --json tagName               # highest non-preview v<major>.* = that line's baseline
git show <tag>:<path>                                    # diff the file at that tag against the working tree
```

**Is a break:** public API signature/default/visibility changes; annotation-key changes (`Mongo:` prefix —
they affect stored compiled models and design-time output); behavior changes affecting persisted document
shape (element name, BSON representation, discriminator field, Guid representation);
`IMongoClientWrapper`/`IMongoDatabaseCreator`/`IMongoTransactionManager` interface changes (observable public
surface, even though users are warned not to implement these); default-value changes for
`AutoTransactionBehavior`, conventions, or `BsonRepresentation` handling.

**Is not a break:**

- Anything `internal`, regardless of `InternalsVisibleTo` (which exists only for the test assemblies).
- The exception type thrown for an **unsupported** feature (a not-yet-implemented operator, an unsupported
  mapping, a guard rejecting something the provider doesn't support). Only the exception type of a *supported*
  operation is contract.
- **Which internal path a supported LINQ query takes** (native MQL translator vs. driver-LINQ) and **the exact
  MQL emitted**. The **default** is the driver-LINQ path (`MongoQueryProvider.DriverLinq`), which is what released
  versions run, so it is not a break; the native translator is opt-in (`UseQueryProvider(MongoQueryProvider.Native)`).
  Making the native translator the default would be a **major** change to a significant default and needs its own
  assessment against the latest release.

## Async conventions

Follows EF Core's pattern, not the driver's: **no enforced sync/async pairing**. Async surfaces exist where EF Core
defines them (`*Async`) and where the underlying driver call is async. Library code uses `ConfigureAwait(false)`.
New async methods must take a `CancellationToken` and pass it to driver calls unsubstituted.

## Commit & PR conventions

- The first commit message and the PR title start with a JIRA number: `EF-1234: Description`.
- The branch name usually matches: `EF-1234`.

## Reviewers

Each area folder has an `AGENTS.md` (auto-loaded in that subtree) and a read-only reviewer sub-agent in
`.claude/agents`; see `docs/agents-architecture.md`.

**Feature reviewers** span several directories and are keyed by file globs rather than an `AGENTS.md`:
`vector-search-reviewer` (`VectorIndex*`, `BinaryVector*`, `VectorSearch*`) and `encryption-reviewer`
(`CryptProvider.cs`, `QueryableEncryption*`).

**Cross-cutting reviewers** apply one lens across the whole diff and run on **every** invocation of
`/review-ef-core-provider`: `api-stability-reviewer` (public API / breaking changes),
`ef-conformance-reviewer` (EF Core integration, multi-version compat, service registration),
`security-reviewer` (credential redaction, sensitive-data logging, KMS, TLS). With a PR number,
`pr-summary-reviewer` also runs ("what does this PR do, and is it a good change?").

## References

JIRA: <https://jira.mongodb.org/projects/EF/>. The driver boundary is `BsonSerializerFactory` +
`IMongoClientWrapper`.
