using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Transfers;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Pipeline;

/// <summary>DATA-0173: [Trim]/[Lowercase]/[Uppercase] normalize annotated string properties in place via
/// <see cref="StorageWritePlan"/> before validation and field transforms, keeping <see cref="IFieldTransformInspector"/>
/// free of hygiene transforms and skipping exact transfers.</summary>
public sealed class HygieneTransformSpec
{
    private sealed class Person : Entity<string>
    {
        [Identifier] public override string Id { get; set; } = default!;

        [Trim] public string Name { get; set; } = "";

        [Trim, Lowercase] public string Email { get; set; } = "";

        [Uppercase] public string Code { get; set; } = "";

        [Trim] public string? Nickname { get; set; }

        [Lowercase] public int NotAString { get; set; }   // hygiene skips non-strings silently

        [Trim] public string ReadOnly { get; } = "static"; // skipped: no setter

        [Trim] public string Sealed { get; private set; } = "";

        [Lowercase] public string Fixed { get; init; } = "";

        public void Seal(string value) => Sealed = value;

        [Trim]
        public string this[int index]
        {
            get => "";
            set { }
        }
    }

    private sealed class RequiredTrimmedPerson : Entity<string>
    {
        [Identifier] public override string Id { get; set; } = default!;

        [Trim, Required]
        public string Name { get; set; } = "";
    }

    private sealed class Other : Entity<string>
    {
        [Identifier] public override string Id { get; set; } = default!;
        public string Plain { get; set; } = "";
    }

    [Fact]
    public void write_plan_normalizes_trim_and_casing_in_place()
    {
        var plan = StorageWritePlan.Build(typeof(Person));
        var entity = new Person { Id = "p1", Name = "  Ada  ", Email = "  Ada@Example.COM ", Code = "abc", Nickname = null, Fixed = "ABC" };
        entity.Seal("  sealed  ");

        plan.ApplyAll(entity);

        entity.Sealed.Should().Be("sealed", "a private setter is a setter the member table reaches");
        entity.Fixed.Should().Be("abc", "so is an init-only one");

        entity.Name.Should().Be("Ada");
        entity.Email.Should().Be("ada@example.com");
        entity.Code.Should().Be("ABC");
        entity.Nickname.Should().BeNull("null passes through untouched");
        entity.ReadOnly.Should().Be("static");
    }

    [Fact]
    public void empty_strings_pass_through_untouched()
    {
        var plan = StorageWritePlan.Build(typeof(Person));
        var entity = new Person { Id = "p2", Name = "", Email = "", Code = "" };

        plan.ApplyAll(entity);

        entity.Name.Should().Be("");
        entity.Email.Should().Be("");
        entity.Code.Should().Be("");
    }

    [Fact]
    public void exact_transfer_scope_skips_hygiene_write_stamp()
    {
        var plan = StorageWritePlan.Build(typeof(Person));
        var entity = new Person { Id = "p3", Name = "  Ada  ", Email = "  Ada@Example.COM ", Code = "abc" };

        using (TransferFidelityScope.Enter(exact: true))
        {
            plan.ApplyAll(entity);
        }

        entity.Name.Should().Be("  Ada  ");
        entity.Email.Should().Be("  Ada@Example.COM ");
        entity.Code.Should().Be("abc");
    }

    [Fact]
    public async Task pre_validation_trims_whitespace_before_required_check_and_reports_no_field_transforms()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        using var partition = runtime.UsePartition($"hygiene-{Guid.CreateVersion7():n}");

        var inspector = runtime.Services.GetRequiredService<IFieldTransformInspector>();
        inspector.HasTransformsFor(typeof(Person)).Should().BeFalse("built-in hygiene runs as a write stamp, keeping L2 caching enabled");
        inspector.HasTransformsFor(typeof(Other)).Should().BeFalse();

        var whitespaceOnly = new RequiredTrimmedPerson { Name = "   " };
        var act = () => whitespaceOnly.Save();
        var refusal = (await act.Should().ThrowAsync<Refusal>()).Which;
        refusal.Reason.Kind.Should().Be(ReasonKind.Invalid);
        refusal.Reason.Field.Should().Be("name");
        whitespaceOnly.Name.Should().Be("", "hygiene trimmed the value in place before validation ran");

        var valid = new RequiredTrimmedPerson { Name = "  Grace  " };
        await valid.Save();
        valid.Name.Should().Be("Grace");
        (await RequiredTrimmedPerson.Get(valid.Id))!.Name.Should().Be("Grace");
    }
}
