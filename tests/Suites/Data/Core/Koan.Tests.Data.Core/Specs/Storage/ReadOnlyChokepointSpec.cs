using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;

namespace Koan.Tests.Data.Core.Specs.StorageOverlays;

/// <summary>
/// DATA-0183 rule 3 (trap 3): the read-only chokepoint at the top of the Entity pipeline. Every write verb refuses with
/// <see cref="StorageReadOnlyException"/> before it assigns an identity, stamps a field or applies a transform, and a
/// deferred write inside a transaction refuses at the call.
/// </summary>
public sealed class ReadOnlyChokepointSpec
{
    private const string PaddedTitle = "  padded title  ";
    private const string LockedSource = "Locked";

    [Fact]
    public async Task Every_write_verb_refuses_before_touching_the_model()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;

        var model = Fresh();
        await Refused(() => Data<ReadOnlyNote, string>.Upsert(model, ct));
        await Refused(() => Data<ReadOnlyNote, string>.Insert(model, ct: ct));
        await Refused(() => Data<ReadOnlyNote, string>.UpsertMany([model, Fresh()], ct));
        await Refused(() => Data<ReadOnlyNote, string>.Batch().Add(model).Save(ct: ct));
        Untouched(model);

        await Refused(() => Data<ReadOnlyNote, string>.Delete("any-id", ct));
        await Refused(() => Data<ReadOnlyNote, string>.DeleteMany(["any-id"], ct));
        await Refused(() => Data<ReadOnlyNote, string>.RemoveAll(RemoveStrategy.Safe, ct));
        await Refused(() => Data<ReadOnlyNote, string>.DeleteWhere(
            Filter.Eq(nameof(ReadOnlyNote.Title), PaddedTitle), ct: ct));
        await Refused(() => Data<ReadOnlyNote, string>.ReplaceIf(
            new ReadOnlyNote { Id = "replace-id", Title = PaddedTitle },
            note => note.Title == PaddedTitle,
            ct: ct));
        await Refused(() => Data<ReadOnlyNote, string>.Patch(
            new PatchPayload<string>("patch-id", null, null, null, [], null), ct));
        await Refused(() => Data<ReadOnlyNote, string>.Execute<int>(new Instruction(DataInstructions.Clear), ct));

        (await Data<ReadOnlyNote, string>.All(ct)).Should().BeEmpty("a refused write reaches no store");
    }

    [Fact]
    public async Task A_save_deferred_by_a_transaction_refuses_at_the_call()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;
        var model = Fresh();

        using (EntityContext.Transaction("read-only-deferred"))
            await Refused(() => Data<ReadOnlyNote, string>.Upsert(model, ct));

        Untouched(model);
    }

    [Fact]
    public async Task Reads_of_a_read_only_entity_are_served()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;

        (await Data<ReadOnlyNote, string>.Get("absent", ct)).Should().BeNull();
        (await Data<ReadOnlyNote, string>.All(ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_patch_on_an_access_read_only_source_keeps_its_pre_overlay_behaviour()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting($"Koan:Data:Sources:{LockedSource}:Adapter", "inmemory")
            .WithSetting($"Koan:Data:Sources:{LockedSource}:Access", "ReadOnly")
            .ConfigureServices(services => services.AddKoan())
            .StartAsync(TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;

        (await Data<CeilingNote, string>.Patch(
                new PatchPayload<string>("absent-id", null, null, null, [], null), ct))
            .Should().BeNull("the Access ceiling refuses at the write, and a patch of an absent row writes nothing");
        await FluentActions.Awaiting(() => Data<CeilingNote, string>.Upsert(new CeilingNote { Title = PaddedTitle }, ct))
            .Should().ThrowAsync<DataSourcePolicyException>("the ceiling still refuses a write with its own exception");
    }

    private static ReadOnlyNote Fresh() => new() { Title = PaddedTitle };

    private static void Untouched(ReadOnlyNote model)
    {
        model.Id.Should().BeEmpty("a refused write assigns no identity");
        model.Created.Should().Be(default(DateTimeOffset), "a refused write stamps no [Timestamp]");
        model.Title.Should().Be(PaddedTitle, "a refused write applies no [Trim] hygiene");
    }

    private static async Task Refused(Func<Task> write)
    {
        var refusal = (await write.Should().ThrowAsync<StorageReadOnlyException>()).Which;
        refusal.ReasonCode.Should().Be(StoragePolicyCodes.ReadOnlyEntity);
        refusal.Code.Should().Be(StoragePolicyCodes.ReadOnlyRefused);
        refusal.Entity.Should().Be(nameof(ReadOnlyNote));
        refusal.CascadeEntity.Should().BeNull();
        refusal.Message.Should().StartWith($"{StoragePolicyCodes.ReadOnlyRefused}: {nameof(ReadOnlyNote)} is read-only on source 'Default'")
            .And.Contain("[Storage(ReadOnly = true)]")
            .And.Contain("Koan:Data:Sources:Default:ReadOnly=false");
    }

    private static Task<IntegrationHost> StartInMemory()
        => KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .ConfigureServices(services => services.AddKoan())
            .StartAsync(TestContext.Current.CancellationToken);

    [Storage(ReadOnly = true)]
    private sealed class ReadOnlyNote : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = string.Empty;

        [Timestamp]
        public DateTimeOffset Created { get; set; }

        [Trim]
        public string Title { get; set; } = "";
    }

    [DataSource(LockedSource)]
    private sealed class CeilingNote : Entity
    {
        public string Title { get; set; } = "";
    }
}
