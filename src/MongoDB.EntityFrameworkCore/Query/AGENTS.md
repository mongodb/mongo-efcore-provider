---
area: Query / LINQ translation
scope: ["src/MongoDB.EntityFrameworkCore/Query/**"]
reviewer-agent: query-reviewer
adjacent-areas: [Storage, Metadata, Serializers, "C# driver LINQ v3"]
---

# Query — AGENTS.md

## Scope

Translates `IQueryable<T>` against MongoDB-backed DbSets into MongoDB aggregation pipelines. The provider sits **on top of** the MongoDB C# driver's LINQ v3 provider — it does not generate aggregation BSON itself. The provider's job is to take an EF Core expression tree, normalize it, decide what to push to the driver vs. handle client-side (entity materialization, change tracking), and hand a driver-LINQ expression to the driver for compilation.

In: top-level method-call translators, projection binding, EF-to-driver-LINQ bridge, shaper compilation, vector-search pre-extraction.
Out: aggregation pipeline generation (driver), BSON encoding/decoding (Serializers area), change-tracking snapshots (ChangeTracking area), index/collection schema (Storage area), `IQueryable<T>` materialization in the runtime sense (driver's `IMongoQueryProvider`).

## Pipeline at a glance

```
IQueryable<T>  (EF Core)
   │
   ▼  MongoQueryCompilationContext           (preserves the original LINQ tree alongside EF's)
   ▼  MongoQueryTranslationPreprocessor      (hoist final predicates; lift VectorSearch out before nav expansion)
   ▼  MongoQueryableMethodTranslatingExpressionVisitor
   │      ├─ accepts only Queryable / MongoQueryableExtensions / MongoDB.Driver.Linq.MongoQueryable
   │      ├─ builds a MongoQueryExpression with a ProjectionMapping
   │      └─ rejects unsupported shapes (Join / GroupBy / set ops) early
   ▼  MongoQueryTranslationPostprocessor     (apply final ProjectionMapping)
   ▼  MongoShapedQueryCompilingExpressionVisitor
   │      ├─ ProjectionAnalyzer decides what can push down to driver-LINQ
   │      ├─ BsonDocumentInjectingExpressionVisitor parameterizes shapers on BsonDocument
   │      └─ MongoEFToLinqTranslatingExpressionVisitor rewrites the residual EF tree as driver-LINQ
   ▼  MongoExecutableQuery + QueryingEnumerable
          ├─ MongoClientWrapper.Execute hands the driver-LINQ expression to IMongoQueryProvider
          └─ driver returns IAsyncCursor<BsonDocument>; shaper turns each doc into the requested CLR shape
```

## Key entry points

- `MongoQueryCompilationContext` — EF Core hook to preserve the original captured `IQueryable` so post-translation we can recover the user's intent (e.g. for diagnostics).
- `MongoQueryTranslationPreprocessor` — first phase. Notably, **`VectorSearch(...)` is extracted before EF's nav-expansion and re-inserted after** — nav expansion doesn't know about it.
- `Visitors/MongoQueryableMethodTranslatingExpressionVisitor` — the central LINQ-method dispatcher. Enforces the allowed-method-source set; captures the final method-chain expression on `MongoQueryExpression`.
- `Visitors/MongoShapedQueryCompilingExpressionVisitor` — bridges to the C# driver. Splits scalar vs. entity result paths and compiles the shaper.
- `Visitors/MongoEFToLinqTranslatingExpressionVisitor` — converts the residual EF expression into a tree the driver's LINQ v3 provider understands (`Mql.Field`, parameter resolution, `As<T>(serializer)`).
- `Visitors/MongoProjectionBindingRemovingExpressionVisitor` — replaces `ProjectionBindingExpression` nodes with concrete index-based reads from a `BsonDocument`.
- `Visitors/MongoMixedProjectionBindingRemovingExpressionVisitor` — sibling of the above used on the mixed path (projection contains entity references LINQ v3 can't handle); `MongoShapedQueryCompilingExpressionVisitor` strips the trailing `Select` and dispatches to this visitor so the shaper runs client-side over full `BsonDocument`s.
- `Expressions/MongoQueryExpression` — root MongoDB query node; holds `_projectionMapping` and the captured method chain.
- `Expressions/MongoCollectionExpression`, `EntityProjectionExpression`, `RootReferenceExpression`, `ObjectAccessExpression`, `ObjectArrayProjectionExpression` — provider-specific expression nodes for collection roots, nested-document access, and entity shape.
- `MongoExecutableQuery` + `QueryingEnumerable` — the compiled-query handoff. `QueryingEnumerable` calls `MongoClientWrapper.Execute(MongoExecutableQuery)` and applies the shaper.
- `Factories/*` — EF Core DI factories registered in `MongoServiceCollectionExtensions.AddEntityFrameworkMongoDB()`.

## Boundaries with adjacent areas

- **vs Storage.** Query stops at the executable query. `MongoClientWrapper.Execute(...)` is in Storage; query execution (cursor lifecycle, transaction binding, retries) is owned by the driver and by Storage's wrapper. Never call `IMongoCollection<>.Aggregate(...)` directly from Query.
- **vs Storage — bulk `ExecuteUpdate`/`ExecuteDelete` (EF9+) uses a *second*, deliberately different seam.** Reads cross to Storage as **data** (a `MongoExecutableQuery`); bulk crosses as **behavior** — `MongoShapedQueryCompilingExpressionVisitor.CreateBulkPlan<TSource>` builds a `MongoBulkPlan` (Storage) carrying `Func<QueryContext, …>` translation delegates, and `MongoBulkOperationExecutor` (Storage) invokes them at runtime. This is intentional: bulk filter/update translation is parameter-value-dependent, so it must be deferred and re-run per execution. The translation helpers (`BuildFilter`/`BuildUpdate`/`BuildIdDocumentQuery`) stay here in Query; only their rendered results cross the boundary. Don't "fix" the bulk seam to look like the read seam — they differ for this reason.
- **Bulk setter values are evaluated once per execution, not per document.** So `BuildSetter` refuses a value LAMBDA containing a non-deterministic call (`NonDeterministicCalls.FindFirst`), which would otherwise write one value to every document. Only calls EF leaves in the tree are seen: `Guid.NewGuid`, `Random.Next` and `EF.Functions.Random`; EF's evaluatable-expression filter turns `Random.NextDouble`/`NextSingle`/`NextInt64` and `Guid.CreateVersion7` into query parameters first. A non-lambda value (`SetProperty(o => o.X, Guid.NewGuid())`) is deliberately not checked: on EF10+ the C# compiler evaluates it inside the caller's delegate, so no call ever reaches the provider, and EF9 must agree. `DateTime.Now`/`UtcNow` stay allowed (re-read on every execution).
- **vs Serializers.** Query needs an `IBsonSerializer` for every materialized projection result — it asks `BsonSerializerFactory` (Serializers area). Query should never instantiate serializers directly.
- **vs Metadata.** `IEntityType`, `IProperty`, navigation info come from Metadata. Query reads `GetElementName()`, `GetBsonRepresentation()`, `GetDiscriminator*()` etc. — it doesn't write them.
- **vs the driver's LINQ v3 provider.** Query produces a driver-LINQ expression (using types from `MongoDB.Driver.Linq`) and hands it off. Pipeline-stage construction, server-side `$expr` rendering, and the actual `BsonDocument[]` pipeline are the driver's job.

## Common pitfalls

- **Allowed method sources are strict.** Only `Queryable`, `MongoQueryableExtensions`, and `MongoDB.Driver.Linq.MongoQueryable` methods are accepted. Anything else throws `NotTranslatedExpression` early.
- **VectorSearch extraction.** `VectorSearch(...)` must be pulled out of the tree before EF's nav-expansion runs (it crashes nav-expansion otherwise) and stitched back in after. If you change preprocessor ordering, re-check this dance.
- **ProjectionMapping discipline.** The `_projectionMapping` keys (`ProjectionMember`s) must match exactly what the shaper expects. A mismatch between the post-processor mapping and the shaper compilation produces silent wrong-results, not crashes.
- **`MongoQueryExpression.CapturedExpression`** must be a *complete* method chain — set once at the tail of `MongoQueryableMethodTranslatingExpressionVisitor.VisitMethodCall`. Setting it mid-chain truncates the query.
- **Reference-equality on `MethodInfo`.** Translators that match by `MethodInfo` must use canonical constants — `QueryableMethods` for the top-level dispatch in `MongoQueryableMethodTranslatingExpressionVisitor`, `EnumerableMethods` inside the projection-binding visitors, and the driver's `*Method` reflection classes where the bridge to driver-LINQ needs them; open vs. constructed generic methods compare unequal.
- **Unsupported shapes are detected, not silently translated.** Joins, `GroupBy`, set operations (`Intersect` / `Except`) throw early — see the early-fail branches in `MongoQueryableMethodTranslatingExpressionVisitor`.
- **EF Core query cache.** Compiled queries are cached by EF Core by expression-tree shape; if you change a translator's output for a previously-translatable tree, you've quietly invalidated user caches.
- **TPH `$lookup` joins narrow by discriminator when the target is a derived type.** `LookupExpression`'s constructor builds the FK-equality `$lookup` for cross-collection Include (`Visitors/MongoProjectionBindingExpressionVisitor.Lookup.cs`, `MongoProjectionBindingExpressionVisitor.cs`). In a TPH hierarchy the target collection also holds sibling-type documents that satisfy the same FK equality (e.g. a principal-side collection nav whose FK is shared across every subtype's rows). When `navigation.TargetEntityType` is not the hierarchy's root, the constructor forces the pipeline form of `$lookup` and adds a `$match` on the discriminator (`$in` the target type's own value plus its derived types') so sibling-type rows aren't admitted. Skipping this for a new $lookup call site would reintroduce EF-374's gap.
- **Multi-EF guards.** Some visitor signatures changed between EF8/EF9/EF10. For representative guard shapes elsewhere in the tree see `Storage/MongoTypeMappingSource.cs` (`#if EF8 || EF9`), the `ChangeTracking/StringDictionaryComparer*.cs` pair (legacy vs. EF10 split), and the `ChangeTracking/ListOf*Comparer.cs` files (`#if EF8`); in Query itself, `QueryingEnumerable.cs` has a `#if !EF8` block.

## How to test

Most query tests assert the **rendered MQL pipeline** rather than executing against a server. The functional and specification tests both have helpers (`AssertMql(...)`) that capture the MQL via `TestMqlLoggerFactory`.

```bash
dotnet test MongoDB.EFCoreProvider.sln -c "Debug EF10" --no-build \
  --filter "FullyQualifiedName~Query"
```

- Unit tests: `tests/MongoDB.EntityFrameworkCore.UnitTests/Query/`
- Functional tests (real DB): `tests/MongoDB.EntityFrameworkCore.FunctionalTests/Query/` — golden-path translations and end-to-end materialization.
- Specification tests (EF Core conformance, Northwind suite): `tests/MongoDB.EntityFrameworkCore.SpecificationTests/Query/` — pattern is to override the upstream test and assert the produced MQL.
