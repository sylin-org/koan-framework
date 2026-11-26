using System;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Koan.Data.Core.Commands;
using Koan.Mcp.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.CustomTools;

/// <summary>
/// Binds a custom tool's parameters (call arguments + injected <see cref="IServiceProvider"/> /
/// <see cref="CancellationToken"/>), invokes the static method, awaits a <see cref="Task"/>/
/// <see cref="ValueTask"/> result, and serializes the return value to a JSON node.
/// </summary>
public sealed class McpCustomToolInvoker
{
    public async Task<JsonNode?> Invoke(McpCustomTool tool, JsonObject? arguments, IServiceProvider services, ClaimsPrincipal? principal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(services);

        var args = new object?[tool.Parameters.Count];
        for (var i = 0; i < tool.Parameters.Count; i++)
        {
            var parameter = tool.Parameters[i];
            args[i] = parameter.Source switch
            {
                McpCustomToolParameterSource.CancellationToken => cancellationToken,
                McpCustomToolParameterSource.ServiceProvider => services,
                McpCustomToolParameterSource.Principal => principal,
                _ => await BindArgument(parameter, arguments, services, principal, cancellationToken).ConfigureAwait(false)
            };
        }

        // ARCH-0092 §H: static verbs invoke with a null target; an instance verb on a Toolset is invoked on a
        // DI-created instance (constructor dependencies resolved from the request scope).
        var target = tool.Method.IsStatic
            ? null
            : ActivatorUtilities.CreateInstance(services, tool.Method.DeclaringType!);

        object? result;
        try
        {
            result = tool.Method.Invoke(target, args);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            // Surface the real exception (the RPC layer maps it to a JSON-RPC error).
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(tie.InnerException);
            throw; // unreachable
        }

        switch (result)
        {
            case Task task:
                await task.ConfigureAwait(false);
                result = GetTaskResult(task);
                break;
            case ValueTask valueTask:
                await valueTask.ConfigureAwait(false);
                result = null;
                break;
            case { } genericValueTask when genericValueTask.GetType().IsGenericType
                && genericValueTask.GetType().GetGenericTypeDefinition() == typeof(ValueTask<>):
                var asTask = (Task)genericValueTask.GetType().GetMethod(nameof(ValueTask<int>.AsTask))!.Invoke(genericValueTask, null)!;
                await asTask.ConfigureAwait(false);
                result = GetTaskResult(asTask);
                break;
        }

        return await McpJson.FromApplicationObject(result, services, principal, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<object?> BindArgument(McpCustomToolParameter parameter, JsonObject? arguments,
        IServiceProvider services, ClaimsPrincipal? principal, CancellationToken cancellationToken)
    {
        if (arguments is not null
            && McpJson.TryGetProperty(arguments, parameter.Name, out _, out var node)
            && node is not null
            && node.GetValueKind() != JsonValueKind.Null)
        {
            var fields = await McpJson.Prepare(parameter.Type, services, principal, cancellationToken).ConfigureAwait(false);
            fields.DemandReplacement();
            try
            {
                return node.Deserialize(parameter.Type, McpJson.CreateApplicationOptions(fields));
            }
            catch (Exception ex) when (!fields.HasRestrictions &&
                (ex is JsonException or FormatException or InvalidCastException or ArgumentException or OverflowException))
            {
                throw new Refusal(Reason.Invalid($"{parameter.Name}: '{McpJson.ToCompactJson(node)}' cannot be read as {parameter.Type.Name}."));
            }
        }

        if (!parameter.IsOptional) throw new Refusal(Reason.Invalid($"{parameter.Name}: a value is required."));
        return parameter.DefaultValue;
    }

    private static object? GetTaskResult(Task task)
    {
        var type = task.GetType();
        if (!type.IsGenericType) return null; // non-generic Task → void

        var value = type.GetProperty("Result")?.GetValue(task);
        // Task (non-generic) surfaces as Task<VoidTaskResult> internally — treat as void.
        return value is not null && value.GetType().Name == "VoidTaskResult" ? null : value;
    }
}
