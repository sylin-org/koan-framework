using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core.Composition;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Mcp.Verbs.Tests;

/// <summary>SEC-0043 §5 as the host states it: a domain verb's gate is the entity gate and the verb's own, so a verb declared open on an
/// Entity whose write is restricted is neither reported open, listed to, nor served to a caller the entity refuses.</summary>
public sealed class DomainVerbExposureSpec(ForumFixture forum) : IClassFixture<ForumFixture>
{
    private const string Tool = "sealed_note_touch";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void A_verb_declared_open_on_an_entity_with_a_restricted_write_is_not_reported_open()
    {
        var entries = forum.Services.GetRequiredService<KoanExposureRecord>().Entries
            .Where(entry => entry.Surface == KoanExposure.Mcp && entry.Address == Tool)
            .ToArray();

        entries.Should().ContainSingle();
        entries[0].Gate.Should().NotBe(KoanExposure.OpenGate);
        entries[0].Gate.Should().Contain("steward");
    }

    [Fact]
    public async Task An_anonymous_caller_is_neither_shown_nor_served_the_verb()
    {
        using var app = forum.App();
        var note = await new SealedNote().Save(Ct);

        (await forum.Tools(null)).Select(tool => tool["name"]!.GetValue<string>()).Should().NotContain(Tool);

        var refused = await forum.Tool(Tool, new JsonObject { ["id"] = note.Id }, null);
        refused.Failed.Should().BeTrue(refused.ToString());
        refused.Status.Should().BeOneOf(401, 403, 404);
    }

    [Fact]
    public async Task A_steward_is_shown_and_served_the_verb()
    {
        using var app = forum.App();
        var note = await new SealedNote().Save(Ct);

        (await forum.Tools("keeper;role=steward")).Select(tool => tool["name"]!.GetValue<string>()).Should().Contain(Tool);

        var served = await forum.Tool(Tool, new JsonObject { ["id"] = note.Id }, "keeper;role=steward");
        served.Failed.Should().BeFalse(served.ToString());
    }
}

/// <summary>An Entity whose writes are a steward's, with a verb that declares itself open to anyone.</summary>
[Mcp("Sealed note")]
[Access(write: "is:steward")]
public sealed class SealedNote : Entity
{
    [Mcp("Touch the note")]
    [Access(write: Access.Anyone)]
    public SealedNote Touch() => this;
}
