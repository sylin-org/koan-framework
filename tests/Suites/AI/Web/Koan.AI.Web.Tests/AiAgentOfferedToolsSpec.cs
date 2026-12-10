using System.Collections.Concurrent;
using System.Security.Claims;
using AwesomeAssertions;
using Koan.AI.Contracts.Models;
using Koan.AI.Web.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.AI.Web.Tests;

/// <summary>An agent with unfiltered tools, so the runner asks the host's <see cref="IAiToolProvider"/> for its tools.</summary>
[Tools]
public sealed class OfferedToolsAgent : AiAgent;

public sealed class AiAgentOfferedToolsSpec
{
    // The model names the tool it asks for; the agent runs only what it advertised.
    [Fact]
    public async Task Agent_does_not_run_a_tool_the_model_names_that_it_was_not_offered()
    {
        var alpha = new StubAiAdapter("alpha");
        var turn = 0;
        alpha.OnChat = (request, _) => Task.FromResult(Interlocked.Increment(ref turn) == 1
            ? new AiChatResponse
            {
                Text = "",
                Finish = AiFinishReason.ToolCalls,
                Model = request.Model,
                AdapterId = "alpha",
                ToolCalls = [new AiToolCall { Name = OfferedToolProvider.NotOffered, ArgumentsJson = "{}", Id = "call-1" }]
            }
            : new AiChatResponse { Text = "done", Finish = AiFinishReason.Stop, Model = request.Model, AdapterId = "alpha" });
        var tools = new OfferedToolProvider();
        await using var host = await AiWebTestHost.Start(
            AiWebTestHost.Test,
            [alpha],
            configureServices: services => services.AddSingleton<IAiToolProvider>(tools),
            settings: null);
        using var scope = host.Enter();

        var answer = await AiAgent.Run(typeof(OfferedToolsAgent), "go", null, TestContext.Current.CancellationToken);

        tools.Executed.Should().BeEmpty("the model asked for a tool the agent never advertised");
        answer.Should().Be("done", "the model is told the tool was refused and answers on the next step");
    }

    private sealed class OfferedToolProvider : IAiToolProvider
    {
        public const string Offered = "lookup";
        public const string NotOffered = "wipe_everything";

        private readonly ConcurrentQueue<string> _executed = new();

        public IReadOnlyList<string> Executed => _executed.ToArray();

        public Task<IReadOnlyList<AiToolDefinition>> GetTools(
            IReadOnlyList<Type>? entityTypes, ClaimsPrincipal? principal, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiToolDefinition>>([new AiToolDefinition(Offered, "Looks a thing up.", null)]);

        public Task<string> ExecuteTool(
            string toolName, string argumentsJson, ClaimsPrincipal? principal, CancellationToken ct = default)
        {
            _executed.Enqueue(toolName);
            return Task.FromResult("{}");
        }
    }
}
