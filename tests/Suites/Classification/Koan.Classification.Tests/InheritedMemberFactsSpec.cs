using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Xunit;

namespace Koan.Classification.Tests;

/// <summary>
/// SEC-0047: one inheritance law for member access metadata, strictest wins. An override keeps what the property it
/// overrides declared, a restated declaration never loosens it, and an Entity member's flags, its policy and the policy
/// any other reader resolves are one fold.
/// </summary>
public sealed class InheritedMemberFactsSpec
{
    public class Declared
    {
        [Pii] public virtual string Email { get; set; } = "";
        [Privileged(Wire = WirePolicy.Redact)] public virtual string Note { get; set; } = "";
        [Secret] public virtual string Token { get; set; } = "";
        [IgnoreStorage] public virtual string Scratch { get; set; } = "";
    }

    public sealed class Restated : Declared
    {
        [Privileged] public override string Email { get; set; } = "";
        [Privileged] public override string Note { get; set; } = "";
        [Pii] public override string Token { get; set; } = "";
        public override string Scratch { get; set; } = "";
    }

    public abstract class InheritedPatientBase : Entity
    {
        [Pii] public virtual string Email { get; set; } = "";
        [Privileged(Wire = WirePolicy.Redact)] public virtual string Note { get; set; } = "";
        [Secret] public virtual string Token { get; set; } = "";
    }

    public sealed class InheritedPatient : InheritedPatientBase
    {
        [Privileged] public override string Email { get; set; } = "";
        [Privileged] public override string Note { get; set; } = "";
        [Pii] public override string Token { get; set; } = "";
    }

    public class HiddenDeclared
    {
        [Pii] public string Ssn { get; set; } = "";
        [Secret] public string Token { get; set; } = "";
        [IgnoreStorage] public string Scratch { get; set; } = "";
    }

    public sealed class Hiding : HiddenDeclared
    {
        public new string Ssn { get; set; } = "";
        [Privileged] public new string Token { get; set; } = "";
        public new string Scratch { get; set; } = "";
    }

    public abstract class HiddenPatientBase : Entity
    {
        [Pii] public string Ssn { get; set; } = "";
        [Secret] public string Token { get; set; } = "";
    }

    public sealed class HidingPatient : HiddenPatientBase
    {
        public new string Ssn { get; set; } = "";
        [Privileged] public new string Token { get; set; } = "";
    }

    [Fact]
    public void A_member_that_hides_a_sensitive_base_member_keeps_its_sensitivity()
    {
        var ssn = HidingFacts(nameof(Hiding.Ssn)).Policy;
        ssn.IsPrivileged.Should().BeTrue("a new member under the same field name does not drop what its base declared");
        ssn.EncryptAtRest.Should().BeTrue();
        ssn.Category.Should().Be(ClassificationCategory.Pii);

        var token = HidingFacts(nameof(Hiding.Token)).Policy;
        token.Wire.Should().Be(WirePolicy.WriteOnly, "the hidden [Secret] stays write-only under a looser [Privileged]");
        token.IsNeverForAi.Should().BeTrue();

        HidingFacts(nameof(Hiding.Scratch)).IsIgnored
            .Should().BeFalse("whether the new member is stored is its own declaration; only sensitivity carries across hiding");
    }

    [Fact]
    public void An_entity_member_that_hides_a_sensitive_base_member_keeps_its_sensitivity_on_the_descriptor()
    {
        var descriptor = EntityDescriptor.For(typeof(HidingPatient));

        var ssn = descriptor.RequireMember(nameof(HidingPatient.Ssn));
        ssn.Property.DeclaringType.Should().Be(typeof(HidingPatient));
        ssn.Policy.EncryptAtRest.Should().BeTrue();
        ssn.Has(EntityMemberFlags.Classified).Should().BeTrue();
        ssn.Policy.Should().Be(FieldPolicy.Resolve(ssn.Property), "the descriptor and a reflected reader agree");

        var token = descriptor.RequireMember(nameof(HidingPatient.Token));
        token.Policy.Wire.Should().Be(WirePolicy.WriteOnly);
        token.Policy.Should().Be(FieldPolicy.Resolve(token.Property));
    }

    private static MemberFacts HidingFacts(string member)
        => MemberFacts.Of(typeof(Hiding).GetProperty(member, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)!);

    [Fact]
    public void An_override_that_restates_a_looser_declaration_keeps_the_strictest_one_its_base_made()
    {
        var email = Policy(nameof(Restated.Email));
        email.IsPrivileged.Should().BeTrue();
        email.EncryptAtRest.Should().BeTrue("[Pii] on the overridden property still encrypts it");
        email.Category.Should().Be(ClassificationCategory.Pii);

        Policy(nameof(Restated.Note)).Wire.Should().Be(WirePolicy.Redact, "a restated [Privileged] does not reopen the wire");
        Policy(nameof(Restated.Note)).MayLeave(Egress.Wire).Should().BeFalse();

        var token = Policy(nameof(Restated.Token));
        token.Wire.Should().Be(WirePolicy.WriteOnly, "[Secret] on the base stays write-only under a restated [Pii]");
        token.IsNeverForAi.Should().BeTrue();

        MemberFacts.Of(typeof(Restated).GetProperty(nameof(Restated.Scratch))!).IsIgnored
            .Should().BeTrue("an override of an unstored property is not stored either");
    }

    [Fact]
    public void An_entity_members_flags_and_policy_are_the_same_fold_any_other_reader_resolves()
    {
        var descriptor = EntityDescriptor.For(typeof(InheritedPatient));

        foreach (var name in new[] { nameof(InheritedPatient.Email), nameof(InheritedPatient.Note), nameof(InheritedPatient.Token) })
        {
            var member = descriptor.RequireMember(name);
            member.Policy.Should().Be(FieldPolicy.Resolve(member.Property), "the descriptor and a reflected reader agree on {0}", name);
            member.Has(EntityMemberFlags.Privileged).Should().Be(member.Policy.IsPrivileged);
            member.Has(EntityMemberFlags.Classified).Should().Be(member.Policy.EncryptAtRest);
        }

        var email = descriptor.RequireMember(nameof(InheritedPatient.Email));
        email.Policy.EncryptAtRest.Should().BeTrue();
        email.Has(EntityMemberFlags.Classified).Should().BeTrue();
        descriptor.RequireMember(nameof(InheritedPatient.Note)).Policy.Wire.Should().Be(WirePolicy.Redact);
        descriptor.RequireMember(nameof(InheritedPatient.Token)).Policy.Wire.Should().Be(WirePolicy.WriteOnly);
    }

    private static FieldPolicy Policy(string member)
        => FieldPolicy.Resolve(typeof(Restated).GetProperty(member)!);
}
