using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Modules;
using Koan.Core.Scope;
using Koan.Core.Semantics;
using Koan.Core.Semantics.Contributions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Jobs;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.AI.Tests;

[Collection(nameof(DataAiHostLifecycleCollection))]
public sealed class AgenticGraphSessionJobSpec : IAsyncLifetime
{
    private IntegrationHost? _host;
    private IServiceProvider? _prevHost;
    private readonly List<AiChatRequest> _capturedRequests = [];

    public async ValueTask InitializeAsync()
    {
        _prevHost = AppHost.Current;

        _host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting("Koan:Data:AI:EmbeddingWorker:Enabled", "false")
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddInMemoryAi(ai => ai.StubChat(req =>
                {
                    lock (_capturedRequests)
                    {
                        _capturedRequests.Add(req);
                    }

                    var schemaName = req.Options?.ResponseSchemaName;
                    if (string.Equals(schemaName, nameof(GraphTicketBrief), StringComparison.OrdinalIgnoreCase))
                    {
                        return """{"summary":"Ticket linked to customer account","impact":"High"}""";
                    }

                    if (string.Equals(schemaName, nameof(OrderEnrichmentResult), StringComparison.OrdinalIgnoreCase))
                    {
                        return """{"category":"Priority","note":"Expedite fulfillment"}""";
                    }

                    var hasColorTurn = req.Messages.Any(m =>
                        m.Role == "user" && m.Content.Contains("cobalt", StringComparison.OrdinalIgnoreCase));
                    return hasColorTurn
                        ? "Your favorite color is cobalt."
                        : "Noted.";
                }));
            })
            .StartAsync();

        AppHost.Current = _host.Services;
    }

    public async ValueTask DisposeAsync()
    {
        AppHost.Current = _prevHost;
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    [Fact]
    public async Task WithRelatives_Understand_scrubs_Classified_fields_across_parent_root_and_child_entities()
    {
        _capturedRequests.Clear();

        var customer = new GraphCustomer
        {
            DisplayName = "Northwind Retail",
            PrimaryEmail = "secret-owner@northwind.example",
            TaxIdentifier = "TAX-998877"
        };
        await customer.Save(TestContext.Current.CancellationToken);

        var ticket = new GraphTicket
        {
            CustomerId = customer.Id,
            Title = "Checkout 502 error",
            InternalToken = "tok-root-classified-42"
        };
        await ticket.Save(TestContext.Current.CancellationToken);

        var comment = new GraphComment
        {
            TicketId = ticket.Id,
            Body = "Reproduced on EU edge node",
            AuthorPhone = "+1-555-0144"
        };
        await comment.Save(TestContext.Current.CancellationToken);

        var brief = await ticket.WithRelatives().Understand<GraphTicketBrief>(ct: TestContext.Current.CancellationToken);

        brief.Summary.Should().Be("Ticket linked to customer account");
        brief.Impact.Should().Be("High");

        var sentUserPrompt = _capturedRequests
            .SelectMany(r => r.Messages)
            .Last(m => m.Role == "user")
            .Content;

        sentUserPrompt.Should().Contain("Checkout 502 error");
        sentUserPrompt.Should().Contain("Northwind Retail");
        sentUserPrompt.Should().Contain("Reproduced on EU edge node");

        sentUserPrompt.Should().NotContain("secret-owner@northwind.example");
        sentUserPrompt.Should().NotContain("TAX-998877");
        sentUserPrompt.Should().NotContain("tok-root-classified-42");
        sentUserPrompt.Should().NotContain("+1-555-0144");
    }

    [Fact]
    public async Task AiSession_InSession_Ask_preserves_multi_turn_history_and_isolates_by_tenant_scope()
    {
        _capturedRequests.Clear();
        const string sessionId = "shared-session-42";

        using (SessionTenantAmbient.Use("tenant-alpha"))
        {
            var r1 = await SessionMemoryAgent.InSession(sessionId)
                .Ask("My favorite color is cobalt.", ct: TestContext.Current.CancellationToken);
            r1.Should().Be("Your favorite color is cobalt.");

            var r2 = await SessionMemoryAgent.InSession(sessionId)
                .Ask("What is my favorite color?", ct: TestContext.Current.CancellationToken);
            r2.Should().Be("Your favorite color is cobalt.");

            var alphaSession = await AiSession.Get(sessionId, TestContext.Current.CancellationToken);
            alphaSession.Should().NotBeNull();
            alphaSession!.Turns.Should().HaveCount(4);
            alphaSession.AgentName.Should().Be(nameof(SessionMemoryAgent));
        }

        // Turn 2's request sent to the pipeline must contain Turn 1's user + assistant messages before Turn 2's prompt.
        _capturedRequests.Should().HaveCount(2);
        var turn2Messages = _capturedRequests[1].Messages;
        turn2Messages.Select(static m => m.Role).Should().ContainInOrder("system", "user", "assistant", "user");
        turn2Messages[1].Content.Should().Contain("cobalt");
        turn2Messages[2].Content.Should().Be("Your favorite color is cobalt.");
        turn2Messages[3].Content.Should().Be("What is my favorite color?");

        // Switching to tenant-beta cannot read tenant-alpha's session, and starts an isolated session.
        using (SessionTenantAmbient.Use("tenant-beta"))
        {
            var betaCrossRead = await AiSession.Get(sessionId, TestContext.Current.CancellationToken);
            betaCrossRead.Should().BeNull();

            var betaReply = await SessionMemoryAgent.InSession("beta-session-42")
                .Ask("What is my favorite color?", ct: TestContext.Current.CancellationToken);
            betaReply.Should().Be("Noted.");

            var betaSession = await AiSession.Get("beta-session-42", TestContext.Current.CancellationToken);
            betaSession.Should().NotBeNull();
            betaSession!.Turns.Should().HaveCount(2);
        }

        using (SessionTenantAmbient.Use("tenant-alpha"))
        {
            var alphaAfter = await AiSession.Get(sessionId, TestContext.Current.CancellationToken);
            alphaAfter.Should().NotBeNull();
            alphaAfter!.Turns.Should().HaveCount(4);

            var alphaCrossRead = await AiSession.Get("beta-session-42", TestContext.Current.CancellationToken);
            alphaCrossRead.Should().BeNull();
        }
    }

    [Fact]
    public async Task Playbook_Enqueue_runs_playbook_over_Koan_Jobs_and_records_completion()
    {
        var order = new EnqueueTestOrder
        {
            OrderNumber = "ORD-777",
            Description = "Cold-chain vaccine shipment delayed in customs"
        };
        await order.Save(TestContext.Current.CancellationToken);

        var handle = await OrderEnrichmentPlaybook.Enqueue(order, TestContext.Current.CancellationToken);
        handle.JobId.Should().NotBeNullOrWhiteSpace();

        var outcome = await handle.Completion(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        outcome.Status.Should().Be(JobStatus.Completed, outcome.Error);

        var records = await PlaybookJob.Jobs.Query(new JobQuery(), TestContext.Current.CancellationToken);
        var record = records.Should().ContainSingle(r => r.Id == handle.JobId).Which;
        record.ProgressFraction.Should().Be(1.0);
        record.ProgressMessage.Should().Contain(nameof(OrderEnrichmentPlaybook));

        var persisted = await PlaybookJob.Get(record.WorkId, TestContext.Current.CancellationToken);
        persisted.Should().NotBeNull();
        persisted!.Status.Should().Be(PlaybookJobStatus.Completed);
        persisted.EntityId.Should().Be(order.Id);
        persisted.StepCount.Should().BeGreaterThanOrEqualTo(1);
        persisted.OutputJson.Should().Contain("Priority");
        persisted.OutputJson.Should().Contain("Expedite fulfillment");
        persisted.Summary.Should().Contain(nameof(OrderEnrichmentPlaybook));
    }

    public sealed record GraphTicketBrief(string Summary, string Impact);
    public sealed record OrderEnrichmentResult(string Category, string Note);

    [Storage(Name = "GraphCustomers")]
    public sealed class GraphCustomer : Entity
    {
        public string DisplayName { get; set; } = "";

        [Pii]
        public string PrimaryEmail { get; set; } = "";

        [Classified("tax")]
        public string TaxIdentifier { get; set; } = "";
    }

    [Storage(Name = "GraphTickets")]
    public sealed class GraphTicket : Entity
    {
        [Parent(typeof(GraphCustomer))]
        public string CustomerId { get; set; } = "";

        public string Title { get; set; } = "";

        [Secret]
        public string InternalToken { get; set; } = "";
    }

    [Storage(Name = "GraphComments")]
    public sealed class GraphComment : Entity
    {
        [Parent(typeof(GraphTicket))]
        public string TicketId { get; set; } = "";

        public string Body { get; set; } = "";

        [Pii]
        public string AuthorPhone { get; set; } = "";
    }

    [Prompt("You remember earlier conversation turns.")]
    public sealed class SessionMemoryAgent : AiAgent;

    [Storage(Name = "EnqueueTestOrders")]
    public sealed class EnqueueTestOrder : Entity
    {
        public string OrderNumber { get; set; } = "";
        public string Description { get; set; } = "";
    }

    public sealed class OrderEnrichmentPlaybook : AiPlaybook<EnqueueTestOrder, OrderEnrichmentResult>
    {
        public static Task<OrderEnrichmentResult> Run(EnqueueTestOrder order, CancellationToken ct = default)
            => order.Understand<OrderEnrichmentResult>(ct: ct);
    }
}

public sealed class DataAiSessionTestScopeModule : KoanModule, IContributeTo<ScopeContributionTarget>
{
    public void Contribute(ScopeContributionTarget target)
    {
        target.Optional(
            "data-ai-test-tenant",
            static () => SessionTenantAmbient.Current is { Length: > 0 } tenant
                ? ScopeValue.For(tenant)
                : ScopeValue.Missing,
            static type => type == typeof(AiSession),
            IsolationGrade.Logical);
    }
}

internal static class SessionTenantAmbient
{
    private static readonly AsyncLocal<string?> State = new();

    public static string? Current => State.Value;

    public static IDisposable Use(string tenantId)
    {
        var previous = State.Value;
        State.Value = tenantId;
        return new Reset(previous);
    }

    private sealed class Reset(string? previous) : IDisposable
    {
        public void Dispose() => State.Value = previous;
    }
}
