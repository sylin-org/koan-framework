using Koan.Canon;
using Koan.Canon.Internal;
using Koan.Core.Composition;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Canon.Unit.Specs.Runtime;

public sealed class CanonIntakeSpec
{
    [Fact]
    public async Task Model_override_normalizes_before_canonical_persistence()
    {
        var persistence = new RecordingPersistence();
        var runtime = Runtime(persistence);

        var result = await runtime.Canonize(new OnboardCanon { Email = "  Alice@Example.COM " });

        ((OnboardCanon)persistence.LastCanonical!).Email.Should().Be("alice@example.com");
    }

    [Fact]
    public async Task Gateway_rules_run_after_model_override_in_registration_order()
    {
        var order = new List<string>();
        var modelCalls = new List<string>();
        var persistence = new RecordingPersistence();
        var runtime = Runtime(persistence, () =>
        {
            Person.Canon.OnIntake(p => { order.Add("rule-1"); return p; });
            Person.Canon.OnIntake(p => { order.Add("rule-2"); return p; });
        });

        // The model override records its own pass through a static side channel.
        Person.OverrideOrder = modelCalls;

        await runtime.Canonize(new Person { Email = "p@example.com" });

        // The model override speaks first, then the gateway rules in registration order.
        modelCalls.Should().Equal("model");
        order.Should().Equal("rule-1", "rule-2");
    }

    [Fact]
    public async Task Mutation_style_action_rule_adjusts_fields()
    {
        var persistence = new RecordingPersistence();
        var runtime = Runtime(persistence, () => Person.Canon.OnIntake(p => p.Phone = p.Phone?.Trim()));

        await runtime.Canonize(new Person { Email = "p@example.com", Phone = " +14155550123 " });

        var persisted = persistence.LastCanonical as Person;
        persisted.Should().NotBeNull();
        persisted!.Phone.Should().Be("+14155550123");
    }

    [Fact]
    public async Task Null_return_from_gateway_rule_fails_correctively()
    {
        var runtime = Runtime(new RecordingPersistence(), () => Person.Canon.OnIntake(_ => null!));

        var error = (await runtime.Awaiting(r => r.Canonize(new Person()))
            .Should().ThrowAsync<InvalidOperationException>()).Which;

        error.Message.Should().Contain("returned null").And.Contain("Failed event");
    }

    [Fact]
    public async Task Different_instance_from_gateway_rule_fails_correctively()
    {
        var runtime = Runtime(new RecordingPersistence(), () => Person.Canon.OnIntake(_ => new Person()));

        var error = (await runtime.Awaiting(r => r.Canonize(new Person()))
            .Should().ThrowAsync<InvalidOperationException>()).Which;

        error.Message.Should().Contain("different instance").And.Contain("in place");
    }

    [Fact]
    public async Task Rules_declared_for_one_catalog_never_run_in_a_runtime_built_from_another()
    {
        var declaringRuntime = Runtime(new RecordingPersistence(),
            () => Person.Canon.OnIntake(_ => throw new InvalidOperationException("ran outside its catalog")));

        var act = () => Runtime(new RecordingPersistence()).Canonize(new Person { Email = "p@example.com" });

        await act.Should().NotThrowAsync("a runtime runs only the rules of the catalog it was built with");
        await declaringRuntime.Awaiting(r => r.Canonize(new Person { Email = "p@example.com" }))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("ran outside its catalog");
    }

    [Fact]
    public void A_rule_declared_with_no_host_composing_refuses_and_names_the_model()
    {
        var declare = () => Person.Canon.OnIntake(p => p);

        declare.Should().Throw<InvalidOperationException>()
            .Which.Message.Should().Contain("Person.Canon.OnIntake").And.Contain("AddKoan");
    }


    [Fact]
    public async Task Hygiene_annotations_normalize_arrival_without_a_manual_override()
    {
        // Intake parity with Data.Hygiene: declaring [Trim]/[Lowercase]/[Uppercase] on the model does at
        // intake what the persistence tier does at save — no hand-written OnIntake normalization required.
        var persistence = new RecordingPersistence();
        var runtime = new CanonRuntimeBuilder().UsePersistence(persistence)
            .ConfigurePipeline<AnnotatedCanon>(pipeline => { })
            .Build();

        await runtime.Canonize(new AnnotatedCanon
        {
            Email = "  Alice@Example.COM ",
            Code = " ship-7 ",
            Note = "  keep my padding  ",
        });

        var persisted = (AnnotatedCanon)persistence.LastCanonical!;
        persisted.Email.Should().Be("alice@example.com");
        persisted.Code.Should().Be("SHIP-7");
        persisted.Note.Should().Be("  keep my padding  ", "properties without hygiene annotations are never touched");
    }

    [Fact]
    public async Task Hygiene_runs_after_the_model_override_and_before_composition_rules()
    {
        // Composition rules observe hygiene-normalized values, and an explicit business rule keeps final say
        // over a declarative annotation.
        string? seenByRule = null;
        var gateways = Declared(() => AnnotatedCanon.Canon.OnIntake(p =>
        {
            seenByRule = $"code={p.Code}|email={p.Email}";
            p.Code = p.Code.ToLowerInvariant();   // explicit rule overrides [Uppercase]
            return p;
        }));

        var persistence = new RecordingPersistence();
        var runtime = new CanonRuntimeBuilder().UsePersistence(persistence).UseGateways(gateways)
            .ConfigurePipeline<AnnotatedCanon>(pipeline => { })
            .Build();

        await runtime.Canonize(new AnnotatedCanon { Email = " Alice@Example.COM ", Code = " ship-7 " });

        seenByRule.Should().Be("code=SHIP-7|email=alice@example.com",
            "hygiene sweeps between the model override and composition rules");
        ((AnnotatedCanon)persistence.LastCanonical!).Code.Should().Be("ship-7",
            "an explicit intake rule wins final say over the annotation");
    }

    /// <summary>
    /// Declares canon rules the way a host does, inside a composition, and returns the catalog they joined. A hostless
    /// builder runtime takes it through <see cref="CanonRuntimeBuilder.UseGateways"/>.
    /// </summary>
    internal static CanonGatewayCatalog Declared(Action declare)
    {
        var services = new ServiceCollection();
        using (KoanCompositionScope.Enter(services))
        {
            declare();
        }

        return KoanCompositionScope.Find<CanonGatewayCatalog>(services)
            ?? throw new InvalidOperationException("The declaration added no canon rules.");
    }

    private static CanonRuntime Runtime(RecordingPersistence persistence, Action? declare = null)
    {
        var builder = new CanonRuntimeBuilder().UsePersistence(persistence);
        if (declare is not null)
        {
            builder.UseGateways(Declared(declare));
        }

        builder.ConfigurePipeline<OnboardCanon>(pipeline => { });
        builder.ConfigurePipeline<Person>(pipeline => { });
        return (CanonRuntime)builder.Build();
    }

    private sealed class RecordingPersistence : ICanonPersistence
    {
        public object? LastCanonical { get; private set; }

        public Task<TModel?> GetCanonical<TModel>(string canonicalId, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
            => Task.FromResult<TModel?>(null);

        public Task<TModel> PersistCanonical<TModel>(TModel entity, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
        {
            LastCanonical = entity;
            return Task.FromResult(entity);
        }

        public Task<CanonStage<TModel>> PersistStage<TModel>(CanonStage<TModel> stage, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
            => Task.FromResult(stage);

        public Task<CanonIndex?> GetIndex(string entityType, string key, CancellationToken cancellationToken)
            => Task.FromResult<CanonIndex?>(null);

        public Task UpsertIndex(CanonIndex index, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    public sealed class OnboardCanon : CanonEntity
    {
        [MatchKey]
        public string Email { get; set; } = "";

        public override void OnIntake()
        {
            Email = Email.Trim().ToLowerInvariant();
            base.OnIntake();
        }
    }

    public sealed class Person : CanonEntity
    {
        [MatchKey]
        public string Email { get; set; } = "";

        public string? Phone { get; set; }

        /// Static side-channel for ordering assertions without coupling to rule closures.
        public static List<string>? OverrideOrder { get; set; }

        public override void OnIntake()
        {
            OverrideOrder?.Add("model");
            base.OnIntake();
        }
    }

    /// <summary>Declares hygiene annotations on identity-ish tokens but NO manual OnIntake normalization —
    /// the intake sweep must do the preparation (intake parity with Data.Hygiene).</summary>
    public sealed class AnnotatedCanon : CanonEntity
    {
        [MatchKey]
        [Trim, Lowercase]
        public string Email { get; set; } = "";

        [Trim, Uppercase]
        public string Code { get; set; } = "";

        public string Note { get; set; } = "";
    }
}
