using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Authorization;
using Xunit;

namespace Koan.Mcp.Verbs.Tests;

/// <summary>SEC-0043 §5: a domain verb's own <c>[Access]</c> is judged in addition to the entity gate, never instead of it.</summary>
public sealed class DomainVerbEntityGateSpec(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string Steward = "keeper;role=steward";
    private const string Visitor = "visitor";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_verb_whose_own_access_would_allow_the_caller_is_refused_when_the_entity_gate_forbids_the_caller()
    {
        var ledger = await Seed(new GatedLedger { Note = "original" });

        var refused = await forum.Tool("gated_ledger_amend", new JsonObject { ["id"] = ledger.Id, ["note"] = "tampered" }, Visitor);

        refused.Failed.Should().BeTrue(refused.ToString());
        refused.Status.Should().BeOneOf(401, 403, 404);
        (await NoteOf(ledger.Id)).Should().Be("original");
    }

    [Fact]
    public async Task A_verb_is_served_when_both_the_entity_gate_and_the_verbs_own_access_allow_the_caller()
    {
        var ledger = await Seed(new GatedLedger { Note = "original" });

        var amended = await forum.Tool("gated_ledger_amend", new JsonObject { ["id"] = ledger.Id, ["note"] = "amended" }, Steward);

        amended.Failed.Should().BeFalse(amended.ToString());
        JsonNode.Parse(amended.Text)!["note"]!.GetValue<string>().Should().Be("amended");
        (await NoteOf(ledger.Id)).Should().Be("amended");
    }

    [Fact]
    public async Task A_verb_whose_own_access_is_narrower_than_the_entity_gate_refuses_a_caller_the_entity_admits()
    {
        var ledger = await Seed(new GatedLedger { Note = "original" });

        var refused = await forum.Tool("gated_ledger_audit", new JsonObject { ["id"] = ledger.Id }, Steward);

        refused.Failed.Should().BeTrue(refused.ToString());
        refused.Status.Should().BeOneOf(401, 403, 404);
    }

    private async Task<GatedLedger> Seed(GatedLedger ledger)
    {
        using var app = forum.App();
        return await ledger.Save(Ct);
    }

    private async Task<string?> NoteOf(string id)
    {
        using var app = forum.App();
        return (await GatedLedger.Get(id, Ct))?.Note;
    }
}

/// <summary>An Entity only a steward reaches, with a verb that on its own would admit any signed-in caller and another that asks
/// for a role nobody here holds.</summary>
[Mcp("Gated ledger")]
[Access(all: "is:steward")]
public sealed class GatedLedger : Entity
{
    public string Note { get; set; } = "";

    [Mcp("Amend the note")]
    [Access(write: Access.Authenticated)]
    public async Task<GatedLedger> Amend(string note, CancellationToken ct)
    {
        Note = note;
        return await this.Save(ct);
    }

    [Mcp("Audit the ledger")]
    [McpReadOnly]
    [Access(read: "is:auditor")]
    public GatedLedger Audit() => this;
}
