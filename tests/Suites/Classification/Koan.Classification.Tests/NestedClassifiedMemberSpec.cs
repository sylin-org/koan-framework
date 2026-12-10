using AwesomeAssertions;
using Koan.Classification.Tests.Support;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Tenancy;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Koan.Classification.Tests;

/// <summary>
/// SEC-0045 §2: the descriptor finds a classified member wherever it is nested. A member of an owned object and a member
/// of a list element are encrypted at rest like a top-level one, restored on read, and never changed on the caller's
/// instance; one the transform cannot reach refuses its Entity.
/// </summary>
public sealed class NestedClassifiedMemberSpec
{
    [HostScoped]
    public sealed class Clinic : Entity
    {
        public string Name { get; set; } = "";
        public ClinicAddress Address { get; set; } = new();
        public List<ClinicContact> Contacts { get; set; } = [];
    }

    public sealed class ClinicAddress
    {
        [Pii(Wire = WirePolicy.Redact)] public string Street { get; set; } = "";
        public string City { get; set; } = "";
    }

    public sealed class ClinicContact
    {
        [Secret] public string Phone { get; set; } = "";
        public string Label { get; set; } = "";
    }

    public sealed class Ledger : Entity
    {
        public Dictionary<string, ClinicAddress> Branches { get; set; } = [];
    }

    [Fact]
    public async Task A_classified_member_in_an_owned_object_and_in_a_list_element_is_encrypted_at_rest_and_restored_on_read()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fx = await ClassificationRuntimeFixture.Create();
        using var scope = AppHost.PushScope(fx.Services);

        var clinic = new Clinic
        {
            Name = "Riverside",
            Address = new ClinicAddress { Street = "221B Baker Street", City = "London" },
            Contacts = [new ClinicContact { Phone = "555-0100", Label = "front desk" }],
        };
        var saved = await clinic.Save(ct);

        var raw = ReadRawAtRest(fx.DbPath);
        raw.Should().Contain("Riverside").And.Contain("London").And.Contain("front desk");
        raw.Should().NotContain("221B Baker Street", "a classified member of an owned object is encrypted at rest");
        raw.Should().NotContain("555-0100", "a classified member of a list element is encrypted at rest");

        clinic.Address.Street.Should().Be("221B Baker Street", "the write transform works on copies, never the caller's objects");
        clinic.Contacts[0].Phone.Should().Be("555-0100");

        var loaded = await Clinic.Get(saved.Id, ct);
        loaded!.Address.Street.Should().Be("221B Baker Street");
        loaded.Address.City.Should().Be("London");
        loaded.Contacts.Should().ContainSingle().Which.Phone.Should().Be("555-0100");
    }

    [Fact]
    public void A_nested_classified_member_is_one_the_wire_never_carries()
    {
        // The wire serializer asks each member it reaches, nested or not; Koan.Web's spec proves it honours the answer.
        FieldPolicy.Resolve(typeof(ClinicAddress).GetProperty(nameof(ClinicAddress.Street))!).MayLeave(Egress.Wire).Should().BeFalse();
        FieldPolicy.Resolve(typeof(ClinicContact).GetProperty(nameof(ClinicContact.Phone))!).MayLeave(Egress.Wire).Should().BeFalse();
    }

    [Fact]
    public void A_classified_member_under_a_dictionary_value_refuses_its_entity()
    {
        var act = () => EntityDescriptor.For(typeof(Ledger));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*Branches*Street*dictionary value*SEC-0045*");
    }

    private static string ReadRawAtRest(string dbPath)
    {
        using var connection = new SqliteConnection($"Data Source={dbPath}");
        connection.Open();
        var tables = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
            using var reader = command.ExecuteReader();
            while (reader.Read()) tables.Add(reader.GetString(0));
        }

        var rows = new System.Text.StringBuilder();
        foreach (var table in tables)
        {
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText = $"SELECT Json FROM \"{table}\"";
                using var reader = command.ExecuteReader();
                while (reader.Read())
                    if (!reader.IsDBNull(0)) rows.AppendLine(reader.GetString(0));
            }
            catch (SqliteException)
            {
                // a table without a Json column
            }
        }

        return rows.ToString();
    }
}
