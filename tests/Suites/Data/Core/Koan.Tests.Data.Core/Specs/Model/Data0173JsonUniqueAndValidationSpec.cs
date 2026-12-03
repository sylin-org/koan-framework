using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Core.Json;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Model;

public sealed class Data0173JsonUniqueAndValidationSpec
{
    [Fact]
    public void IgnoreStorage_and_NotMapped_are_excluded_from_document_serialization_while_wire_json_preserves_them()
    {
        var entity = new DocumentWithTransientFields
        {
            Id = "doc-1",
            Title = "Persisted",
            ComputedCache = "transient-ignore-storage",
            UiHint = "transient-not-mapped",
        };

        var storedJson = EntityJsonSerialization.SerializeDocument(entity);
        var storedObj = JsonNode.Parse(storedJson)!.AsObject();
        storedObj.ContainsKey("title").Should().BeTrue();
        storedObj.ContainsKey("computedCache").Should().BeFalse("[IgnoreStorage] must not be persisted in document JSON");
        storedObj.ContainsKey("uiHint").Should().BeFalse("[NotMapped] must not be persisted in document JSON");

        var injected = new JsonObject
        {
            ["id"] = "doc-1",
            ["title"] = "Persisted",
            ["computedCache"] = "tampered",
            ["uiHint"] = "tampered",
        };
        var restored = (DocumentWithTransientFields)EntityJsonSerialization.Materialize(injected, typeof(DocumentWithTransientFields));
        restored.Title.Should().Be("Persisted");
        restored.ComputedCache.Should().BeNull("[IgnoreStorage] must not hydrate from stored document JSON");
        restored.UiHint.Should().BeNull("[NotMapped] must not hydrate from stored document JSON");

        var wireJson = JsonSerializer.Serialize(entity, KoanJson.WireOptions);
        var wireObj = JsonNode.Parse(wireJson)!.AsObject();
        wireObj["computedCache"]?.GetValue<string>().Should().Be("transient-ignore-storage");
        wireObj["uiHint"]?.GetValue<string>().Should().Be("transient-not-mapped");
    }

    [Fact]
    public void Unique_attribute_compiles_property_composite_and_class_level_indexes_and_skips_identifier()
    {
        var indexes = Koan.Data.Core.Model.EntityDescriptor.For(typeof(UniqueAccount)).Indexes;

        indexes.Should().Contain(ix => ix.Unique && !ix.IsPrimaryKey && ix.Properties.Count == 1 && ix.Properties[0].Name == nameof(UniqueAccount.Email));
        indexes.Should().Contain(ix =>
            ix.Unique
            && !ix.IsPrimaryKey
            && ix.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(UniqueAccount.TenantCode), nameof(UniqueAccount.Slug) }));
        indexes.Should().Contain(ix =>
            ix.Unique
            && !ix.IsPrimaryKey
            && ix.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(UniqueAccount.Region), nameof(UniqueAccount.Handle) }));

        // Single-property [Unique] on [Identifier] is covered by PK and must not emit a duplicate secondary index.
        indexes.Where(ix => !ix.IsPrimaryKey && ix.Properties.Count == 1 && ix.Properties[0].Name == nameof(UniqueAccount.Id))
            .Should().BeEmpty();
    }

    [Fact]
    public async Task Command_Send_translates_UniqueValueConflictException_to_Refused_and_rolls_back_hold()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(
            includeSqlite: true,
            extraSettings: new Dictionary<string, string?> { ["Koan:Data:Sources:Default:Adapter"] = "sqlite" });

        await new UniqueAccount
        {
            Email = "ada@example.com",
            TenantCode = "t1",
            Slug = "ada",
            Region = "us",
            Handle = "ada-1",
        }.Save();

        // Direct Save() keeps throwing UniqueValueConflictException for data conformance.
        var direct = () => new UniqueAccount
        {
            Email = "ada@example.com",
            TenantCode = "t1",
            Slug = "ada-2",
            Region = "us",
            Handle = "ada-2",
        }.Save();
        await direct.Should().ThrowAsync<UniqueValueConflictException>();

        // ICommand<T>.Send() catches UniqueValueConflictException, returns Outcome.Refused("unique-value"), and rolls back prior writes.
        var outcome = await new CreateAccountWithNoteCommand("ada@example.com", "rolled-back-note")
            .Send()
            .WaitAsync(TimeSpan.FromSeconds(30));

        var refused = outcome.Should().BeOfType<Outcome<UniqueAccount>.Refused>().Which;
        refused.Reason.Kind.Should().Be(ReasonKind.Conflict);
        refused.Reason.Word.Should().Be(UniqueValueConflictException.FailureCode);
        (await TodoEntity.Query(t => t.Title == "rolled-back-note")).Should().BeEmpty("the held command rolls back prior writes on unique-value conflict");
    }

    [Fact]
    public async Task Multi_field_validation_aggregates_DataAnnotations_IValidatableObject_and_Lifecycle_Rules()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(configureServices: _ =>
            ValidatedSignup.Lifecycle
                .Rule(x => x.EndDay >= x.StartDay, "EndDay must be on or after StartDay.")
                .Rule(x => x.Code, x => !string.Equals(x.Code, "ZZ-999", StringComparison.Ordinal), "Code ZZ-999 is reserved."));
        using var partition = runtime.UsePartition($"val-{Guid.CreateVersion7():n}");

        // Rule-only lifecycle must not mark HasUpsert true.
        var lifecyclePlan = runtime.Services.GetRequiredService<EntityLifecyclePlan<ValidatedSignup>>();
        lifecyclePlan.HasUpsert.Should().BeFalse();
        lifecyclePlan.HandlerCounts["rule"].Should().Be(2);

        // Single-field failure keeps Reason.Field populated and Reason.Errors null for backward compatibility.
        var singleInvalid = () => new ValidatedSignup
        {
            Name = "Ada",
            Email = "not-an-email",
            Code = "AA-100",
            Quantity = 5,
            StartDay = 1,
            EndDay = 2,
        }.Save();
        var singleRefusal = (await singleInvalid.Should().ThrowAsync<Refusal>()).Which;
        singleRefusal.Reason.Kind.Should().Be(ReasonKind.Invalid);
        singleRefusal.Reason.Field.Should().Be("email");
        singleRefusal.Reason.Errors.Should().BeNull();

        // Multi-field failure aggregates all DataAnnotations, IValidatableObject, and Lifecycle.Rule failures.
        var multiInvalid = () => new ValidatedSignup
        {
            Name = "Ada",
            Email = "bad-email",
            Code = "bad",
            Quantity = 200,
            StartDay = 10,
            EndDay = 5,
            ConfirmEmail = "different@example.com",
        }.Save();

        var multiRefusal = (await multiInvalid.Should().ThrowAsync<Refusal>()).Which;
        multiRefusal.Reason.Kind.Should().Be(ReasonKind.Invalid);
        multiRefusal.Reason.Field.Should().BeNull();
        multiRefusal.Reason.Errors.Should().NotBeNull();
        var errors = multiRefusal.Reason.Errors!;
        errors.Should().ContainKey("email");
        errors.Should().ContainKey("code_wire");
        errors.Should().ContainKey("quantity");
        errors.Should().ContainKey("confirmEmail");
        errors.Should().ContainKey("");
        errors[""].Should().Contain("EndDay must be on or after StartDay.");

        // Multiple messages on the same field also return Reason.Errors.
        var reservedCode = () => new ValidatedSignup
        {
            Name = "Ada",
            Email = "ada@example.com",
            ConfirmEmail = "ada@example.com",
            Code = "ZZ-999",
            Quantity = 5,
            StartDay = 1,
            EndDay = 2,
        }.Save();
        var ruleRefusal = (await reservedCode.Should().ThrowAsync<Refusal>()).Which;
        ruleRefusal.Reason.Field.Should().Be("code_wire");
        ruleRefusal.Reason.Text.Should().Be("Code ZZ-999 is reserved.");

        // Sequential host isolation: a new host without Lifecycle.Rule allows EndDay < StartDay if DataAnnotations pass.
        await using var secondHost = await DataCoreRuntimeFixture.Create();
        using var secondPartition = secondHost.UsePartition($"val2-{Guid.CreateVersion7():n}");
        var allowed = await new ValidatedSignup
        {
            Name = "Ada",
            Email = "ada@example.com",
            ConfirmEmail = "ada@example.com",
            Code = "ZZ-999",
            Quantity = 5,
            StartDay = 10,
            EndDay = 5,
        }.Save();
        (await ValidatedSignup.Get(allowed.Id)).Should().NotBeNull();
    }

    [Fact]
    public async Task IValidatedEntity_aggregates_with_DataAnnotations()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        using var partition = runtime.UsePartition($"val-ent-{Guid.CreateVersion7():n}");

        var invalid = () => new DomainValidatedOrder { Email = "bad", Sku = "BLOCKED" }.Save();
        var refusal = (await invalid.Should().ThrowAsync<Refusal>()).Which;

        refusal.Reason.Errors.Should().NotBeNull();
        refusal.Reason.Errors!.Should().ContainKey("email");
        refusal.Reason.Errors!.Should().ContainKey("sku");
    }

    private sealed class DocumentWithTransientFields : Entity<string>
    {
        [Identifier] public override string Id { get; set; } = default!;
        public string Title { get; set; } = "";
        [IgnoreStorage] public string? ComputedCache { get; set; }
        [NotMapped] public string? UiHint { get; set; }
    }

    [DataAdapter("sqlite")]
    [StorageName("data0173_unique_accounts")]
    [Unique(Fields = [nameof(Region), nameof(Handle)])]
    private sealed class UniqueAccount : Entity<string>
    {
        [Identifier]
        [Unique]
        public override string Id { get; set; } = default!;

        [Unique]
        public string Email { get; set; } = "";

        [Unique(Group = "tenant_slug", Order = 0)]
        public string TenantCode { get; set; } = "";

        [Unique(Group = "tenant_slug", Order = 1)]
        public string Slug { get; set; } = "";

        public string Region { get; set; } = "";
        public string Handle { get; set; } = "";
    }

    private sealed record CreateAccountWithNoteCommand(string Email, string NoteTitle) : ICommand<UniqueAccount>
    {
        public async Task<Outcome<UniqueAccount>> Run(CancellationToken ct)
        {
            await new TodoEntity { Title = NoteTitle }.Save(ct);
            var account = await new UniqueAccount
            {
                Email = Email,
                TenantCode = "t2",
                Slug = "dup",
                Region = "eu",
                Handle = "dup-1",
            }.Save(ct);
            return new Outcome<UniqueAccount>.Done(account);
        }
    }

    private sealed class ValidatedSignup : Entity, IValidatableObject
    {
        [Required]
        public string Name { get; set; } = "";

        [EmailAddress]
        public string Email { get; set; } = "";

        public string? ConfirmEmail { get; set; }

        [JsonPropertyName("code_wire")]
        [RegularExpression(@"^[A-Z]{2}-\d{3}$")]
        public string Code { get; set; } = "AA-001";

        [Range(1, 100)]
        public int Quantity { get; set; } = 1;

        public int StartDay { get; set; }
        public int EndDay { get; set; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (ConfirmEmail is not null && !string.Equals(Email, ConfirmEmail, StringComparison.OrdinalIgnoreCase))
            {
                yield return new ValidationResult("ConfirmEmail must match Email.", [nameof(ConfirmEmail)]);
            }
        }
    }

    private sealed class DomainValidatedOrder : Entity, IValidatedEntity
    {
        [EmailAddress]
        public string Email { get; set; } = "";

        public string Sku { get; set; } = "";

        public void Validate()
        {
            if (string.Equals(Sku, "BLOCKED", StringComparison.OrdinalIgnoreCase))
                throw new Refusal(Reason.Invalid("sku", "SKU is blocked."));
        }
    }
}
