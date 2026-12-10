using AwesomeAssertions;
using Koan.AI;
using Koan.Data.Abstractions.Annotations;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Work;

public sealed class AiTemplateEgressSpec
{
    public sealed class Address
    {
        public string City { get; set; } = "Lisbon";

        [Privileged]
        public string Street { get; set; } = "NESTED-STREET-VALUE";
    }

    public sealed class Customer
    {
        public string Name { get; set; } = "Ada";

        [Privileged]
        public string Ssn { get; set; } = "SSN-PRIVILEGED-VALUE";

        [Privileged(Wire = WirePolicy.WriteOnly)]
        public string Password { get; set; } = "PASSWORD-WRITEONLY-VALUE";

        [Privileged]
        [AllowClassifiedAi]
        public string Note { get; set; } = "NOTE-ALLOWED-VALUE";

        public Address Home { get; set; } = new();
    }

    [AllowClassifiedAi]
    public sealed class OptedInOwner
    {
        [Privileged]
        public string Secret { get; set; } = "OWNER-ALLOWED-VALUE";

        [Privileged(Wire = WirePolicy.WriteOnly)]
        public string Never { get; set; } = "NEVER-VALUE";
    }

    [Fact]
    public void Serialized_input_omits_privileged_members_including_nested_ones()
    {
        var text = AiTemplateRenderer.FormatInput(new Customer());

        text.Should().Contain("Ada").And.Contain("Lisbon");
        text.Should().NotContain("SSN-PRIVILEGED-VALUE");
        text.Should().NotContain("PASSWORD-WRITEONLY-VALUE");
        text.Should().NotContain("NESTED-STREET-VALUE");
    }

    [Fact]
    public void Allow_classified_ai_keeps_a_privileged_member_but_never_a_write_only_one()
    {
        var text = AiTemplateRenderer.FormatInput(new Customer());
        text.Should().Contain("NOTE-ALLOWED-VALUE");

        var owner = AiTemplateRenderer.FormatInput(new OptedInOwner());
        owner.Should().Contain("OWNER-ALLOWED-VALUE");
        owner.Should().NotContain("NEVER-VALUE");
    }

    [Fact]
    public void Placeholder_template_does_not_substitute_a_privileged_member()
    {
        var rendered = AiTemplateRenderer.Render("Name {Name} ssn {Ssn} pw {Password} note {Note}", new Customer());

        rendered.Should().Contain("Name Ada").And.Contain("note NOTE-ALLOWED-VALUE");
        rendered.Should().NotContain("SSN-PRIVILEGED-VALUE");
        rendered.Should().NotContain("PASSWORD-WRITEONLY-VALUE");
    }

    [Fact]
    public void Template_without_placeholders_appends_only_the_scrubbed_input()
    {
        var rendered = AiTemplateRenderer.Render("Summarize this customer.", new Customer());

        rendered.Should().Contain("Ada");
        rendered.Should().NotContain("SSN-PRIVILEGED-VALUE");
        rendered.Should().NotContain("NESTED-STREET-VALUE");
    }
}
