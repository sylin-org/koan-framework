using System.Globalization;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.AI;
using Koan.AI.Routing;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Mcp.CustomTools;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Mcp.Execution;

public sealed class McpAiWorkExecutor
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<McpAiWorkExecutor> _logger;

    public McpAiWorkExecutor(
        IServiceScopeFactory scopeFactory,
        ILogger<McpAiWorkExecutor> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<McpToolExecutionResult> Execute(
        McpAiWorkTool tool,
        JsonObject? arguments,
        CancellationToken ct,
        ClaimsPrincipal? user = null)
    {
        ArgumentNullException.ThrowIfNull(tool);

        using var scope = _scopeFactory.CreateScope();
        var provider = scope.ServiceProvider;
        var caller = EntityRequestContextBuilder.NonHttpPrincipal(user);

        // Enforce any [Access] / [RequireScope] declared on the AI work type itself.
        var workDenied = await CheckTypeAccess(provider, tool.WorkType, tool.GateAction, caller, ct).ConfigureAwait(false);
        if (workDenied is not null)
        {
            return AccessDeniedResult(tool, workDenied, caller);
        }

        var args = arguments ?? new JsonObject();
        object? inputValue;

        if (tool.InputEntityKeyType is not null)
        {
            // Enforce entity Read [Access] before key coercion or storage lookup.
            var entityDenied = await CheckTypeAccess(provider, tool.InputType, EntityAuthorizeActions.Read, caller, ct).ConfigureAwait(false);
            if (entityDenied is not null)
            {
                return AccessDeniedResult(tool, entityDenied, caller);
            }

            var idNode = McpJson.TryGet(args, "id");
            if (idNode is null || idNode.GetValueKind() == JsonValueKind.Null)
            {
                return ProblemResult(
                    tool,
                    McpErrorCodes.InvalidPayload,
                    new Problem(
                        StatusCodes.Status400BadRequest,
                        "Missing required 'id' parameter.",
                        Errors: new Dictionary<string, string[]> { ["id"] = ["'id' is required."] }));
            }

            object typedKey;
            try
            {
                var rawKey = ConvertKey(idNode, tool.InputEntityKeyType);
                typedKey = EntityDescriptor.For(tool.InputType).CoerceKey(rawKey);
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidCastException or ArgumentException)
            {
                return ProblemResult(
                    tool,
                    McpErrorCodes.InvalidPayload,
                    new Problem(
                        StatusCodes.Status400BadRequest,
                        ex.Message,
                        Errors: new Dictionary<string, string[]> { ["id"] = [ex.Message] }));
            }

            var partition = RequestTranslator.Partition(args);
            // WEB-0087: the entity serves the partitions its realization declares, here as on its tools; none is a bare entity's.
            var realization = provider.GetService<McpEntityRegistry>()?.Registrations.FirstOrDefault(r => r.EntityType == tool.InputType)?.Realization;
            if (McpPartitions.Refusal(realization, partition) is { } unserved)
            {
                var unservedProblem = Answers.Refused(caller, unserved) is ObjectResult { Value: Problem answered }
                    ? answered
                    : new Problem(StatusCodes.Status400BadRequest, unserved.Text, unserved.Word);
                return ProblemResult(tool, McpErrorCodes.Rejected, unservedProblem);
            }

            // ARCH-0150: (TEntity, TKey) come from the Entity's generated operations, so a value-type key keeps native
            // code under NativeAOT; no MakeGenericMethod over the key.
            var loadTask = EntityOperations.For(tool.InputType)
                .Accept(new EntityLoadDispatch(this, provider, tool, typedKey, partition, caller, ct));
            var (entity, loadFailure) = await loadTask.ConfigureAwait(false);
            if (loadFailure is not null)
            {
                return loadFailure;
            }

            inputValue = entity;
        }
        else if (tool.Kind == McpAiWorkKind.Agent || tool.InputType == typeof(string))
        {
            var promptNode = McpJson.TryGet(args, "prompt")
                ?? McpJson.TryGet(args, "input")
                ?? McpJson.TryGet(args, "text")
                ?? McpJson.TryGet(args, "candidate");
            var prompt = McpJson.AsString(promptNode);
            if (string.IsNullOrWhiteSpace(prompt))
            {
                return ProblemResult(
                    tool,
                    McpErrorCodes.InvalidPayload,
                    new Problem(
                        StatusCodes.Status400BadRequest,
                        "Missing required 'prompt' parameter.",
                        Errors: new Dictionary<string, string[]> { ["prompt"] = ["'prompt' is required."] }));
            }

            inputValue = prompt;
        }
        else if (tool.Kind == McpAiWorkKind.Judge && !tool.IsGenericJudge)
        {
            var candidate = McpJson.AsString(McpJson.TryGet(args, "candidate"));
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return ProblemResult(
                    tool,
                    McpErrorCodes.InvalidPayload,
                    new Problem(
                        StatusCodes.Status400BadRequest,
                        "Missing required 'candidate' parameter.",
                        Errors: new Dictionary<string, string[]> { ["candidate"] = ["'candidate' is required."] }));
            }

            var reference = McpJson.AsString(McpJson.TryGet(args, "reference"));
            inputValue = (candidate, reference);
        }
        else
        {
            try
            {
                var nodeToBind = tool.UsesWrappedDtoInput
                    ? McpJson.TryGet(args, "input")
                    : args;

                if (nodeToBind is null || nodeToBind.GetValueKind() == JsonValueKind.Null)
                {
                    return ProblemResult(
                        tool,
                        McpErrorCodes.InvalidPayload,
                        new Problem(StatusCodes.Status400BadRequest, $"Missing required input payload for '{tool.Name}'."));
                }

                inputValue = nodeToBind.Deserialize(tool.InputType, KoanJson.WireOptions);
                if (inputValue is null)
                {
                    return ProblemResult(
                        tool,
                        McpErrorCodes.InvalidPayload,
                        new Problem(StatusCodes.Status400BadRequest, $"Unable to bind input payload to {tool.InputType.Name}."));
                }
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidCastException or ArgumentException or NotSupportedException)
            {
                return ProblemResult(
                    tool,
                    McpErrorCodes.InvalidPayload,
                    new Problem(StatusCodes.Status400BadRequest, $"Invalid input payload: {ex.Message}"));
            }
        }

        // AI-0050: what an MCP caller sent is the caller's prompt, so every prompt the work makes for it is too.
        using var author = Ai.AsCaller();
        try
        {
            object? result = tool.Kind switch
            {
                McpAiWorkKind.Agent => await AiAgent.Run(tool.WorkType, inputValue!, caller, ct).ConfigureAwait(false),
                McpAiWorkKind.Playbook => await InvokePlaybook(provider, tool, inputValue!, ct).ConfigureAwait(false),
                McpAiWorkKind.Judge => await InvokeJudge(provider, tool, inputValue!, ct).ConfigureAwait(false),
                _ => throw new InvalidOperationException($"Unsupported AI work kind '{tool.Kind}'.")
            };

            var payload = await McpJson.FromApplicationObject(result, provider, caller, ct).ConfigureAwait(false);
            var diagnostics = new JsonObject
            {
                ["aiWork"] = true,
                ["kind"] = tool.Kind.ToString(),
                ["workType"] = tool.WorkType.Name,
                ["shortCircuited"] = false
            };

            return McpToolExecutionResult.SuccessResult(
                payload,
                shortCircuit: null,
                new Dictionary<string, string>(),
                [],
                diagnostics);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AiReachRefusedException refusal)
        {
            _logger.LogInformation("AI work tool '{Tool}' was not sent to '{Source}': {Message}", tool.Name, refusal.SourceId, refusal.Message);
            return ProblemResult(
                tool,
                McpErrorCodes.Forbidden,
                new Problem(
                    StatusCodes.Status403Forbidden,
                    refusal.Message,
                    Errors: new Dictionary<string, string[]> { ["source"] = [refusal.SourceId] }));
        }
        catch (Exception ex)
        {
            var reference = McpFailure.Reference();
            _logger.LogError(ex, "AI work tool '{Tool}' ({WorkType}) failed (reference {Reference}).", tool.Name, tool.WorkType.Name, reference);
            return McpToolExecutionResult.Failure(
                McpErrorCodes.ExecutionError,
                McpFailure.Say(ex, reference),
                new JsonObject
                {
                    ["aiWork"] = true,
                    ["kind"] = tool.Kind.ToString(),
                    ["workType"] = tool.WorkType.Name,
                    ["tool"] = tool.Name,
                    ["reason"] = "execution_error"
                });
        }
    }

    private sealed class EntityLoadDispatch(
        McpAiWorkExecutor owner,
        IServiceProvider provider,
        McpAiWorkTool tool,
        object typedKey,
        string? partition,
        ClaimsPrincipal caller,
        CancellationToken ct) : IEntityKeyVisitor<Task<(object? Entity, McpToolExecutionResult? Failure)>>
    {
        public Task<(object? Entity, McpToolExecutionResult? Failure)> Visit<TEntity, TKey>()
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => owner.LoadEntity<TEntity, TKey>(provider, tool, (TKey)typedKey, partition, caller, ct);
    }

    private async Task<(object? Entity, McpToolExecutionResult? Failure)> LoadEntity<TEntity, TKey>(
        IServiceProvider provider,
        McpAiWorkTool tool,
        TKey key,
        string? partition,
        ClaimsPrincipal caller,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        using var partitionScope = string.IsNullOrWhiteSpace(partition) ? null : EntityContext.With(partition: partition);

        var endpointService = provider.GetService<IEntityEndpointService<TEntity>>();
        TEntity? entity;

        if (endpointService is not null)
        {
            var builder = provider.GetRequiredService<EntityRequestContextBuilder>();
            var context = builder.Build(new QueryOptions(), ct, httpContext: null, user: caller);
            var modelResult = await endpointService.GetById(new EntityGetByIdRequest
            {
                Context = context,
                Id = key,
                Set = partition
            }).ConfigureAwait(false);

            if (modelResult.DeniedDecision is { } denied)
            {
                return (null, AccessDeniedResult(tool, denied, caller));
            }

            if (modelResult.IsShortCircuited)
            {
                if (modelResult.ShortCircuitResult is ObjectResult { Value: Problem problem })
                {
                    return (null, ProblemResult(tool, ErrorCodeForStatus(problem.Status), problem));
                }

                return (null, ProblemResult(
                    tool,
                    McpErrorCodes.NotFound,
                    new Problem(StatusCodes.Status404NotFound, Answers.Nothing)));
            }

            entity = modelResult.Model;
        }
        else
        {
            // SEC-0043: with no endpoint service the tool reaches the row only through the entity gate's read admission.
            var admission = await provider.GetRequiredService<IEntityGate>()
                .Admit<TEntity>(caller, EntityAuthorizeActions.Read, ct).ConfigureAwait(false);
            if (admission.Admitted is not { } admitted)
            {
                return (null, AccessDeniedResult(tool, admission.Decision!, caller));
            }

            entity = await admitted.Get(key, ct).ConfigureAwait(false);
        }

        if (entity is null)
        {
            return (null, ProblemResult(
                tool,
                McpErrorCodes.NotFound,
                new Problem(StatusCodes.Status404NotFound, Answers.Nothing)));
        }

        return (entity, null);
    }

    private static async Task<object?> InvokePlaybook(
        IServiceProvider provider,
        McpAiWorkTool tool,
        object inputValue,
        CancellationToken ct)
    {
        var executeMethod = tool.WorkType.GetMethod(
            nameof(AiPlaybook<object, object>.Execute),
            BindingFlags.Public | BindingFlags.Instance,
            binder: null,
            types: [tool.InputType, typeof(CancellationToken)],
            modifiers: null);

        var isExecuteOverridden = executeMethod is not null
            && executeMethod.DeclaringType is { } declaringType
            && (!declaringType.IsGenericType || declaringType.GetGenericTypeDefinition() != typeof(AiPlaybook<,>));

        object? invokedResult;
        if (isExecuteOverridden && executeMethod is not null)
        {
            var instance = ActivatorUtilities.CreateInstance(provider, tool.WorkType);
            invokedResult = InvokeUnwrapping(executeMethod, instance, [inputValue, ct]);
        }
        else
        {
            var staticRunWithCt = tool.WorkType.GetMethod(
                "Run",
                BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: [tool.InputType, typeof(CancellationToken)],
                modifiers: null);

            if (staticRunWithCt is not null)
            {
                invokedResult = InvokeUnwrapping(staticRunWithCt, null, [inputValue, ct]);
            }
            else
            {
                var staticRunSingle = tool.WorkType.GetMethod(
                    "Run",
                    BindingFlags.Public | BindingFlags.Static,
                    binder: null,
                    types: [tool.InputType],
                    modifiers: null);

                if (staticRunSingle is not null)
                {
                    invokedResult = InvokeUnwrapping(staticRunSingle, null, [inputValue]);
                }
                else if (executeMethod is not null)
                {
                    var instance = ActivatorUtilities.CreateInstance(provider, tool.WorkType);
                    invokedResult = InvokeUnwrapping(executeMethod, instance, [inputValue, ct]);
                }
                else
                {
                    throw new NotSupportedException(
                        $"{tool.WorkType.Name} does not override Execute or declare a public static Run({tool.InputType.Name}, CancellationToken) method.");
                }
            }
        }

        return await UnwrapAwaitable(invokedResult).ConfigureAwait(false);
    }

    private static async Task<object?> InvokeJudge(
        IServiceProvider provider,
        McpAiWorkTool tool,
        object inputValue,
        CancellationToken ct)
    {
        var instance = (AiJudge)ActivatorUtilities.CreateInstance(provider, tool.WorkType);
        if (tool.IsGenericJudge)
        {
            var evalMethod = tool.WorkType.GetMethod(
                nameof(AiJudge<object>.Evaluate),
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: [tool.InputType, typeof(CancellationToken)],
                modifiers: null)
                ?? throw new MissingMethodException(tool.WorkType.FullName, nameof(AiJudge<object>.Evaluate));

            var raw = InvokeUnwrapping(evalMethod, instance, [inputValue, ct]);
            return await UnwrapAwaitable(raw).ConfigureAwait(false);
        }

        var (candidate, reference) = ((string Candidate, string? Reference))inputValue;
        return await instance.Evaluate(candidate, reference, ct).ConfigureAwait(false);
    }

    private static object? InvokeUnwrapping(MethodInfo method, object? target, object?[] args)
    {
        try
        {
            return method.Invoke(target, args);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
            throw;
        }
    }

    private static async Task<object?> UnwrapAwaitable(object? result)
    {
        switch (result)
        {
            case Task task:
                await task.ConfigureAwait(false);
                var taskType = task.GetType();
                return taskType.IsGenericType ? taskType.GetProperty("Result")?.GetValue(task) : null;

            case ValueTask valueTask:
                await valueTask.ConfigureAwait(false);
                return null;

            case { } genericValueTask when genericValueTask.GetType().IsGenericType
                && genericValueTask.GetType().GetGenericTypeDefinition() == typeof(ValueTask<>):
                var asTask = (Task)genericValueTask.GetType().GetMethod(nameof(ValueTask<int>.AsTask))!.Invoke(genericValueTask, null)!;
                await asTask.ConfigureAwait(false);
                return asTask.GetType().GetProperty("Result")?.GetValue(asTask);

            default:
                return result;
        }
    }

    private static async Task<AuthorizeDecision?> CheckTypeAccess(
        IServiceProvider provider,
        Type targetType,
        string action,
        ClaimsPrincipal caller,
        CancellationToken ct)
    {
        var authorize = provider.GetService<IAuthorize>();
        if (authorize is not null)
        {
            return await EntityAuthorization.Decide(authorize, caller, action, targetType, ct).ConfigureAwait(false);
        }

        var gateCache = provider.GetService<IAccessGateCache>();
        var gate = gateCache?.GetOrCompile(targetType) ?? AccessGateCache.Compile(targetType);
        var decision = AccessGateEvaluator.Evaluate(gate.For(action), caller, ownerSatisfied: caller.Identity?.IsAuthenticated == true);
        return decision is AuthorizeDecision.Allow ? null : decision;
    }

    private static McpToolExecutionResult AccessDeniedResult(
        McpAiWorkTool tool,
        AuthorizeDecision decision,
        ClaimsPrincipal caller)
    {
        if (decision is AuthorizeDecision.Refuse refuse)
        {
            var refusedProblem = Answers.Refused(caller, refuse.Reason) is ObjectResult { Value: Problem p }
                ? p
                : new Problem(StatusCodes.Status403Forbidden, refuse.Reason.Text, refuse.Reason.Word);
            return ProblemResult(tool, ErrorCodeForStatus(refusedProblem.Status), refusedProblem);
        }

        if (decision is AuthorizeDecision.Absent)
        {
            return ProblemResult(
                tool,
                McpErrorCodes.NotFound,
                new Problem(StatusCodes.Status404NotFound, Answers.Nothing));
        }

        var challenged = decision is AuthorizeDecision.Challenge;
        var status = challenged ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
        var message = challenged
            ? $"Authentication is required to call '{tool.Name}'."
            : $"The caller may not call '{tool.Name}'.";
        return ProblemResult(
            tool,
            challenged ? McpErrorCodes.Unauthenticated : McpErrorCodes.Forbidden,
            new Problem(status, message));
    }

    private static McpToolExecutionResult ProblemResult(McpAiWorkTool tool, string errorCode, Problem problem)
    {
        var problemJson = ToolAnswers.Json(problem);
        var message = $"'{tool.Name}' was refused ({problem.Status}): {ToolAnswers.Say(problem.Status, problemJson) ?? problem.Detail ?? problem.Title}";
        var diagnostics = new JsonObject
        {
            ["aiWork"] = true,
            ["kind"] = tool.Kind.ToString(),
            ["workType"] = tool.WorkType.Name,
            ["shortCircuited"] = true,
            ["shortCircuitStatusCode"] = problem.Status
        };
        return McpToolExecutionResult.Refused(
            errorCode,
            message,
            problemJson.DeepClone(),
            new Dictionary<string, string>(),
            [],
            diagnostics,
            problemJson);
    }

    private static string ErrorCodeForStatus(int status) => status switch
    {
        StatusCodes.Status401Unauthorized => McpErrorCodes.Unauthenticated,
        StatusCodes.Status403Forbidden => McpErrorCodes.Forbidden,
        StatusCodes.Status404NotFound => McpErrorCodes.NotFound,
        _ => McpErrorCodes.Rejected,
    };

    private static object ConvertKey(JsonNode node, Type keyType)
    {
        if (keyType == typeof(string))
        {
            return McpJson.TryGetStrictString(node, out var str) ? (str ?? "") : McpJson.ToCompactJson(node);
        }

        if (keyType == typeof(Guid))
        {
            var text = McpJson.AsString(node);
            if (string.IsNullOrWhiteSpace(text) || !Guid.TryParse(text, out var guid))
            {
                throw new JsonException($"Invalid Guid value '{text}'.");
            }
            return guid;
        }

        return node.Deserialize(keyType, KoanJson.WireOptions)
            ?? throw new JsonException($"Unable to convert key value to {keyType.Name}.");
    }
}
