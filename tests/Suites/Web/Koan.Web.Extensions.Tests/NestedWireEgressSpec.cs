using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core.Json;
using Koan.Data.Abstractions.Annotations;
using Koan.Web.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Web.Extensions.Tests;

/// <summary>
/// SEC-0045 §3: the wire serializer asks the wire egress question of every member it reaches. A classified member that
/// may not leave on the wire is redacted when it is nested in an owned object or in a list element, as it is at the top
/// level; its unclassified neighbours are serialized.
/// </summary>
/// <remarks>The view is not an Entity: an Entity declaring <c>[Pii]</c> would refuse this assembly's hosts, which do
/// not reference Koan.Classification (SEC-0045 §1). The wire policy reads the member, so the answer is the same.</remarks>
public sealed class NestedWireEgressSpec
{
    public sealed class ClinicView
    {
        public string Name { get; set; } = "";
        public ClinicViewAddress Address { get; set; } = new();
        public List<ClinicViewContact> Contacts { get; set; } = [];
    }

    public sealed class ClinicViewAddress
    {
        [Pii(Wire = WirePolicy.Redact)] public string Street { get; set; } = "";
        public string City { get; set; } = "";
    }

    public sealed class ClinicViewContact
    {
        [Secret] public string Phone { get; set; } = "";
        public string Label { get; set; } = "";
    }

    [Fact]
    public async Task A_classified_member_nested_in_an_owned_object_and_a_list_element_is_redacted_on_the_wire()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var access = await FieldAccess.Prepare(typeof(ClinicView), services, new ClaimsPrincipal(), TestContext.Current.CancellationToken);
        var options = access.CreateSerializerOptions(KoanJson.CreateWireOptions());

        var json = JsonSerializer.Serialize(new ClinicView
        {
            Name = "Riverside",
            Address = new ClinicViewAddress { Street = "221B Baker Street", City = "London" },
            Contacts = [new ClinicViewContact { Phone = "555-0100", Label = "front desk" }],
        }, options);

        json.Should().Contain("Riverside").And.Contain("London").And.Contain("front desk");
        json.Should().NotContain("221B Baker Street", "a nested Redact member is not on the wire");
        json.Should().NotContain("555-0100", "a write-only member of a list element is not on the wire");
    }
}
