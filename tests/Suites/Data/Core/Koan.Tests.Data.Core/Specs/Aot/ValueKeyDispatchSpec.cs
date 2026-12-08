using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Axes;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Mapping.Runtime;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Relationships;
using Koan.Data.Core.Scope;
using Koan.Tests.Data.Core.Support;
using Koan.Tests.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Aot;

/// <summary>
/// ARCH-0150 (v2.1 WP-S2): every Data.Core path that once closed a generic method or type over an Entity's key type at
/// run time now reaches the key-typed surface through the Entity's generated operations. JIT always has the native code
/// a closed generic needs, so these specs cannot reproduce NativeAOT's missing-code failure (aot-verify proves that);
/// they prove each rerouted path still behaves for value-type keys (<see cref="Guid"/>, <see cref="long"/>), and the
/// preflight spec proves a missing-code failure is refused rather than passed.
/// </summary>
[Collection(nameof(ValueKeyDispatchSpec))]
[CollectionDefinition(nameof(ValueKeyDispatchSpec), DisableParallelization = true)]
public sealed class ValueKeyDispatchSpec
{
    private sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    // --- [Parent] edges: a Guid-keyed parent with long-keyed children ---

    [DataAdapter("inmemory")]
    public sealed class AotFolder : Entity<Guid>
    {
        public string Name { get; set; } = "";
    }

    [DataAdapter("inmemory")]
    public sealed class AotRestrictedFile : Entity<long>
    {
        [Parent<AotFolder>(OnDelete = DeleteBehavior.Restrict)]
        public Guid FolderId { get; set; }
    }

    [DataAdapter("inmemory")]
    public sealed class AotCascadedNote : Entity<long>
    {
        [Parent<AotFolder>(OnDelete = DeleteBehavior.Cascade)]
        public Guid FolderId { get; set; }

        public string Text { get; set; } = "";
    }

    [DataAdapter("inmemory")]
    public sealed class AotNullifiedLog : Entity<long>
    {
        [Parent<AotFolder>(OnDelete = DeleteBehavior.SetNull)]
        public Guid? FolderId { get; set; }

        public string Message { get; set; } = "";
    }

    // --- [Ttl] on a Guid key ---

    [DataAdapter("inmemory")]
    public sealed class AotGuidToken : Entity<Guid>
    {
        [Ttl]
        [ExpiresAfter("30m")]
        public DateTimeOffset ExpiresAt { get; set; }

        public string Token { get; set; } = "";
    }

    // --- an Entity family on a Guid key (variant view) ---

    public class AotShapeRoot : Entity<Guid>
    {
        public string Name { get; set; } = "";
    }

    public sealed class AotCircle : AotShapeRoot
    {
        public double Radius { get; set; }
    }

    // --- boot pre-flight fixtures on Guid keys ---

    [DataAdapter(NonIsolatingFakeAdapterFactory.ProviderId)]
    public sealed class AotLeakyNote : Entity<Guid>
    {
        public string Title { get; set; } = "";
    }

    [DataAdapter("inmemory")]
    public sealed class AotMissingCodeNote : Entity<Guid>
    {
        public string Title { get; set; } = "";
    }

    [DataAdapter("inmemory")]
    public sealed class AotHiccupNote : Entity<Guid>
    {
        public string Title { get; set; } = "";
    }

    private sealed class PreflightProbeContributor : IReadFilterContributor
    {
        public Filter? ReadFilter(Koan.Data.Core.Pipeline.ReadScopeInput input)
        {
            if (input.Entity.EntityType == typeof(AotLeakyNote))
                return Filter.On(FieldPath.Of(nameof(AotLeakyNote.Title)), FilterOperator.Ne, FilterValue.Of("hidden"));
            if (input.Entity.EntityType == typeof(AotMissingCodeNote))
                throw new NotSupportedException("'AotMissingCodeNote' is missing native code (simulated NativeAOT failure).");
            if (input.Entity.EntityType == typeof(AotHiccupNote))
                throw new InvalidOperationException("A contributor references a managed field that is not registered yet.");
            return null;
        }

        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
    }

    private sealed class KeyTypeProbe : IEntityKeyVisitor<(Type Entity, Type Key)>
    {
        public (Type Entity, Type Key) Visit<TEntity, TKey>()
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => (typeof(TEntity), typeof(TKey));
    }

    [Fact]
    public async Task Parent_edges_Restrict_Cascade_SetNull_and_relationship_loads_dispatch_on_value_keys()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        using var partition = runtime.UsePartition();

        var folder = await Data<AotFolder, Guid>.Upsert(new AotFolder { Id = Guid.CreateVersion7(), Name = "root" });
        var restricted = await Data<AotRestrictedFile, long>.Upsert(new AotRestrictedFile { Id = 11, FolderId = folder.Id });
        await Data<AotCascadedNote, long>.Upsert(new AotCascadedNote { Id = 21, FolderId = folder.Id, Text = "one" });
        await Data<AotCascadedNote, long>.Upsert(new AotCascadedNote { Id = 22, FolderId = folder.Id, Text = "two" });
        await Data<AotNullifiedLog, long>.Upsert(new AotNullifiedLog { Id = 31, FolderId = folder.Id, Message = "kept" });

        // Relationship loading: the child's generated operations close the (parent, child) pair.
        var notes = await folder.GetChildren<AotCascadedNote>();
        notes.Select(static note => note.Id).Should().BeEquivalentTo(new[] { 21L, 22L });
        var graph = await folder.Relatives();
        graph.Children[nameof(AotCascadedNote)][nameof(AotCascadedNote.FolderId)].Should().HaveCount(2);
        graph.Children[nameof(AotNullifiedLog)][nameof(AotNullifiedLog.FolderId)].Should().ContainSingle();

        // Restrict runs first and refuses while a long-keyed child exists.
        var refused = () => Data<AotFolder, Guid>.Delete(folder.Id);
        (await refused.Should().ThrowAsync<Refusal>()).Which.Reason.Word.Should().Be("has-children");
        (await Data<AotCascadedNote, long>.Get(21L)).Should().NotBeNull("Restrict ran before Cascade");

        (await Data<AotRestrictedFile, long>.Delete(restricted.Id)).Should().BeTrue();
        (await Data<AotFolder, Guid>.Delete(folder.Id)).Should().BeTrue();

        (await Data<AotCascadedNote, long>.Get(21L)).Should().BeNull("Cascade deleted the long-keyed child");
        (await Data<AotCascadedNote, long>.Get(22L)).Should().BeNull("Cascade deleted the long-keyed child");
        var log = await Data<AotNullifiedLog, long>.Get(31L);
        log.Should().NotBeNull();
        log!.FolderId.Should().BeNull("SetNull cleared the foreign key of the long-keyed child");
    }

    [Fact]
    public async Task Ttl_purge_reaches_a_Guid_keyed_repository_through_the_entity_shape()
    {
        var start = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new MutableTimeProvider(start);
        await using var runtime = await DataCoreRuntimeFixture.Create(
            configureServices: services => services.AddSingleton<TimeProvider>(clock));
        using var partition = runtime.UsePartition();

        await new AotGuidToken { Token = "a" }.Save();
        await new AotGuidToken { Token = "b" }.Save();
        clock.Advance(TimeSpan.FromMinutes(31));

        var data = runtime.Services.GetRequiredService<IDataService>();
        var repository = EntityOperations.For(typeof(AotGuidToken)).GetRepositoryUntyped(data);
        repository.Should().BeAssignableTo<IDataRepository<AotGuidToken, Guid>>();
        var purgeable = repository.Should().BeAssignableTo<ITtlPurgeableRepository>().Subject;
        (await purgeable.PurgeExpired(clock.GetUtcNow(), 100, CancellationToken.None)).Should().Be(2);

        // The background service takes the same shape route; nothing is left to purge for this entity.
        var service = runtime.Services.GetRequiredService<TtlPurgeService>();
        await service.PurgeOnce();
        (await purgeable.PurgeExpired(clock.GetUtcNow(), 100, CancellationToken.None)).Should().Be(0);
    }

    [Fact]
    public async Task Ttl_purge_stops_once_for_a_failure_that_cannot_heal_and_retries_a_transient_one()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        var service = runtime.Services.GetRequiredService<TtlPurgeService>();

        var missingCodeCalls = 0;
        Func<CancellationToken, Task<long>> missingCode = _ =>
        {
            missingCodeCalls++;
            throw new NotSupportedException("'AotGuidToken' is missing native code (simulated NativeAOT failure).");
        };
        (await service.PurgeEntity(typeof(AotGuidToken), missingCode, CancellationToken.None)).Should().Be(0);
        (await service.PurgeEntity(typeof(AotGuidToken), missingCode, CancellationToken.None)).Should().Be(0);
        missingCodeCalls.Should().Be(1, "a missing-code failure never heals, so the purge stops for that Entity");
        service.IsStopped(typeof(AotGuidToken)).Should().BeTrue();

        var hiccups = 0;
        Func<CancellationToken, Task<long>> hiccup = _ =>
        {
            hiccups++;
            throw new InvalidOperationException("The store is briefly unavailable.");
        };
        await service.PurgeEntity(typeof(AotFolder), hiccup, CancellationToken.None);
        await service.PurgeEntity(typeof(AotFolder), hiccup, CancellationToken.None);
        hiccups.Should().Be(2, "a transient failure is retried on the next interval");
        service.IsStopped(typeof(AotFolder)).Should().BeFalse();
    }

    [Fact]
    public async Task A_Guid_keyed_variant_view_and_its_root_diagnostics_close_through_the_root_operations()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = NonIsolatingFakeAdapterFactory.ProviderId
            })
            .Build();
        var registrations = new ServiceCollection();
        registrations.AddSingleton<IConfiguration>(configuration);
        registrations.AddKoanDataCore();
        registrations.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory, NonIsolatingFakeAdapterFactory>();

        using var services = registrations.BuildServiceProvider();
        var data = services.GetRequiredService<IDataService>();
        var variant = data.GetRepository<AotCircle, Guid>();
        var circle = new AotCircle { Id = Guid.CreateVersion7(), Name = "c", Radius = 2.5 };

        await variant.Upsert(circle);
        (await variant.Get(circle.Id)).Should().BeSameAs(circle);
        // The variant is inspected on its root's route, through the root's generated operations.
        data.GetScopeDiagnostics<AotCircle, Guid>().AdapterName.Should().StartWith("NonIsolatingFakeStore");
    }

    [Fact]
    public async Task Boot_preflight_dispatches_Guid_keys_and_refuses_a_missing_code_failure_instead_of_passing_it()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(
            configureServices: services => services.AddSingleton<IReadFilterContributor>(new PreflightProbeContributor()));

        var skipped = new List<DataAxisSkippedEntity>();
        var leaks = DataAxisPreflight.DetectLeaks(runtime.Services, skipped);

        // A real leak on a Guid key: the diagnostic was resolved through the entity's generated operations.
        leaks.Should().Contain(leak => leak.Entity == typeof(AotLeakyNote) &&
                                       leak.Adapter != DataAxisPreflight.UnevaluatedAdapter);
        // Missing native code is never skipped: it is a leak Production refuses.
        leaks.Should().ContainSingle(leak => leak.Entity == typeof(AotMissingCodeNote))
            .Which.Adapter.Should().Be(DataAxisPreflight.UnevaluatedAdapter);
        skipped.Should().NotContain(skip => skip.Entity == typeof(AotMissingCodeNote));
        // An ordinary evaluation hiccup stays a skip (the runtime fail-closed backstops it) but is reported, never silent.
        leaks.Should().NotContain(leak => leak.Entity == typeof(AotHiccupNote));
        skipped.Should().ContainSingle(skip => skip.Entity == typeof(AotHiccupNote))
            .Which.Error.Should().BeOfType<InvalidOperationException>();

        var adapter = DataAxis.Explain(runtime.Services, typeof(AotLeakyNote)).Adapter;
        adapter.Should().NotBeNull("DataAxis.Explain resolves the Guid-keyed diagnostic through the entity shape");
        adapter!.IsolationSatisfied.Should().BeFalse();
    }

    [Fact]
    public void Missing_runtime_code_is_recognized_through_wrapping_exceptions()
    {
        DataAxisPreflight.IsMissingRuntimeCode(new NotSupportedException()).Should().BeTrue();
        DataAxisPreflight.IsMissingRuntimeCode(new MissingMethodException()).Should().BeTrue();
        DataAxisPreflight.IsMissingRuntimeCode(new TypeLoadException()).Should().BeTrue();
        DataAxisPreflight.IsMissingRuntimeCode(
            new TypeInitializationException("X", new NotSupportedException())).Should().BeTrue();
        DataAxisPreflight.IsMissingRuntimeCode(
            new AggregateException(new InvalidOperationException(), new NotSupportedException())).Should().BeTrue();
        DataAxisPreflight.IsMissingRuntimeCode(new InvalidOperationException()).Should().BeFalse();
    }

    [Fact]
    public async Task Key_erased_hooks_parse_resolve_and_visit_without_naming_the_key()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        var folderShape = EntityOperations.For(typeof(AotFolder));
        var noteShape = EntityOperations.For(typeof(AotCascadedNote));
        var id = Guid.CreateVersion7();

        var folder = EntityDescriptor.For(typeof(AotFolder));
        var note = EntityDescriptor.For(typeof(AotCascadedNote));
        folder.ParseKey(id.ToString()).Should().Be(id);
        folder.ParseKey((object)id).Should().Be(id);
        note.ParseKey("42").Should().Be(42L);
        note.ParseKey((object)42).Should().Be(42L);
        var malformed = () => folder.ParseKey("not-a-guid");
        malformed.Should().Throw<FormatException>().WithMessage("*AotFolder*Guid*");

        folderShape.Accept(new KeyTypeProbe()).Should().Be((typeof(AotFolder), typeof(Guid)));
        noteShape.Accept(new KeyTypeProbe()).Should().Be((typeof(AotCascadedNote), typeof(long)));

        var data = runtime.Services.GetRequiredService<IDataService>();
        noteShape.GetRepositoryUntyped(data).Should().BeAssignableTo<IDataRepository<AotCascadedNote, long>>();

        // A single-generic surface reads the transition capability without naming the Guid key (DATA-0184 on HTTP/MCP).
        using var partition = runtime.UsePartition();
        EntityOperations<AotFolder>.SupportsConditionalReplace.Should()
            .Be(Data<AotFolder, Guid>.Capabilities.ConditionalReplace)
            .And.BeTrue("InMemory replaces a row atomically under a guard");
    }

    [Fact]
    public void Reflective_operations_fallback_is_refused_for_a_value_key_without_dynamic_code()
    {
        var refusal = EntityOperations.RefuseReflectiveOperations(typeof(AotFolder), typeof(Guid), dynamicCodeSupported: false);
        refusal.Should().NotBeNull();
        refusal!.Message.Should().Contain("AotFolder").And.Contain("Koan.Core.Registry.Generators")
            .And.Contain("EntityDescriptor.Register<TEntity, TKey>()");

        // The real refusal is what the boot pre-flight classifies as missing runtime code (a leak Production refuses),
        // even as the reflection and type-initializer wrappers a shape constructor failure can arrive in.
        DataAxisPreflight.IsMissingRuntimeCode(refusal!).Should().BeTrue();
        DataAxisPreflight.IsMissingRuntimeCode(new System.Reflection.TargetInvocationException(refusal)).Should().BeTrue();
        DataAxisPreflight.IsMissingRuntimeCode(new TypeInitializationException("X", refusal)).Should().BeTrue();

        EntityOperations.RefuseReflectiveOperations(typeof(AotFolder), typeof(Guid), dynamicCodeSupported: true).Should().BeNull();
        EntityOperations.RefuseReflectiveOperations(typeof(AotLeakyNote), typeof(string), dynamicCodeSupported: false).Should().BeNull(
            "a reference-type key shares canonical code, so the fallback remains available");
    }

    [Fact]
    public void A_value_type_managed_field_serializes_without_a_runtime_Nullable_instantiation()
    {
        var flag = new DataScopeField("flag", "__aot_flag", typeof(bool));
        JsonSerializerOptions Options(IReadOnlyDictionary<string, object?>? managed) => new()
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver
            {
                Modifiers =
                {
                    info =>
                    {
                        if (info.Type == typeof(ManagedProbe))
                            ManagedFieldJsonInjector.Apply(info, [new DataScopeField("flag", "__aot_flag", typeof(bool))], managed);
                    }
                }
            }
        };

        var absent = Options(null);
        var property = absent.GetTypeInfo(typeof(ManagedProbe)).Properties.Single(p => p.Name == flag.StorageName);
        property.PropertyType.IsGenericType.Should().BeFalse("no Nullable<T> is closed over the value type at run time");

        JsonSerializer.Serialize(new ManagedProbe(), absent).Should().NotContain(flag.StorageName,
            "an absent value-type field is skipped without unboxing null");
        var values = new Dictionary<string, object?> { [flag.StorageName] = true };
        JsonSerializer.Serialize(new ManagedProbe(), Options(values)).Should().Contain("\"__aot_flag\":true");
    }

    [Fact]
    public void Value_type_structured_collections_materialize_without_a_runtime_List_instantiation()
    {
        object?[] items = [1, 2, 2];

        StructuredValuePlan.MaterializeValueCollection(typeof(List<int>), typeof(int), items)
            .Should().BeOfType<List<int>>().Which.Should().Equal(1, 2, 2);
        StructuredValuePlan.MaterializeValueCollection(typeof(HashSet<int>), typeof(int), items)
            .Should().BeOfType<HashSet<int>>().Which.Should().BeEquivalentTo(new[] { 1, 2 });
        StructuredValuePlan.MaterializeValueCollection(typeof(IReadOnlyList<int>), typeof(int), items)
            .Should().BeAssignableTo<IReadOnlyList<int>>().Which.Should().Equal(1, 2, 2);
        StructuredValuePlan.MaterializeValueCollection(
                typeof(System.Collections.ObjectModel.ReadOnlyCollection<int>), typeof(int), items)
            .Should().BeOfType<System.Collections.ObjectModel.ReadOnlyCollection<int>>().Which.Should().Equal(1, 2, 2);
    }

    public sealed class ManagedProbe
    {
        public string Id { get; set; } = "probe";
    }
}
