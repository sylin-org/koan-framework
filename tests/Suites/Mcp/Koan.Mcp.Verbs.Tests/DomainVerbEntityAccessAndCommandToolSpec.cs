using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Mcp.Verbs.Tests;

public sealed class DomainVerbEntityAccessAndCommandToolFixture : ForumFixture
{
    protected override void Compose(IServiceCollection services)
        => services.TryAddScoped<EntityAccess<OwnedVaultNote>, OwnedVaultNoteAccess>();
}

public sealed class DomainVerbEntityAccessAndCommandToolSpec(DomainVerbEntityAccessAndCommandToolFixture forum)
    : IClassFixture<DomainVerbEntityAccessAndCommandToolFixture>
{
    private const string Mara = "mara";
    private const string Sam = "sam";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Domain_verb_on_another_users_entity_is_blocked_with_404_while_owner_succeeds()
    {
        OwnedVaultNote samNote;
        using (forum.App())
        {
            samNote = await new OwnedVaultNote
            {
                OwnerId = Sam,
                Text = "sam-original"
            }.Save(Ct);
        }

        var blocked = await forum.Tool(
            "owned_vault_note_retitle",
            new JsonObject { ["id"] = samNote.Id, ["text"] = "mara-tampered" },
            Mara);

        blocked.Failed.Should().BeTrue(blocked.ToString());
        blocked.Status.Should().Be(404);
        blocked.Kind.Should().Be("not_found");

        using (forum.App())
        {
            var unchanged = await OwnedVaultNote.Get(samNote.Id, Ct);
            unchanged.Should().NotBeNull();
            unchanged!.Text.Should().Be("sam-original");
        }

        var allowed = await forum.Tool(
            "owned_vault_note_retitle",
            new JsonObject { ["id"] = samNote.Id, ["text"] = "sam-updated" },
            Sam);

        allowed.Failed.Should().BeFalse(allowed.ToString());
        JsonNode.Parse(allowed.Text)!["text"]!.GetValue<string>().Should().Be("sam-updated");

        using (forum.App())
        {
            var updated = await OwnedVaultNote.Get(samNote.Id, Ct);
            updated!.Text.Should().Be("sam-updated");
        }
    }

    [Fact]
    public async Task Command_record_is_autoprojected_in_tools_list_and_executes_portably_via_mcp_and_rest()
    {
        var tools = await forum.Tools(Mara);
        var creditTool = tools.SingleOrDefault(t => t["name"]?.GetValue<string>() == "api_transfers_credit_post");
        creditTool.Should().NotBeNull();
        creditTool!["description"]!.GetValue<string>().Should().Be("Credit account");

        var props = creditTool["inputSchema"]!["properties"]!.AsObject();
        props.Select(static kv => kv.Key).Should().BeEquivalentTo("accountId", "amount", "memo");
        creditTool["inputSchema"]!["required"]!.AsArray()
            .Select(static node => node!.GetValue<string>())
            .Should().BeEquivalentTo("accountId", "amount");

        var accountId = $"acct-{Guid.CreateVersion7():n}";

        var mcpAnswer = await forum.Tool(
            "api_transfers_credit_post",
            new JsonObject { ["accountId"] = accountId, ["amount"] = 25m, ["memo"] = "via-mcp" },
            Mara);

        mcpAnswer.Failed.Should().BeFalse(mcpAnswer.ToString());
        mcpAnswer.Status.Should().Be(200);
        var mcpJson = JsonNode.Parse(mcpAnswer.Text)!.AsObject();
        mcpJson["accountId"]!.GetValue<string>().Should().Be(accountId);
        mcpJson["balance"]!.GetValue<decimal>().Should().Be(25m);

        var restAnswer = await forum.Route(
            HttpMethod.Post,
            $"/api/transfers/{accountId}/credit",
            new JsonObject { ["accountId"] = "ignored-body-id", ["amount"] = 15m, ["memo"] = "via-rest" },
            Mara);

        restAnswer.Failed.Should().BeFalse(restAnswer.ToString());
        restAnswer.Status.Should().Be(200);
        var restJson = JsonNode.Parse(restAnswer.Text)!.AsObject();
        restJson["accountId"]!.GetValue<string>().Should().Be(accountId);
        restJson["balance"]!.GetValue<decimal>().Should().Be(40m);
    }
}

[Mcp("Owned vault note")]
[Access(all: Access.Authenticated)]
public sealed class OwnedVaultNote : Entity
{
    public string OwnerId { get; set; } = "";
    public string Text { get; set; } = "";

    [Mcp("Update the note text")]
    public async Task<OwnedVaultNote> Retitle(string text, CancellationToken ct)
    {
        Text = text;
        return await this.Save(ct);
    }
}

public sealed class OwnedVaultNoteAccess : EntityAccess<OwnedVaultNote>
{
    public override IAccessFilter<OwnedVaultNote> Constrain(IAccessFilter<OwnedVaultNote> q, AccessAction action)
        => q.Where(n => n.OwnerId == CurrentUserId);
}

public sealed class TransferAccount : Entity
{
    public decimal Balance { get; set; }
}

public sealed record CreditAccountReceipt(string AccountId, decimal Balance);

[Command("POST /api/transfers/{AccountId}/credit")]
[Mcp("Credit account")]
[Open("Test command endpoint accessible to signed-in and local test callers")]
public sealed record CreditAccountCommand(string AccountId, decimal Amount, string? Memo = null) : ICommand<CreditAccountReceipt>
{
    public async Task<Outcome<CreditAccountReceipt>> Run(CancellationToken ct)
    {
        if (Amount <= 0)
        {
            return new Outcome<CreditAccountReceipt>.Refused(Reason.Invalid("amount", "Amount must be positive."));
        }

        var account = await TransferAccount.Get(AccountId, ct)
            ?? new TransferAccount { Id = AccountId, Balance = 0m };
        account.Balance += Amount;
        await account.Save(ct);
        return new Outcome<CreditAccountReceipt>.Done(new CreditAccountReceipt(AccountId, account.Balance));
    }
}
