using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Security.Claims;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.Core.Hosting.App;

namespace Koan.AI;

public interface IAiToolProvider
{
    Task<IReadOnlyList<AiToolDefinition>> GetTools(
        IReadOnlyList<Type>? entityTypes,
        ClaimsPrincipal? principal,
        CancellationToken ct = default);

    Task<string> ExecuteTool(
        string toolName,
        string argumentsJson,
        ClaimsPrincipal? principal,
        CancellationToken ct = default);
}

public abstract class AiAgent : IAiWork<string, string>
{
    private static readonly ConcurrentDictionary<Type, int> MaxStepsByType = new();

    protected static void MaxSteps<TAgent>(int steps) where TAgent : AiAgent
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(steps);
        MaxStepsByType[typeof(TAgent)] = steps;
    }

    internal static int GetMaxSteps(Type agentType)
        => MaxStepsByType.TryGetValue(agentType, out var steps) ? steps : 6;

    public static Task<string> Run(
        Type agentType,
        object promptOrInput,
        ClaimsPrincipal? user = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(agentType);
        if (!typeof(AiAgent).IsAssignableFrom(agentType) || agentType.IsAbstract)
        {
            throw new ArgumentException($"Type '{agentType.Name}' must be a concrete AiAgent.", nameof(agentType));
        }

        return AiAgentRunner.Run(agentType, promptOrInput, user, ct);
    }
}

public static class AiAgentExtensions
{
    extension<TAgent>(TAgent) where TAgent : AiAgent, new()
    {
        public static Task<string> Ask(
            object promptOrInput,
            ClaimsPrincipal? user = null,
            CancellationToken ct = default)
            => AiAgentRunner.Run(typeof(TAgent), promptOrInput, user, ct);

        public static Task<TOut> Ask<TOut>(
            object promptOrInput,
            ClaimsPrincipal? user = null,
            CancellationToken ct = default)
            => AiAgentRunner.Run<TOut>(typeof(TAgent), promptOrInput, user, ct);

        public static Task<AiTraced<string>> AskTraced(
            object promptOrInput,
            ClaimsPrincipal? user = null,
            CancellationToken ct = default)
            => Ai.Traced(() => AiAgentRunner.Run(typeof(TAgent), promptOrInput, user, ct));
    }
}

internal static class AiAgentRunner
{
    internal static async Task<string> Run(
        Type agentType,
        object promptOrInput,
        ClaimsPrincipal? user,
        CancellationToken ct,
        IReadOnlyList<AiMessage>? history = null)
    {
        ArgumentNullException.ThrowIfNull(promptOrInput);

        var (systemPrompt, userMessage) = BuildPrompts(agentType, promptOrInput);
        var (toolProvider, tools) = await ResolveTools(agentType, user, ct).ConfigureAwait(false);

        var messages = new List<AiMessage>((history?.Count ?? 0) + 1);
        if (history is { Count: > 0 })
        {
            messages.AddRange(history);
        }

        messages.Add(new AiMessage("user", userMessage));
        var maxSteps = AiAgent.GetMaxSteps(agentType);

        for (var step = 0; step < maxSteps; step++)
        {
            var chatOptions = new ChatOptions
            {
                Messages = messages,
                SystemPrompt = systemPrompt,
                Tools = tools
            };

            var response = await Ai.ChatResult(userMessage, chatOptions, ct).ConfigureAwait(false);

            if (response.ToolCalls is not { Count: > 0 })
            {
                return response.Text;
            }

            if (toolProvider is null)
            {
                throw new InvalidOperationException(
                    $"Agent '{agentType.Name}' received tool calls from the model, but no IAiToolProvider is registered in the active host.");
            }

            var assistantParts = new List<AiMessagePart>();
            if (!string.IsNullOrEmpty(response.Text))
            {
                assistantParts.Add(new AiMessagePart { Type = "text", Text = response.Text });
            }

            foreach (var call in response.ToolCalls)
            {
                assistantParts.Add(new AiMessagePart
                {
                    Type = "tool-call",
                    Text = call.ArgumentsJson,
                    Data = call,
                    MimeType = "application/json"
                });
            }

            messages.Add(new AiMessage("assistant", response.Text) { Parts = assistantParts });

            foreach (var call in response.ToolCalls)
            {
                AiTraceScope.RecordStepStarted(new AiStepReceipt(
                    Name: call.Name,
                    Kind: "Tool",
                    Provider: "tool-provider",
                    Model: null,
                    TokensIn: null,
                    TokensOut: null,
                    Latency: TimeSpan.Zero));

                var sw = Stopwatch.StartNew();
                var result = tools is not null && tools.Any(tool => string.Equals(tool.Name, call.Name, StringComparison.Ordinal))
                    ? await toolProvider.ExecuteTool(call.Name, call.ArgumentsJson, user, ct).ConfigureAwait(false)
                    : $"Tool '{call.Name}' was not offered to this agent and was not run. Offered tools: " +
                      $"{(tools is null ? "(none)" : string.Join(", ", tools.Select(static tool => tool.Name)))}.";
                sw.Stop();

                AiTraceScope.Record(new AiStepReceipt(
                    Name: call.Name,
                    Kind: "Tool",
                    Provider: "tool-provider",
                    Model: null,
                    TokensIn: null,
                    TokensOut: null,
                    Latency: sw.Elapsed));

                messages.Add(new AiMessage("tool", result)
                {
                    Name = call.Name,
                    ToolCallId = call.Id ?? call.Name
                });
            }
        }

        // Bounded loop reached maxSteps: request a final text synthesis without tools.
        var finalResponse = await Ai.ChatResult(
            userMessage,
            new ChatOptions
            {
                Messages = messages,
                SystemPrompt = systemPrompt
            },
            ct).ConfigureAwait(false);

        return finalResponse.Text;
    }

    internal static async Task<TOut> Run<TOut>(
        Type agentType,
        object promptOrInput,
        ClaimsPrincipal? user,
        CancellationToken ct,
        IReadOnlyList<AiMessage>? history = null)
    {
        var text = await Run(agentType, promptOrInput, user, ct, history).ConfigureAwait(false);
        if (AiShape<TOut>.TryParse(text, out var parsed, out _) && parsed is not null)
        {
            return parsed;
        }

        return await Ai.Understand<TOut>(text, instruction: null, options: null, ct).ConfigureAwait(false);
    }

    private static (string? SystemPrompt, string UserMessage) BuildPrompts(Type agentType, object promptOrInput)
    {
        var template = AiWorkRegistry.TryGet(agentType, out var descriptor)
            ? descriptor?.PromptTemplate
            : agentType.GetCustomAttribute<PromptAttribute>(inherit: true)?.Template;
        if (string.IsNullOrWhiteSpace(template))
        {
            return (null, AiTemplateRenderer.FormatInput(promptOrInput));
        }

        if (promptOrInput is not string && AiTemplateRenderer.HasPlaceholders(template))
        {
            return (null, AiTemplateRenderer.Render(template, promptOrInput)!);
        }

        return (template, AiTemplateRenderer.FormatInput(promptOrInput));
    }

    private static async Task<(IAiToolProvider? Provider, IReadOnlyList<AiToolDefinition>? Tools)> ResolveTools(
        Type agentType,
        ClaimsPrincipal? user,
        CancellationToken ct)
    {
        bool hasTools;
        bool hasUnfiltered;
        IReadOnlyList<Type>? entityTypes;

        if (AiWorkRegistry.TryGet(agentType, out var descriptor) && descriptor is not null)
        {
            hasUnfiltered = descriptor.HasUnfilteredTools;
            hasTools = hasUnfiltered || (descriptor.ToolEntityTypes is { Length: > 0 });
            if (!hasTools)
            {
                return (null, null);
            }

            entityTypes = hasUnfiltered ? null : descriptor.ToolEntityTypes;
        }
        else
        {
            var toolAttrs = agentType.GetCustomAttributes<ToolsAttribute>(inherit: true).ToArray();
            if (toolAttrs.Length == 0)
            {
                return (null, null);
            }

            hasUnfiltered = toolAttrs.Any(static attr => attr.EntityTypes.Count == 0);
            entityTypes = hasUnfiltered
                ? null
                : toolAttrs.SelectMany(static attr => attr.EntityTypes).Distinct().ToArray();
        }

        var provider = AppHost.Current?.GetService(typeof(IAiToolProvider)) as IAiToolProvider;
        if (provider is null)
        {
            return (null, null);
        }

        var tools = await provider.GetTools(entityTypes, user, ct).ConfigureAwait(false);
        return (provider, tools.Count > 0 ? tools : null);
    }
}
