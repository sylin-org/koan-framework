---
type: ASSESSMENT
domain: data
title: "Adapter inventory: the per-entity model and its caches"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: draft
  scope: read-only survey of Koan.Core, Koan.Data.Abstractions, Koan.Data.Core, Koan.Data.Relational and the Mongo, CouchDb,
    Couchbase, Sqlite and InMemory/Json connectors; facts only, no recommendations; no build, no tests
---

# The per-entity model and its caches

Paths are relative to `src/`. `CWT` is `ConditionalWeakTable`, `CD` is `ConcurrentDictionary`.

## 1. What `EntityShape` holds

`EntityShape` (`Koan.Data.Core/Model/EntityShape.cs:714`) is an abstract class; `EntityShape<TEntity>` (`:1583`) is its only subclass.
Its public members, grouped:

| Kind | Members (`EntityShape.cs`) | Built |
|---|---|---|
| Identity and key | `EntityType`, `KeyType`, `RootType`, `VariantType`, `IsRoot`, `IsVariant` (`:845-850`); `IdPropertyName` (`:851`); `GetIdBoxed`, `SetIdBoxed`, `EnsureIdentity` (`:853-855`); `IdProperty` (`:852`, `Lazy<PropertyInfo>`); `CoerceKey*`, `TryParseKey`, `ParseKeyBoxed`, `FormatKey` (`:1048-1302`) | eager in ctor |
| Attributes and flags | `DeclaredDataSource`, `DeclaredAdapter` (`:856-857`); `StorageBinding` record (`:858`, name, namespace, naming style); `IsAudited`, `StreamsChanges` (`:860-861`); `IsSoftDelete` (`:859`, trait bit OR `OperationOverrideRegistry.ForDelete(EntityType)` evaluated on every read) | eager in ctor |
| Properties | No property list exists on the shape. `ProjectedProperties` (`:865`, forwards to `ProjectionResolver.Get`), `GetPropertyGetter(name)` (`:1034`, `CD<string,Func<object,object?>>` filled on demand), `ClassifiedFields` (`:867`, `new ClassifiedPropertyBag`) | `Lazy` / on demand |
| Relationships | `ParentEdges`, `ChildEdges` (`:868-869`, compiled records at `:39`, `:50` with boxed key accessors and batched loaders); `HasOnDeletePolicies` (`:870`, LINQ over `ChildEdges` per read) | `Lazy` |
| Index declarations | `Indexes` (`:864`, forwards to `IndexMetadata.GetIndexes`); `LexicalSpec` (`:866`, `LexicalMetadata.Get`) | `Lazy` |
| Lifecycle, validation, concurrency | `Lifecycle` (`:1637`, returns `EntityLifecycleHolder<TEntity>.Instance`); `ValidationPlan` (`:871`, internal, `EntityValidationPlan.Compile`); `VersionToken` (`:872`, `VersionTokenSpec` with boxed get/set); `StorageOptimization` (`:863`) | `Lazy` |
| Renames | `RenamedAliases`, `HasRenamedMembers`, `GetPriorNames` (`:873-882`) | eager |
| Delegates | `Ops` (`IEntityOperations<TEntity>`, ~100 operations at `:69-176`, dispatching to `Data<TEntity,TKey>`); `KeyErased`, `KeyedOperations`, `Accept(IEntityKeyVisitor)` (`:1246`, `:1302`) | eager in ctor |
| Names or other pre-computed strings | Only `IdPropertyName` and the raw `StorageBinding` strings. No storage name, member storage name, index name or JSON name is on the shape. | n/a |

Construction, two paths:

- Generated: `RegistrySourceGenerator` emits one `EntityShapeRegistry.Register<TEntity,TKey>(static () => new GeneratedEntityShapeSpec<TEntity>(...))`
  per entity into a module initializer (`Koan.Core.Registry.Generators/RegistrySourceGenerator.cs:1957-1990`). The spec carries key,
  root and variant types, id name, id getter and setter, declared data source, declared adapter, `EntityStorageBinding`, trait bits,
  a `GetProp_N(string)` switch of per-property getters (`:2025-2040`) and renamed aliases (`EntityShapeRegistry.cs:14-29`).
  The registry (`EntityShapeRegistry.cs:51`) is a `CD<Type, Func<EntityShape>>`; the factory runs once per type.
- Reflective: when no factory is registered, `EntityShape.Create` (`EntityShape.cs:1334-1357`) runs
  `typeof(EntityShape<>).MakeGenericType` plus `Activator.CreateInstance`. The ctor (`:736-787`) reads `GetCustomAttribute` for the
  data source, adapter, `[Storage]`, `[StorageName]`, `[StorageNaming]` and all type attributes for traits, and compiles getter and
  setter with `Expression.Compile` (`CompileGetter` `:1359`). `EntityShape<T>` ctor (`:1588-1598`) also does `MakeGenericType` plus
  `Activator.CreateInstance` for the ops class, and refuses it without dynamic code for a value-type key (`:1594`).
- In both paths every `Lazy` member (`:726-734`) is filled by reflection at first read (`BuildParentEdges` `:1413`,
  `BuildVersionToken` `:1503`, `IndexMetadata.Compute`, `ProjectionResolver.Compute`, `EntityValidationPlan.Compile`).
  The generator spec therefore pre-computes 12 facts (11 fields plus renamed aliases); the 9 `Lazy` members are reflective at first read in every build.

Immutability: the class has `readonly` fields and `{ get; }` properties, but `_propertyGetters` (`:721`) is a mutable `CD`, and each `Lazy`
publishes on first use. The records (`CompiledParentEdge`, `CompiledChildEdge`, `VersionTokenSpec`, `EntityStorageBinding`) are immutable.

Lookup and cost:

- `EntityShape<TEntity>.Current` (`:1586`) is a static auto-property in a generic class, initialised by `For(typeof(TEntity))`. A read is a static field read.
- `EntityShape.For(Type)` (`:1007-1011`) is `Cache.GetValue(entityType, Create)` on a static `CWT<Type, EntityShape>` (`:716`). A read is a CWT lookup, no lock on hit.
- `TryFor` (`:1013`) adds `typeof(IEntity).IsAssignableFrom` and a try/catch around `For`.
- `EntityShapeRegistry.TryGetFactory` (`:72`) runs only on a `For` miss.
- Per-read costs on members: `IsSoftDelete` reads `AppHost.Current` and scans the override catalog (`OperationOverrideRegistry.cs:111-116`);
  `HasOnDeletePolicies` runs `ChildEdges.Any(...)`; `GetPropertyGetter` is one string-keyed `CD` read.

Readers of the shape members: `VersionToken`, `StreamsChanges`, `ValidationPlan`, `ParentEdges`, `ChildEdges`, `HasOnDeletePolicies`,
`IdPropertyName`, `SetIdBoxed`, `IsSoftDelete`, `RenamedAliases` and `GetPropertyGetter` have readers in `Koan.Data.Core`, `Koan.Web`,
`Koan.Mcp`, `Koan.Storage`, `Koan.Media.Web` (for example `WriteEnvelopePipeline.cs:31-43`, `EntityInterceptorPipeline.cs:155`).
A case-insensitive search of `src/` for `shape`-named receivers found no reader outside `Model/EntityShape*.cs` of `DeclaredAdapter`,
`DeclaredDataSource`, `StorageBinding`, `ProjectedProperties`, `ClassifiedFields`, `LexicalSpec`, `Indexes`, `StorageOptimization`,
`IsRoot`, `IsVariant` (UNSURE U1: the search is by receiver name, a differently named variable would be missed).

## 2. Other per-entity models

| Model | File | Holds | Key | Derived from | Bounded |
|---|---|---|---|---|---|
| `MappingPlan` | `Koan.Data.Core/Mapping/Runtime/MappingPlan.cs:8` | id, `MappingDescriptor`, binding plans (logical path, physical path, shape, compiled get/set, codec), identity, index plans (`:20`), lexical plan, per-consumer `Use` slots | `(source upper-cased, Type)` in `DataMappingPlans._plans` (`DataMappingPlans.cs:13`) | Declared map or `MappingPlanCompiler.Convention` (`MappingPlanCompiler.cs:21-23` reflects the key property itself); not `EntityShape` (only `StructuredValuePlan.cs:113` calls `EntityShape.NotifyLegacyAliasRead`) | Yes, `PlanEntries` default 256 (`Constants.cs:73`); the 257th throws `MappingCompilationException` (`DataMappingPlans.cs:40`) |
| `AggregateConfig<T,K>` | `Koan.Data.Core/AggregateConfig.cs:5` | `IdSpec` and lazy `Provider`, `Repository` | `CWT<IServiceProvider, CD<(Type,Type),object>>` (`AggregateConfigs.cs:12`) | `AggregateMetadata.GetIdSpec` (its own reflection) | No, one entry per entity per host |
| `AggregateMetadata.IdSpec` | `Koan.Data.Core/AggregateMetadata.cs:11-30` | id `PropertyInfo`, `IsString`, `IsGuid` | `CWT<Type,...>` static | Own reflection (`GetProperties` plus `GetCustomAttribute<Identifier>`) | No (weak, one per type) |
| `RelationalEntityPlan<T,K>` | `Koan.Data.Relational/RelationalEntityPlan.cs:35` | `MappingPlan`, `RelationalCommandPlanner`, `Table`, `QualifiedTable`, `Target`, `Roots`, `IdentityRoots`, lazy `Select` string (`:168`), structured-root map, generated-id setter | `RelationalPlanCache` string key `DeclaredMapping.Id` or `[schema/]table` (`RelationalRepositoryBase.cs:419-428`), one cache per repository | `MappingPlan` from `RelationalManagedMapping.Compile` (`:10`) which calls `MappingPlanCompiler.Convention`; id setter from `EntityShape<T>.Current` (`:103-107`) with a `PropertyInfo.SetMethod.Invoke` fallback | Yes, LRU, `PlanEntries` 256 (`RelationalPlanCache.cs`, `RelationalRepositoryBase.cs:92`); Columns layout keeps one `_columnsPlan` (`:60`) |
| `MongoEntityPlan<T,K>` | `Connectors/Data/Mongo/Runtime/MongoEntityPlan.cs:17` | `MappingPlan?`, two `JsonSerializerOptions` (`:50-72`), identity json name, `ScopeFields`, `StorageOptimizationInfo` | none, one instance per `MongoRepository` (`MongoRepository.cs:58`) | `GetStorageOptimization`, `DataScopePlan.For`, `ManagedFieldRegistry.ForType`; not the shape | Per repository; repositories bounded at 1,024 by `DataService._cache` |
| `CouchDbEntityPlan<T,K>` | `Connectors/Data/CouchDb/Runtime/CouchDbEntityPlan.cs:22` | one `JsonSerializerOptions` (`:40-49`), identity json name, `_hasManaged` | per `CouchDbRepository` (`CouchDbRepository.cs:55`) | as Mongo | as Mongo |
| `CouchbaseDocumentPlan<T,K>` | `Connectors/Data/Couchbase/Runtime/CouchbaseDocumentPlan.cs` | `static readonly` `DocumentOptions` (`:37`), identity name, `MappingPlan?` | static per closed generic, plus instance per repository (`CouchbaseRepository.cs:52`) | as Mongo | static one per entity type |
| `DynamoDbEntityPlan<T,K>` (not on the starting list) | `Connectors/Data/DynamoDb/Runtime/DynamoDbEntityPlan.cs:25` | `JsonSerializerOptions` (`:38`), scope fields | per repository (UNSURE U2: creation site not read) | UNSURE U2 | UNSURE U2 |
| `VectorSpacePlan` | `Koan.Data.Vector.Abstractions/VectorSpacePlan.cs:4` | source, space name, dimensions, metric, visibility, model | none in the record; created in `VectorSpaceDeclarationCatalog.cs:79,109` and `DataAiModule.cs:211` | declarations, not entity members | UNSURE U3: catalog keying and bound not read |
| `DataService` repository | `Koan.Data.Core/DataService.cs:26,66-100` | facade pipeline per entity route | `CacheKey(EntityType, KeyType, Adapter, Source, BindingIdentity, DefaultDerived)` (`:30-37`) | adapter decision | Yes, `RepositoryEntries` 1,024 and `VariantRepositoryEntries` 1,024 (`Constants.cs:80-81`) |
| `StorageNameCache` | `Koan.Data.Abstractions/Naming/StorageNameCache.cs:5` | final names and anchors (strings) | `NameKey(Provider, Type, Partition, Axis, Source)` and `AnchorKey(Provider, Type)` (`:66-71`) | `StorageNameResolver` attribute reads | Yes, 4,096 entries per partition (`Constants.cs:76`), FIFO eviction (hits do not reorder, `:25-46`) |

## 3. Other caches keyed by entity type

Searched `Koan.Core`, `Koan.Data.Abstractions`, `Koan.Data.Core`, `Koan.Data.Relational` for the patterns in the brief. `Koan.Data.Relational` has none keyed by
`Type`. Static generic holders found: `EntityLifecycleHolder<TEntity>` (`EntityModelExtensions.cs:23`), `EntityLifecycleContext<TEntity>.PropertyGetters`
(`Lifecycle/EntityLifecycleContext.cs:9`), `EntityShape<TEntity>.Current`, `Data<TEntity,TKey>` (no static cache fields, resolves the repository per call),
`DataQueryExecution<TEntity,TKey>` (no cache).

| Location | Stores | Key | Bounded | Also on `EntityShape`? |
|---|---|---|---|---|
| `Koan.Data.Core/Model/EntityShape.cs:716` | the shape | `Type` (CWT) | weak, one per type | is the shape |
| `Koan.Data.Core/Model/EntityShapeRegistry.cs:51` | shape factories | `Type` | no, one per generated entity | n/a |
| `Koan.Data.Core/AggregateMetadata.cs:11` | id `PropertyInfo`, flags | `Type` (CWT) | weak | partly: `IdPropertyName`, `IdProperty` (shape's lazy reads this) |
| `Koan.Data.Core/AggregateConfigs.cs:12` | `AggregateConfig` | `(Type, Type)` per host | no | no |
| `Koan.Data.Core/IndexMetadata.cs:12` | `IndexSpec` list | `Type` (CWT) | weak | yes, `Indexes` forwards to it |
| `Koan.Data.Core/ProjectionResolver.cs:76` | projected properties with column names | `Type` (CWT) | weak | yes, `ProjectedProperties` forwards |
| `Koan.Data.Core/Optimization/StorageOptimizationExtensions.cs:16,135` | `StorageOptimizationInfo` (id name, Guid or none) | `Type`, then key `Type` (nested CWT) | weak | yes, `StorageOptimization` forwards |
| `Koan.Data.Core/Optimization/IdentityEncoding.cs:23` | set of Guid-encoded member names | `Type` (CWT) | weak | no |
| `Koan.Data.Core/Metadata/TtlPropertyBag.cs:14` | TTL property, compiled accessors | `Type` (CWT) | weak | no |
| `Koan.Data.Core/Pipeline/StorageWritePlan.cs:64` | stamp plan (hygiene, timestamp, TTL bags built inside, `:31-35`) | `Type` (CWT) | weak; replaced wholesale by `Invalidate` | no |
| `Koan.Data.Core/Pipeline/StorageFieldTransformPlan.cs:13` | compiled field transforms (holds a `ClassifiedPropertyBag` per type via `Koan.Classification`) | `Type` per host | no | partly: `ClassifiedFields` (a second `new ClassifiedPropertyBag` instance) |
| `Koan.Data.Core/SearchableMetadata.cs:36-37` | `[Searchable]` declaration, portable fallback fields | `Type` (CWT x2) | weak | partly: `LexicalSpec` (built from it per call, `LexicalMetadata.cs:9-15` allocates a new `LexicalSpec` on each `Get`) |
| `Koan.Data.Core/Polymorphism/EntityRootDescriptor.cs:14` | key, root, variant types | `Type` (CWT) | weak | yes, `KeyType`, `RootType`, `VariantType`, `IsRoot`, `IsVariant` |
| `Koan.Data.Core/Polymorphism/EntityTypeCatalog.cs:13-14` | stored type id, root catalog | `Type` (CWT x2) | weak; class summary says bounded (UNSURE U4) | no |
| `Koan.Data.Core/Routing/RoutedSource.cs:38` | `[DataSource]` name | `Type` (static `CD`) | no | yes, `DeclaredDataSource` (shape member unused here, `:88-90` re-reads the attribute) |
| `Koan.Data.Core/Relationships/RelationshipMetadataService.cs:13-16` | parent and child relationship lists (4 `CD`) | `Type` per service | no | yes, `ParentEdges`, `ChildEdges` (different content: names and types, no accessors) |
| `Koan.Data.Core/Scope/DataScopePlan.cs:26` | `DataSubjectScope` (managed fields, dimensions) | `Type` per host | no | no |
| `Koan.Core/Scope/ScopePlan.cs:12` | `SubjectScope` | `Type` per host | no | no |
| `Koan.Core/Context/ScopeContextPlan.cs:15` | `SubjectObligation` | `Type` per host | no | no |
| `Koan.Data.Abstractions/Pipeline/ManagedFieldRegistry.cs:132` | applicable managed fields | `Type` (CWT), reset on any registration (`:148`) | weak | no |
| `Koan.Data.Abstractions/Filtering/FieldPathResolver.cs:31,359` | `ResolvedField` (member chain, types, managed flag) | `Type`, then `(path string, managed Type?)` | 256 paths per type (`:30`); beyond that nothing is stored and `ResolveCore` runs per call (`:362-368`) | no, the shape has no member chain |
| `Koan.Data.Abstractions/Records/EnumStorageEncoding.cs:13` | enum ordering | enum `Type` | no | no (enum, not entity) |
| `Koan.Data.Core/Polymorphism/EntityJsonSerialization.cs:23` | cloned bypass options | `(JsonSerializerOptions, Type)` | no | no |
| `Koan.Data.Core/Lexical/LexicalRoutes.cs:18` | closed-generic delegate | `Type` | no | no |
| `Koan.Data.Core/Axes/DelegatingNameParticleContributor.cs:26`, `DelegatingReadFilterContributor.cs:29` | applies-to booleans | `Type` per contributor | no | no |
| `Koan.Data.Core/Lifecycle/EntityLifecycleContext.cs:9` | compiled getter per public property, `Func<TEntity,object?>` | static generic `Lazy` | per type | partly: `GetPropertyGetter` (takes `object`, separate map) |
| `Koan.Data.Core/EntityModelExtensions.cs:23` | `EntityLifecycleBuilder<TEntity>` | static generic | per type | yes, `Lifecycle` returns it |
| `Koan.Data.Abstractions/Naming/StorageNameCache.cs:10-11` | names, anchors | see section 2 | 4,096 FIFO | no |
| Diagnostics only: `Data.cs:1618` `UnversionedMutateWarned`, `TtlPurgeService.cs:24`, `LexicalIndexHealthContributor.cs:34` | warning dedupe, health | `Type` | no | n/a |
| `Koan.Core/Hosting/Registry/KoanRegistry.cs:20` | registration callbacks | `Type` | no | n/a (not model data) |

## 4. Runtime reflection outside those caches

Lines matching `GetCustomAttribute|GetCustomAttributes|GetProperties(|GetProperty(|GetMethod(|MakeGenericType|MakeGenericMethod|Activator.CreateInstance`,
excluding `obj/` and `bin/`. `GetCustomAttribute` counts include `GetCustomAttributes`; the last column counts matching lines once.

| Directory | GetCustomAttribute(s) | GetCustomAttributes | GetProperties( | GetProperty( | GetMethod( | MakeGenericType | MakeGenericMethod | Activator.CreateInstance | Matching lines |
|---|---|---|---|---|---|---|---|---|---|
| Koan.Core | 18 | 8 | 0 | 0 | 6 | 2 | 1 | 1 | 28 |
| Koan.Data.Abstractions | 5 | 1 | 6 | 14 | 2 | 0 | 0 | 0 | 27 |
| Koan.Data.Core | 63 | 14 | 26 | 14 | 5 | 8 | 3 | 10 | 129 |
| Koan.Data.Relational | 9 | 0 | 5 | 5 | 0 | 0 | 0 | 0 | 19 |

`Koan.Core`: all 28 are assembly, module-manifest, JSON-converter-build or decorator-composition code (`RegistryManifestLoader.cs`,
`ApplicationIdentityOptions.cs`, `KoanEnumJsonConverterFactory.cs`); none sits on an entity read or write.

Most likely to run per operation (none is behind a cache at the call site unless stated):

| # | Location | Context | Cached by caller |
|---|---|---|---|
| 1 | `Koan.Data.Core/AdapterResolver.cs:225,228` | `ResolveFromAttribute`: `GetCustomAttribute<SourceAdapterAttribute>` then `<DataAdapterAttribute>`; reached on every default-route `ResolveDecisionForEntity` (`:140`), which runs on each `Data<,>` call via `GetRepository`, on `AdapterNaming` and on `EntityStoragePolicies.For` | no; `EntityShape.DeclaredAdapter` holds the same fact |
| 2 | `Koan.Data.Core/Storage/EffectiveStoragePolicy.cs:48-49` | `GetCustomAttribute<StorageAttribute>` plus `IsDefined<FrameworkEntity>`; per `EntityStoragePolicies.For` (`:35`), called from `Koan.Web` `EntityEndpointService.cs:213,397`, `ReadOnlyStorageFilter.cs:32`, `Koan.Mcp` `McpStoragePolicy.cs:15` | no |
| 3 | `Koan.Data.Core/Querying/ProjectionExpressionAnalyzer.cs:108,111,180` | `GetProperty(..., IgnoreCase)` per segment in `ValidateFieldPolicy`, called per projected query (`EntityInterceptorPipeline.Reads.cs:255`) | no |
| 4 | `Koan.Data.Abstractions/Annotations/PrivilegedAttribute.cs:58` | `FieldPolicy.Resolve(member)`: `GetCustomAttribute<PrivilegedAttribute>`; callers `Data.cs:335`, `EntityInterceptorPipeline.Reads.cs:261`, `ProjectionExpressionAnalyzer.cs:117`, per member per aggregate or projection call | no |
| 5 | `Koan.Data.Core/Sorting/MemberPathResolver.cs:53,59` | `GetProperty` per path segment; `ResolveStrict` runs per sort expression in `SortSpecParser.cs:29,57,74` and `Koan.Web SortSpecListExtensions.cs:22` | no cache in the file |
| 6 | `Koan.Data.Core/Relationships/RelationshipQueryExecutor.cs:57` | `typeof(TChild).GetProperty(referenceProperty)` per relationship load | no |
| 7 | `Koan.Data.Core/Pipeline/Interceptors/EntityInterceptorPipeline.Mutations.cs:1471` | `edge.ChildType.GetProperty(edge.ReferenceProperty)` in `BuildChildForeignKeyFilter`, per parent-delete cascade batch, although `CompiledChildEdge` already holds `GetForeignKeyBoxed` | no |
| 8 | `Koan.Data.Core/Mutation/EntityMutator.cs:338` | `Activator.CreateInstance(PropertyType)` when `createMissing` along a chain | no |
| 9 | `Koan.Data.Core/Patch/PatchApplicators.cs:120` | `GetProperty("Id", ...)` per merged entity object | no |
| 10 | `Koan.Data.Core/Patch/PatchOpsExecutor.cs:133` | `GetProperty("Id", ...)` per path segment of a patch op | no |
| 11 | `Koan.Data.Core/Patch/PatchOpsExecutor.cs:446` | `GetProperties(Public\|NonPublic)` in `CopySettableProperties`, per patch | no |
| 12 | `Koan.Data.Core/Direct/DirectSession.cs:723` | `parameters.GetType().GetProperties` for an anonymous parameter object, per direct call | no |
| 13 | `Koan.Data.Relational/Ado/SqlParameters.cs:73-75` | `GetProperties` over an anonymous parameter object, per SQL instruction | no |
| 14 | `Koan.Data.Relational/Execution/RelationalRepositoryBase.cs:1037` | `Payload.GetType().GetProperty("Sql")` / `"sql"` per SQL instruction | no |
| 15 | `Koan.Data.Abstractions/Instructions/InstructionSql.cs:73` | `parameters.GetType().GetProperties()` per instruction built | no |
| 16 | `Koan.Data.Core/EntityModelExtensions.cs:1487` | `typeof(TEntity).GetProperty(name)` inside `PropertyEquals`, twice per state-transition guard expression | no |
| 17 | `Koan.Data.Relational/RelationalEntityPlan.cs:695-700` | `ResolveClrPropertyType`: `GetProperty` plus two `GetCustomAttribute` per segment, from `TryBuildProjection` (`:450`), called per `Select` query (`RelationalRepositoryBase.Queries.cs:130`) | no (UNSURE U5: no cache of projection plans seen) |
| 18 | `Koan.Data.Abstractions/Filtering/VectorFilterReader.cs:362` | `GetProperties` over a filter operand object | no |
| 19 | `Koan.Data.Abstractions/Filtering/FieldPathResolver.cs:330` | `runtimeType.GetProperty(key)` twice when reading a dynamic path value | no (UNSURE U6: frequency not traced) |
| 20 | `Koan.Data.Abstractions/Filtering/FieldPathResolver.cs:168,239,252` | `GetProperties`, `GetMethod("TryGetValue")` in `ResolveCore` | yes, only for the first 256 paths per type (`:30`, `:362-368`) |
| 21 | `Koan.Data.Abstractions/Naming/StorageNameResolver.cs:25,29,51` | three `GetCustomAttribute` on an anchor miss; on every call when `StorageNameCache` is not resolvable (`StorageNameGenerator.cs:60-63`) | yes when the cache exists |
| 22 | `Koan.Data.Core/Data.cs:440`, `Querying/EntityScope.cs:299` | `Activator.CreateInstance(type)` for a null `Sum` over a type other than int, long, float, double, decimal | no |

Cached, listed to rule them out: `EntityShape.cs:1042` (inside `_propertyGetters.GetOrAdd`), `RoutedSource.cs:89` (inside `DeclaredSources.GetOrAdd`),
`LexicalRoutes.cs:25-26` (inside `Providers.GetOrAdd`), `EntityCloner.cs:17` (static field), `EntityRootDescriptor.cs:105` (CWT factory),
`RelationshipMetadataService.cs:22,141` (CD factory), `RelationalRepositoryBase.cs:78` and `DataService.cs:155` (repository construction).

## 5. Pre-computed strings

Storage name, per call, all stores that use `INamingProvider`:

1. `StorageNameGenerator.Resolve` (`Koan.Data.Abstractions/Naming/StorageNameGenerator.cs:44-76`) runs on every operation that needs a name.
   Per call: `StorageNameParticleRegistry.Gather` (`StorageNameParticleRegistry.cs:23-60`: catalog contributors, then `ScopePlan.For(entityType)` and
   `dimension.Read()` for each container-grade dimension, a `List<Particle>` and sort when a tenant is active); `AxisKey` builds a `StringBuilder` string
   when particles exist (`:92-102`); `new NameKey` (a struct); two DI lookups `GetService(typeof(StorageNameCache))` (`:57-58`); a closure over method locals
   and `capabilityFactory` (the `INamingProvider` default creates a lambda per call, `INamingProvider.cs:25-30`); then `cache.Resolve` takes a `lock` and a
   `Dictionary` lookup (`StorageNameCache.cs:19-46`). On a miss, `ResolveAnchor` calls `StorageNameResolver.Resolve` (attribute reads) and `Compose` runs
   `IdentifierComposer.Compose`.
2. The final name depends on ambient state: `EntityContext.Current?.Partition` (passed by every caller, for example `AdapterNaming.cs:17-20`,
   `MongoRepository.cs:421-424`, `JsonRepository.cs:458-461`), the axis particles (tenant, via `ScopePlan` and `DataScopePlan`), and the Database-mode source
   (vector plane only).
3. `EntityShape.StorageBinding` carries the same attributes `StorageNameResolver` reads, but nothing reads it (section 1).

Relational trace (`Koan.Data.Relational`):

- `RelationalRepositoryBase.Plan()` (`:405-426`) per operation: `ResolveTableName()` (`:622`) is `AdapterNaming.GetOrCompute` (`Koan.Data.Core/Configuration/AdapterNaming.cs:12-25`):
  `GetRequiredService<DataSourceRegistry>`, `AdapterResolver.ResolveDecisionForEntity` (a second full route resolution after the one in `DataService.GetRepository`,
  allocating `DataRouteBinding` and `AdapterResolutionDecision`, `DefaultDataRouteAuthority.cs:85-94`), then `factory.ResolveStorage` (item 1 above).
  Then `PlanCacheKey(table)` (`:624`) interpolates `"{schema}/{table}"` when a default schema is set, and `_plans.GetOrAdd` takes a lock and moves the node to the LRU head
  (`RelationalPlanCache.cs`). A Columns plan skips the table lookup (`:407-414`) but checks `HasActivePartitionRefusal` (`EntityContext.Current` read).
- Plan creation, once per container: `RelationalManagedMapping.Compile` (`:12`) makes column names `"Id"` and `"Json"` (defaults at `:14-15`, `MappingPlanCompiler.Convention`);
  `RelationalEntityPlan` ctor computes `Table`, `QualifiedTable` (`dialect.QuoteIdent` and an interpolation, `:66-68`), `Target`, `Roots`, `IdentityRoots`;
  `Select` is built at first read (`:168`).
- Table name to SQL: `plan.QualifiedTable` is read as a stored string (`RelationalRepositoryBase.cs:173,331,350`; `FromTable` `:826-829` interpolates alias only when the dialect has a row alias).
- Column name to SQL, per write: `RelationalCommandPlanner.Write` (`RelationalCommandPlanner.cs:110-125`) runs `MappingPlan.Write`, `Values`, LINQ filters, builds a `RelationalCommandPlan`
  and `RelationalPlanGuard.Validate` (UNSURE U7: its cost not read). Then the adapter builds SQL text: Sqlite `PrepareInsert` (`SqliteRepository.cs:476-497`) does `GroupBy` on physical name, `SqliteDialect.Quote` per
  column, `$"{prefix}{n}"` parameter names, `string.Join`, and interpolates `INSERT INTO {plan.QualifiedTable} (...)`; `BuildUpdateSet` (`:300-320`) does the same; the base `BuildIdentityPredicate`
  (`RelationalRepositoryBase.cs:866-884`) builds `"{QuoteIdent(name)} = {prefix}{param}"` per identity part per call. `Select` list and table are stored; column quoting and parameter names are rebuilt.
- Reads: `Hydrate(DbDataReader)` (`RelationalEntityPlan.cs:308-317`) allocates a `Dictionary` per row keyed by `reader.GetName(i)` and `Hydrate(row)` a second dictionary and a `List<MappedValue>` (`:186-211`).
- Managed-entity Json column payload: `EntityObjectCodec.Encode` (`RelationalManagedMapping.cs:73-81`) serializes with `PropertyNamingPolicy = null` (CLR names), then re-parses through `_values.Deserialize`
  and filters with LINQ per write. `Decode` calls `EntityShape.TryFor` (`:96`) per row.
- Index names: `MappingIndexCompiler` (`Koan.Data.Core/Mapping/Runtime/MappingIndexCompiler.cs:15,52,73,108`) composes `PK_{container}` and `IX_{container}_{leaf...}` once inside `MappingPlanCompiler.Compile`.
  `IndexMetadata.Compute` (`IndexMetadata.cs:12-60`) computes a second, name-less index list (PK name `null`, "adapters derive").

Document trace, MongoDB (`Connectors/Data/Mongo`):

- Collection name, per operation: `MongoRepository.Collection()` (`MongoRepository.cs:404-410`) calls `CollectionName()` (`:412-426`): partition read from `EntityContext`, then
  `INamingProvider.ResolveStorage` (item 1 above), then `_schema.Ensure(name)` takes a lock and LRU-moves a node (`MongoSchema.cs:30-60`). A mapped container returns `mapped.Name`.
- Field names: `MongoEntityPlan.Field` (`MongoEntityPlan.cs:197-227`) per filter, sort or projection path: `string.Join('.', path.Segments.Select(Stored))` with
  `JsonNamingPolicy.CamelCase.ConvertName` per segment (`:339`); mapped plans call `_mapping.Use(...)` and `MongoValues.Path`. `MongoQueryCompiler.cs:127`, `MongoRepository.Aggregates.cs:81` repeat the same `Stored` call.
- Document body: `Write` (`:94-121`) serializes through STJ type info using `_writeMetadata` (built once per repository, `:54-72`), finds the identity element by case-insensitive scan, removes and re-adds it as `_id`.
- Index names and keys: built in `MongoSchema.cs:96-150` at ensure time from `mapping.Indexes` or from `IndexMetadata.GetIndexes` (`:119`) and `entity.Field(...)`; memoized per collection by `Ensure`.
- JSON property names: CamelCase policy inside each adapter's options (Mongo `:54-62`, CouchDb `:40-47`, Couchbase `:41`, DynamoDb `:38`, `EntityJsonSerialization.cs:30-37`); relational managed Json uses `null` policy
  (`RelationalManagedMapping.cs:55-58`). The names come from STJ type metadata at first serialization per options instance, and from `ConvertName` per query path (CouchDb `CouchDbQueryCompiler.cs:178`, Couchbase `CouchbaseDocumentPlan.cs:262`).

Key-value stores (`KeyValueStore<TEntity,TKey>`, `Koan.Data.Core/KeyValue/KeyValueStore.cs:32`): the base declares abstract primitives (`Read`, `Scan`, `Write`, `Remove`, `Clear`) and no naming.
Subclasses: `InMemoryRepository.Current()` (`InMemoryRepository.cs:134-137`) builds `new StoreKey(source, RootType, partition ?? DefaultPartition)` and a `CD` lookup per operation (`InMemoryState.cs:10-15`, bounded by
`MaximumStoresPerHost`); `JsonRepository.CurrentPath()` (`JsonRepository.cs:458-461`) calls `ResolveStorage` then `JsonRoute.FileFor` (`JsonRoute.cs:83-91`: `Replace`, `Path.GetFileName`, `IndexOfAny`, path combine) per operation.
`RootType` is a `static readonly` read from `EntityRootDescriptor.For` (`InMemoryRepository.cs:20`, `JsonRepository.cs:24`).

Other per-call ambient dependencies: `EntityContext.Current` (partition, source, adapter), `ScopePlan` dimension reads, `ManagedFieldWriteScope.Current` (Sqlite `PrepareInsert`), `AppHost.Current` (`Data.cs:38`, `EntityShape.cs:901,937`).

## 6. Summary

| Kind of fact | Where computed | Independent places | Recomputed on a per-call path |
|---|---|---|---|
| Key type | generator spec (`RegistrySourceGenerator.cs:1966`); `EntityRootDescriptor` (`:14`); `AggregateMetadata`/`IdentityEncoding.ResolveKeyType`; `StorageOptimizationExtensions` per `(entity,key)` | 4 | no, cached reads (`DataService.GetRepository` reads the descriptor per call) |
| Member list | none shared; `GetProperties` in `IndexMetadata`, `ProjectionResolver`, `MappingPlanCompiler`, `StructuredValuePlan`, `EntityShape` (4 builders), `EntityValidationPlan`, `SearchableMetadata`, `TtlPropertyBag`, `HygienePropertyBag`, `TimestampPropertyBag`, `IdentityEncoding`, `ClassifiedPropertyBag`, `RelationshipMetadataService`, `AggregateMetadata`, `EntityLifecycleContext`, `FieldPathResolver`, `RelationalColumnsMapping` | at least 17 | build time except section 4 items 3, 5 to 19 |
| Member flags (ignore, id, ttl, classified, searchable, parent, version) | `NotMapped`/`IgnoreStorage` test is written in `ProjectionResolver.cs:62`, `MappingPlanCompiler.cs:304`, `StructuredValuePlan.cs:57`, `RelationalEntityPlan.cs:699`; others one each | 4 copies of the ignore test, about 10 attribute scans | `FieldPolicy.Resolve` per member per aggregate or projection call (`PrivilegedAttribute.cs:58`) |
| Type attributes (adapter, source, storage, storage name, storage naming) | `EntityShape` ctor and generator; `AdapterResolver.cs:225`; `RoutedSource.cs:89`; `StorageNameResolver.cs:25-51`; `EffectiveStoragePolicy.cs:48`; `RelationalRepositoryBase.cs:78` | 6 | yes: `AdapterResolver` (default route, every operation), `EffectiveStoragePolicy` (every `EntityStoragePolicies.For`) |
| Storage name | `StorageNameGenerator` plus `StorageNameCache` (one owner); copied into `MappingPlan.Container`, `RelationalEntityPlan.Table`/`QualifiedTable` per container | 1 owner, 2 holders | lookup per call with lock, ambient `Gather`, DI lookups, closure; Relational also re-resolves the route (`AdapterNaming`) and interpolates the cache key |
| Member storage names | `MappingPlan` bindings (`PhysicalPath`); `ProjectionResolver.ColumnNameOf` (`:24-51`); `JsonNamingPolicy.CamelCase.ConvertName` in Mongo (`:339`), CouchDb (`CouchDbQueryCompiler.cs:178`), Couchbase (`CouchbaseDocumentPlan.cs:262`); STJ options per adapter | 4 families | Mongo, CouchDb, Couchbase `ConvertName` per query path; relational quoting and parameter names per SQL build; plan-level names stored |
| Index declarations | `IndexMetadata.Compute` (CWT); `MappingIndexCompiler` (per `MappingPlan`); `EntityShape.Indexes` forwards to the first | 2 | no (`Sequence.cs:37`, `MongoSchema.cs:119`, `ProjectionResolver.cs:88` read `IndexMetadata`, a cached read) |
| Index names | `MappingIndexCompiler` (`PK_`, `IX_`); adapters derive for the `IndexMetadata` path (Mongo `MongoSchema.cs:119-150`) | 2 | no, once per ensure |
| Relationships | `EntityShape.ParentEdges`/`ChildEdges`; `RelationshipMetadataService` (4 `CD`); `IdentityEncoding.cs:50-52` parent scan | 3 | `EntityInterceptorPipeline.Mutations.cs:1471` and `RelationshipQueryExecutor.cs:57` reflect per call |
| Serializer options | `EntityJsonSerialization.DocumentOptions` (`:21`); Mongo x2 (`:50-72`); CouchDb (`:40`); Couchbase static (`:37`); DynamoDb (`:38`); `EntityObjectCodec` (`RelationalManagedMapping.cs:55`); `RelationalStructuredValueCodec.cs:19`; `RelationalColumnCodecs.cs:363`; `Direct/JsonSettings.cs:13` | 9 construction sites (Mongo and CouchDb once per repository, `EntityObjectCodec` once per mapping plan) | no rebuild observed per call; `GetBypassOptions` clones once per `(options, type)` |
| Scope plan | `ScopePlan.For` (`:12`); `DataScopePlan.For` wraps it (`:26`); `ScopeContextPlan` (`:15`); `Mongo/CouchDb` `ScopeFields` copy; `RelationalEntityPlan._structured` | 3 caches, 3 copies | `StorageNameParticleRegistry.Gather` reads `ScopePlan.For` and `dimension.Read()` per call |

## Not found or unsure

- UNSURE U1: whether any `EntityShape` member besides those named has a reader under a differently named receiver (search was by the substring `shape` on the line).
- UNSURE U2: where `DynamoDbEntityPlan` is constructed, and whether it is keyed or bounded.
- UNSURE U3: how `VectorSpaceDeclarationCatalog` keys and bounds `VectorSpacePlan`; only the record and creation sites were read.
- UNSURE U4: the bound of `EntityTypeCatalog` (the class summary says bounded; the code was not read past the field declarations).
- UNSURE U5: whether projection plans from `TryBuildProjection` are cached anywhere above `RelationalRepositoryBase.Queries.cs:130`.
- UNSURE U6: how often `FieldPathResolver.cs:330` runs (it reads dynamic path values; the callers were not traced).
- UNSURE U7: the cost and caching of `RelationalPlanGuard.Validate`, which runs inside every `RelationalCommandPlanner.Plan` call.
- UNSURE U8: whether generator coverage includes every entity (closed generics, nested types, assemblies without the generator); only the emission code was read, so the reflective fallback frequency is unknown.
- UNSURE U9: the other six relational adapters' SQL builders (only Sqlite was read), and the document-id and database or bucket derivation of CouchDb, Couchbase and DynamoDb.
- UNSURE U10: the per-call cost of `AppHost.GetRequiredService`, `DataProviderCatalog.Require` and `DataSourceRegistry.GetPlan` inside `AdapterResolver.Required` (`AdapterResolver.cs:195-211`); not read.
- Not found: a single member list or member-flag table on `EntityShape`; any storage name, member storage name, index name or JSON name stored on the shape; any reader of `EntityShape.StorageBinding`, `DeclaredAdapter` or `DeclaredDataSource`;
  any `Type`-keyed cache in `Koan.Data.Relational`; any measurement (no benchmark or allocation profile was run).
