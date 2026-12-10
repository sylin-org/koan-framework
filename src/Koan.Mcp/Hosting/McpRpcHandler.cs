using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Koan.Mcp.Execution;
using Koan.Mcp.Options;
using Koan.Mcp.Resources;
using Koan.Web.Endpoints;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StreamJsonRpc;

namespace Koan.Mcp.Hosting;

public sealed class McpRpcHandler
{
    private readonly McpEntityRegistry _registry;
    private readonly EndpointToolExecutor _executor;
    private readonly ILogger<McpRpcHandler> _logger;
    private readonly IServiceProvider _services;
    private readonly IOptions<McpServerOptions> _serverOptions;
    private readonly Koan.Mcp.CustomTools.McpCustomToolRegistry? _customTools;
    private readonly Koan.Mcp.CustomTools.McpCustomToolInvoker? _customInvoker;
    private readonly Koan.Mcp.CustomTools.McpAiWorkRegistry? _aiWorks;
    private readonly McpAiWorkExecutor? _aiWorkExecutor;
    private readonly IReadOnlyList<Koan.Mcp.Resources.IMcpResourceProvider> _resourceProviders;

    public McpRpcHandler(
        McpEntityRegistry registry,
        EndpointToolExecutor executor,
        IServiceProvider services,
        IOptions<McpServerOptions> serverOptions,
        ILogger<McpRpcHandler> logger)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _serverOptions = serverOptions ?? throw new ArgumentNullException(nameof(serverOptions));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _customTools = services.GetService<Koan.Mcp.CustomTools.McpCustomToolRegistry>();
        _customInvoker = services.GetService<Koan.Mcp.CustomTools.McpCustomToolInvoker>();
        _aiWorks = services.GetService<Koan.Mcp.CustomTools.McpAiWorkRegistry>();
        _aiWorkExecutor = services.GetService<McpAiWorkExecutor>();
        _resourceProviders = services.GetServices<Koan.Mcp.Resources.IMcpResourceProvider>().ToArray();
    }

    /// <summary>WEB-0072 — the MCP <c>initialize</c> handshake.</summary>
    [JsonRpcMethod("initialize", UseSingleObjectParameterDeserialization = true)]
    public Task<InitializeResult> Initialize(InitializeParams? parameters, CancellationToken cancellationToken)
        => BuildInitializeResult(parameters, cancellationToken);

    public const string DefaultProtocolVersion = "2025-11-25";

    internal static readonly IReadOnlySet<string> SupportedProtocolVersions =
        new HashSet<string>(StringComparer.Ordinal) { DefaultProtocolVersion, "2025-06-18", "2025-03-26", "2024-11-05" };

    internal IServiceProvider Services => _services;

    internal async Task<InitializeResult> BuildInitializeResult(InitializeParams? parameters, CancellationToken cancellationToken)
    {
        var app = Koan.Core.KoanEnv.CurrentSnapshot.Application;
        var instructions = await McpInstructions.Of(_services, _serverOptions.Value, cancellationToken).ConfigureAwait(false);
        var named = _services?.GetService(typeof(IMcpInstructions)) is IMcpInstructions provider ? await provider.Name(cancellationToken).ConfigureAwait(false) : null;

        return new InitializeResult
        {
            ProtocolVersion = parameters?.ProtocolVersion is { } asked && SupportedProtocolVersions.Contains(asked) ? asked : DefaultProtocolVersion,
            Capabilities = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
                ["resources"] = new JsonObject { ["listChanged"] = false },
            },
            ServerInfo = new ServerInfo
            {
                Name = string.IsNullOrWhiteSpace(named) ? app.Name : named,
                Version = McpInstructions.Version(),
            },
            Instructions = instructions,
        };
    }

    public static ClaimsPrincipal StdioPrincipal()
        => Koan.Web.Authorization.OriginStamp.Apply(new ClaimsPrincipal(), Koan.Web.Authorization.OriginTier.Local);

    [JsonRpcMethod("tools/list")]
    public async Task<ToolsListResponse> ListTools(CancellationToken cancellationToken)
    {
        var exposed = await ListExposedTools(cancellationToken).ConfigureAwait(false);
        var gates = _services.GetRequiredService<Koan.Web.Authorization.IAccessGateCache>();
        using var visibility = McpVerbVisibility.For(_services.GetService<IServiceScopeFactory>(), gates, StdioPrincipal());
        var listed = new List<ToolDescriptor>(exposed.Tools.Count);
        foreach (var tool in exposed.Tools)
        {
            bool callable;
            if (_registry.TryGetTool(tool.Name, out var registration, out var definition))
            {
                callable = await visibility.Allows(registration, definition, cancellationToken).ConfigureAwait(false);
            }
            else if (_customTools is not null && _customTools.TryGet(tool.Name, out var custom))
            {
                callable = await visibility.Allows(custom, cancellationToken).ConfigureAwait(false);
            }
            else if (_aiWorks is not null && _aiWorks.TryGetMcpExposed(tool.Name, out var aiWork))
            {
                callable = await visibility.Allows(aiWork, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                callable = true;
            }
            if (callable) listed.Add(tool);
        }
        return new ToolsListResponse { Tools = listed.ToArray() };
    }

    internal Task<ToolsListResponse> ListExposedTools(CancellationToken cancellationToken)
    {
        var exposureMode = ResolveExposureMode();
        var toolsList = new List<ToolDescriptor>();

        if (McpExposure.ExposesTools(exposureMode))
        {
            var entityTools = _registry.Registrations
                .SelectMany(registration => registration.Tools.Select(tool => ToolDescriptor.From(registration, tool)));
            toolsList.AddRange(entityTools);

            if (_customTools is not null)
            {
                toolsList.AddRange(_customTools.Tools
                    .Where(tool => tool.OperationalToolsetKey is not { Length: > 0 } key || _serverOptions.Value.IsOperationalToolsetEnabled(key))
                    .OrderBy(tool => tool.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(ToolDescriptor.FromCustom));
            }

            if (_aiWorks is not null)
            {
                toolsList.AddRange(_aiWorks.Tools
                    .Where(static tool => tool.IsMcpExposed)
                    .OrderBy(static tool => tool.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(ToolDescriptor.FromAiWork));
            }
        }

        var response = new ToolsListResponse
        {
            Tools = toolsList.ToArray()
        };

        _logger.LogDebug(
            "Listing {Count} tools (exposure mode: {Mode})",
            toolsList.Count,
            exposureMode);

        return Task.FromResult(response);
    }

    [JsonRpcMethod("tools/call", UseSingleObjectParameterDeserialization = true)]
    public Task<CallToolResult> CallTool(ToolsCallParams parameters, CancellationToken cancellationToken)
        => CallToolFor(parameters, StdioPrincipal(), cancellationToken);

    // The *For methods take the caller as an argument, and a null caller is STDIO local trust: they are the dispatcher's, never a method a
    // JSON-RPC peer names, whose caller is the STDIO principal alone (SEC-0017).
    [JsonRpcIgnore]
    public async Task<CallToolResult> CallToolFor(ToolsCallParams parameters, ClaimsPrincipal? user, CancellationToken cancellationToken)
    {
        if (parameters is null) throw new ArgumentNullException(nameof(parameters));
        _logger.LogDebug("MCP tools/call for {Tool} invoked.", parameters.Name);

        var exposure = ResolveExposureMode();
        if (!McpExposure.ExposesTools(exposure))
        {
            return WithProblem(new CallToolResult
            {
                IsError = true,
                Content = new List<McpContent> { new McpContent { Type = "text", Text = $"Tool '{parameters.Name}' is not exposed under exposure mode '{exposure}'." } },
                Meta = new JsonObject { ["errorCode"] = McpErrorCodes.ExposureMode }
            }, Microsoft.AspNetCore.Http.StatusCodes.Status404NotFound);
        }

        if (_customTools is not null && _customInvoker is not null && _customTools.TryGet(parameters.Name, out var customTool))
        {
            if (customTool.Reads)
                return await _services.GetRequiredService<Koan.Mcp.CustomTools.AddressReader>().Read(parameters.Arguments, user, cancellationToken).ConfigureAwait(false);

            if (customTool.OperationalToolsetKey is { Length: > 0 } opsKey && !_serverOptions.Value.IsOperationalToolsetEnabled(opsKey))
            {
                return WithProblem(new CallToolResult
                {
                    IsError = true,
                    Content = new List<McpContent> { new McpContent { Type = "text", Text = $"Tool '{parameters.Name}' is not available — the operational toolset '{opsKey}' is disabled (Koan:Mcp:Operations:{opsKey})." } },
                    Meta = new JsonObject { ["errorCode"] = "absent" }
                }, Microsoft.AspNetCore.Http.StatusCodes.Status404NotFound);
            }

            var rehearsal = IsDryRunRequested(parameters.Arguments);
            if (customTool.Route is null || rehearsal)
            {
                var caller = Koan.Web.Endpoints.EntityRequestContextBuilder.NonHttpPrincipal(user);
                using var gate = McpVerbVisibility.For(_services.GetService<IServiceScopeFactory>(), _services.GetRequiredService<Koan.Web.Authorization.IAccessGateCache>(), caller);
                if (!await gate.Allows(customTool, cancellationToken).ConfigureAwait(false))
                    return caller.Identity?.IsAuthenticated == true
                        ? Refused(customTool, Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden, "This isn't open to you.")
                        : Refused(customTool, Microsoft.AspNetCore.Http.StatusCodes.Status401Unauthorized, "Sign in to do this.");
            }

            if (rehearsal)
            {
                return BuildCustomPartialRehearsal(customTool);
            }

            if (customTool.Route is not null)
            {
                return await _services.GetRequiredService<Koan.Mcp.CustomTools.RouteToolInvoker>().Invoke(customTool, parameters.Arguments, user, cancellationToken);
            }

            try
            {
                await using var scope = _services.CreateAsyncScope();
                var token = await _customInvoker.Invoke(customTool, parameters.Arguments, scope.ServiceProvider, user, cancellationToken);
                return BuildCustomResult(token);
            }
            catch (Koan.Data.Core.Commands.Refusal refusal)
            {
                var reason = refusal.Reason;
                var status = reason.Kind switch
                {
                    Koan.Data.Core.Commands.ReasonKind.Absent => Microsoft.AspNetCore.Http.StatusCodes.Status404NotFound,
                    Koan.Data.Core.Commands.ReasonKind.Gated => user?.Identity?.IsAuthenticated == true ? Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden : Microsoft.AspNetCore.Http.StatusCodes.Status401Unauthorized,
                    Koan.Data.Core.Commands.ReasonKind.Conflict => Microsoft.AspNetCore.Http.StatusCodes.Status409Conflict,
                    _ => Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest,
                };
                var errors = reason.Kind == Koan.Data.Core.Commands.ReasonKind.Absent
                    ? null
                    : reason.Errors is { Count: > 0 }
                        ? reason.Errors
                        : reason.Field is { } field
                            ? new Dictionary<string, string[]> { [field] = [reason.Text] }
                            : null;
                return Koan.Mcp.CustomTools.ToolAnswers.Refused(customTool.Name,
                    new Koan.Web.Controllers.Problem(status, reason.Kind == Koan.Data.Core.Commands.ReasonKind.Absent ? Koan.Web.Controllers.Answers.Nothing : reason.Text, reason.Word, errors), customTool.IsMutation);
            }
            catch (Koan.Data.Abstractions.Failures.UniqueValueConflictException conflict)
            {
                return Koan.Mcp.CustomTools.ToolAnswers.Refused(customTool.Name,
                    new Koan.Web.Controllers.Problem(
                        Microsoft.AspNetCore.Http.StatusCodes.Status409Conflict,
                        conflict.Message,
                        Koan.Data.Abstractions.Failures.DataFailure.ProblemWord(conflict.Failure.Kind, conflict.Failure.DataKind)),
                    customTool.IsMutation);
            }
            catch (Exception ex)
            {
                var reference = Koan.Mcp.Execution.McpFailure.Reference();
                _logger.LogError(ex, "Custom MCP tool '{Tool}' failed (reference {Reference}).", parameters.Name, reference);
                return Koan.Mcp.CustomTools.ToolAnswers.Refused(customTool.Name, new Koan.Web.Controllers.Problem(Microsoft.AspNetCore.Http.StatusCodes.Status500InternalServerError, Koan.Mcp.Execution.McpFailure.Say(ex, reference)), customTool.IsMutation);
            }
        }

        if (_aiWorks is not null && _aiWorkExecutor is not null && _aiWorks.TryGetMcpExposed(parameters.Name, out var aiWork))
        {
            var workResult = await _aiWorkExecutor.Execute(aiWork, parameters.Arguments, cancellationToken, user).ConfigureAwait(false);
            return ToCallToolResult(parameters.Name, workResult);
        }

        var result = await _executor.Execute(parameters.Name, parameters.Arguments, cancellationToken, user);
        return ToCallToolResult(parameters.Name, result);
    }

    private static CallToolResult Refused(Koan.Mcp.CustomTools.McpCustomTool tool, int status, string text)
        => Koan.Mcp.CustomTools.ToolAnswers.Refused(tool.Name, new Koan.Web.Controllers.Problem(status, text), tool.IsMutation);

    private static CallToolResult WithProblem(CallToolResult result, int status, JsonObject? answered = null)
    {
        var problem = answered ?? Koan.Mcp.CustomTools.ToolAnswers.Json(new Koan.Web.Controllers.Problem(status, result.Content.FirstOrDefault()?.Text));
        result.Meta ??= new JsonObject();
        result.Meta["status"] = McpJson.TryGetInt32(problem["status"], out var s) ? s : status;
        result.Meta["problem"] = problem.DeepClone();
        result.StructuredContent = problem.DeepClone();
        return result;
    }

    private static int StatusOf(string? code) => code switch
    {
        McpErrorCodes.Unauthenticated => Microsoft.AspNetCore.Http.StatusCodes.Status401Unauthorized,
        McpErrorCodes.Forbidden => Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden,
        McpErrorCodes.NotFound or McpErrorCodes.ToolNotFound or McpErrorCodes.ExposureMode
            => Microsoft.AspNetCore.Http.StatusCodes.Status404NotFound,
        McpErrorCodes.ServiceUnavailable => Microsoft.AspNetCore.Http.StatusCodes.Status503ServiceUnavailable,
        McpErrorCodes.ReadOnly => Microsoft.AspNetCore.Http.StatusCodes.Status405MethodNotAllowed,
        McpErrorCodes.ExecutionError or "unexpected_error" or "execution_failed" or null
            => Microsoft.AspNetCore.Http.StatusCodes.Status500InternalServerError,
        _ => Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest,
    };

    private static CallToolResult BuildCustomResult(JsonNode? result)
    {
        var text = McpJson.TryGetStrictString(result, out var str)
            ? str ?? string.Empty
            : McpJson.ToCompactJson(result);

        return new CallToolResult
        {
            Content = new List<McpContent> { new McpContent { Type = "text", Text = text } }
        };
    }

    private static bool IsDryRunRequested(JsonObject? arguments)
        => arguments is not null
           && McpJson.TryGetProperty(arguments, McpDryRun.ArgumentName, out _, out var value)
           && McpJson.TryGetBool(value, out var parsed)
           && parsed;

    private static CallToolResult BuildCustomPartialRehearsal(Koan.Mcp.CustomTools.McpCustomTool tool)
    {
        var declared = new JsonObject();
        if (tool.ReadOnly is bool readOnly) declared["readOnly"] = readOnly;
        if (tool.Destructive is bool destructive) declared["destructive"] = destructive;
        if (tool.Idempotent is bool idempotent) declared["idempotent"] = idempotent;

        var diagnostics = new JsonObject
        {
            ["dryRun"] = true,
            ["rehearsable"] = false,
            ["reason"] = "custom-verb-uninspectable",
            ["tool"] = tool.Name
        };
        if (declared.Count > 0) diagnostics["declaredEffects"] = declared;

        return new CallToolResult
        {
            Content = new List<McpContent>
            {
                new McpContent
                {
                    Type = "text",
                    Text = $"Not executed. Dry-run rehearsal is not available for custom verb '{tool.Name}': its effects are not framework-inspectable (AN11/A10). Call without dry_run to execute it for real."
                }
            },
            Meta = new JsonObject { ["diagnostics"] = diagnostics }
        };
    }

    [JsonRpcMethod("ping")]
    public Task<JsonObject> Ping() => Task.FromResult(new JsonObject());

    [JsonRpcMethod("resources/list")]
    public Task<ResourcesListResponse> ListResources(CancellationToken cancellationToken)
        => Task.FromResult(ListResourcesFor(StdioPrincipal()));

    [JsonRpcMethod("resources/read", UseSingleObjectParameterDeserialization = true)]
    public Task<ReadResourceResult> ReadResource(ReadResourceParams parameters, CancellationToken cancellationToken)
        => Task.FromResult(ReadResourceFor(parameters?.Uri, StdioPrincipal()));

    [JsonRpcIgnore]
    public ResourcesListResponse ListResourcesFor(ClaimsPrincipal? user)
    {
        var resources = _resourceProviders
            .SelectMany(provider => provider.List(user))
            .Select(r => new ResourceDescriptor
            {
                Uri = r.Uri,
                Name = r.Name,
                Description = r.Description,
                MimeType = r.MimeType
            })
            .ToArray();

        return new ResourcesListResponse { Resources = resources };
    }

    [JsonRpcIgnore]
    public ReadResourceResult ReadResourceFor(string? uri, ClaimsPrincipal? user)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            throw new StreamJsonRpc.LocalRpcException("Missing required 'uri' parameter.") { ErrorCode = -32602 };
        }

        foreach (var provider in _resourceProviders)
        {
            var contents = provider.Read(uri, user);
            if (contents is not null)
            {
                return new ReadResourceResult
                {
                    Contents = new[]
                    {
                        new ResourceContents { Uri = contents.Uri, MimeType = contents.MimeType, Text = contents.Text }
                    }
                };
            }
        }

        return new ReadResourceResult { Contents = Array.Empty<ResourceContents>() };
    }

    private McpExposureMode ResolveExposureMode() => McpExposure.Resolve(_serverOptions.Value);

    public sealed class ToolsCallParams
    {
        [JsonPropertyName("name")]
        public required string Name { get; init; }

        [JsonPropertyName("arguments")]
        public JsonObject? Arguments { get; init; }
    }

    public sealed class ReadResourceParams
    {
        [JsonPropertyName("uri")]
        public string? Uri { get; init; }
    }

    public sealed class InitializeParams
    {
        [JsonPropertyName("protocolVersion")]
        public string? ProtocolVersion { get; init; }
    }

    public sealed class InitializeResult
    {
        [JsonPropertyName("protocolVersion")]
        public required string ProtocolVersion { get; init; }

        [JsonPropertyName("capabilities")]
        public required JsonObject Capabilities { get; init; }

        [JsonPropertyName("serverInfo")]
        public required ServerInfo ServerInfo { get; init; }

        [JsonPropertyName("instructions")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Instructions { get; init; }
    }

    public sealed class ServerInfo
    {
        [JsonPropertyName("name")]
        public required string Name { get; init; }

        [JsonPropertyName("version")]
        public required string Version { get; init; }
    }

    public sealed class ResourcesListResponse
    {
        [JsonPropertyName("resources")]
        public IReadOnlyList<ResourceDescriptor> Resources { get; init; } = [];
    }

    public sealed class ResourceDescriptor
    {
        [JsonPropertyName("uri")]
        public required string Uri { get; init; }

        [JsonPropertyName("name")]
        public required string Name { get; init; }

        [JsonPropertyName("description")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Description { get; init; }

        [JsonPropertyName("mimeType")]
        public required string MimeType { get; init; }
    }

    public sealed class ReadResourceResult
    {
        [JsonPropertyName("contents")]
        public IReadOnlyList<ResourceContents> Contents { get; init; } = [];
    }

    public sealed class ResourceContents
    {
        [JsonPropertyName("uri")]
        public required string Uri { get; init; }

        [JsonPropertyName("mimeType")]
        public required string MimeType { get; init; }

        [JsonPropertyName("text")]
        public required string Text { get; init; }
    }

    public sealed class ToolsListResponse
    {
        [JsonPropertyName("tools")]
        public IReadOnlyList<ToolDescriptor> Tools { get; init; } = [];
    }

    public sealed class ToolDescriptor
    {
        [JsonPropertyName("name")]
        public required string Name { get; init; }

        [JsonPropertyName("description")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Description { get; init; }

        [JsonPropertyName("inputSchema")]
        public required JsonObject InputSchema { get; init; }

        [JsonPropertyName("outputSchema")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public JsonObject? OutputSchema { get; init; }

        [JsonPropertyName("annotations")]
        public required JsonObject Annotations { get; init; }

        [JsonPropertyName("metadata")]
        public required JsonObject Metadata { get; init; }

        internal static JsonObject BuildAnnotations(string? title, bool? readOnly = null, bool? destructive = null, bool? idempotent = null, bool? openWorld = null)
        {
            var annotations = new JsonObject();
            if (!string.IsNullOrWhiteSpace(title)) annotations["title"] = title;
            if (readOnly is bool ro) annotations["readOnlyHint"] = ro;
            if (destructive is bool d) annotations["destructiveHint"] = d;
            if (idempotent is bool i) annotations["idempotentHint"] = i;
            if (openWorld is bool o) annotations["openWorldHint"] = o;
            return annotations;
        }

        internal static (bool ReadOnly, bool Destructive, bool Idempotent) HintsForOperation(EntityEndpointOperationKind kind) => kind switch
        {
            EntityEndpointOperationKind.Collection or EntityEndpointOperationKind.Query
                or EntityEndpointOperationKind.GetNew or EntityEndpointOperationKind.GetById => (true, false, true),
            EntityEndpointOperationKind.Upsert or EntityEndpointOperationKind.UpsertMany => (false, true, true),
            EntityEndpointOperationKind.Delete or EntityEndpointOperationKind.DeleteMany
                or EntityEndpointOperationKind.DeleteByQuery or EntityEndpointOperationKind.DeleteAll => (false, true, false),
            _ => (false, true, false)
        };

        public static ToolDescriptor From(McpEntityRegistration registration, McpToolDefinition tool)
        {
            var metadata = new JsonObject
            {
                ["entity"] = registration.DisplayName,
                ["operation"] = tool.IsSemanticSearch
                    ? "SemanticSearch"
                    : tool.IsSearch
                        ? "Search"
                        : tool.DomainMethod is not null
                            ? tool.DomainMethod.Name
                            : tool.TransitionVerb is not null
                                ? $"Transition:{tool.TransitionVerb}"
                                : tool.Operation.ToString(),
                ["returnsCollection"] = tool.ReturnsCollection,
                ["isMutation"] = tool.IsMutation
            };

            bool readOnly;
            bool destructive;
            bool idempotent;
            if (tool.DomainMethod is { } domainMethod)
            {
                readOnly = domainMethod.IsDefined(typeof(McpReadOnlyAttribute), inherit: true) || !tool.IsMutation;
                destructive = domainMethod.IsDefined(typeof(McpDestructiveAttribute), inherit: true) || tool.IsMutation;
                idempotent = domainMethod.IsDefined(typeof(McpIdempotentAttribute), inherit: true);
            }
            else
            {
                (readOnly, destructive, idempotent) = HintsForOperation(tool.Operation);
            }

            return new ToolDescriptor
            {
                Name = tool.Name,
                Description = tool.Description,
                InputSchema = tool.InputSchema,
                Annotations = BuildAnnotations(Koan.Mcp.CustomTools.ToolName.Title(tool.Name), readOnly, destructive, idempotent, openWorld: false),
                Metadata = metadata
            };
        }

        public static ToolDescriptor FromCustom(Koan.Mcp.CustomTools.McpCustomTool tool)
        {
            var metadata = new JsonObject
            {
                ["custom"] = true,
                ["isMutation"] = tool.IsMutation
            };

            return new ToolDescriptor
            {
                Name = tool.Name,
                Description = tool.Description,
                InputSchema = tool.InputSchema,
                OutputSchema = tool.OutputSchema,
                Annotations = BuildAnnotations(Koan.Mcp.CustomTools.ToolName.Title(tool.Name), tool.ReadOnly, tool.Destructive, tool.Idempotent, tool.OpenWorld),
                Metadata = metadata
            };
        }

        public static ToolDescriptor FromAiWork(Koan.Mcp.CustomTools.McpAiWorkTool tool)
        {
            var metadata = new JsonObject
            {
                ["aiWork"] = true,
                ["kind"] = tool.Kind.ToString(),
                ["workType"] = tool.WorkType.Name,
                ["isMutation"] = tool.IsMutation
            };

            bool? readOnly = tool.Kind == Koan.Mcp.CustomTools.McpAiWorkKind.Judge ? true : null;
            return new ToolDescriptor
            {
                Name = tool.Name,
                Description = tool.Description,
                InputSchema = tool.InputSchema,
                Annotations = BuildAnnotations(Koan.Mcp.CustomTools.ToolName.Title(tool.Name), readOnly, destructive: null, idempotent: null, openWorld: false),
                Metadata = metadata
            };
        }
    }

    public sealed class ToolsCallResult
    {
        public bool Success { get; init; }
        public JsonNode? Result { get; init; }
        public JsonNode? ShortCircuit { get; init; }
        public JsonObject Headers { get; init; } = new();
        public JsonArray Warnings { get; init; } = new();
        public JsonObject Diagnostics { get; init; } = new();
        public string? ErrorCode { get; init; }
        public string? ErrorMessage { get; init; }

        public static ToolsCallResult FromExecution(string toolName, McpToolExecutionResult execution)
        {
            if (execution.Success)
            {
                return new ToolsCallResult
                {
                    Success = true,
                    Result = execution.Payload,
                    ShortCircuit = execution.ShortCircuit,
                    Headers = ToJsonObject(execution.Headers),
                    Warnings = ToJsonArray(execution.Warnings),
                    Diagnostics = execution.Diagnostics
                };
            }
            var diagnostics = (execution.Diagnostics.DeepClone() as JsonObject) ?? new JsonObject();
            diagnostics["tool"] = toolName;
            diagnostics["error"] = execution.ErrorCode ?? McpErrorCodes.ExecutionError;

            return new ToolsCallResult
            {
                Success = false,
                ShortCircuit = execution.ShortCircuit,
                Headers = ToJsonObject(execution.Headers),
                Warnings = ToJsonArray(execution.Warnings),
                Diagnostics = diagnostics,
                ErrorCode = execution.ErrorCode ?? McpErrorCodes.ExecutionError,
                ErrorMessage = execution.ErrorMessage
            };
        }
    }

    private static CallToolResult ToCallToolResult(string toolName, McpToolExecutionResult execution)
    {
        if (execution.Success)
        {
            return new CallToolResult
            {
                Content = new List<McpContent>
                {
                    new McpContent
                    {
                        Type = "text",
                        Text = execution.Payload is null ? "" : McpJson.ToCompactJson(execution.Payload)
                    }
                },
                Meta = new JsonObject
                {
                    ["shortCircuit"] = execution.ShortCircuit?.DeepClone(),
                    ["headers"] = ToJsonObject(execution.Headers),
                    ["warnings"] = ToJsonArray(execution.Warnings),
                    ["diagnostics"] = execution.Diagnostics.DeepClone()
                }
            };
        }
        else
        {
            var diagnostics = (execution.Diagnostics.DeepClone() as JsonObject) ?? new JsonObject();
            diagnostics["tool"] = toolName;
            diagnostics["error"] = execution.ErrorCode ?? McpErrorCodes.ExecutionError;

            return WithProblem(new CallToolResult
            {
                IsError = true,
                Content = new List<McpContent>
                {
                    new McpContent
                    {
                        Type = "text",
                        Text = execution.ErrorMessage ?? "Tool execution failed"
                    }
                },
                Meta = new JsonObject
                {
                    ["errorCode"] = execution.ErrorCode ?? McpErrorCodes.ExecutionError,
                    ["shortCircuit"] = execution.ShortCircuit?.DeepClone(),
                    ["headers"] = ToJsonObject(execution.Headers),
                    ["warnings"] = ToJsonArray(execution.Warnings),
                    ["diagnostics"] = diagnostics
                }
            }, StatusOf(execution.ErrorCode ?? McpErrorCodes.ExecutionError), execution.Problem);
        }
    }

    private static JsonObject ToJsonObject(IReadOnlyDictionary<string, string> headers)
    {
        var obj = new JsonObject();
        foreach (var kv in headers)
        {
            obj[kv.Key] = kv.Value;
        }
        return obj;
    }

    private static JsonArray ToJsonArray(IReadOnlyList<string> warnings)
    {
        var arr = new JsonArray();
        foreach (var warning in warnings)
        {
            arr.Add(warning);
        }
        return arr;
    }

    public sealed class CallToolResult
    {
        [JsonPropertyName("content")]
        public List<McpContent> Content { get; init; } = new();

        [JsonPropertyName("isError")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsError { get; set; }

        [JsonPropertyName("_meta")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public JsonObject? Meta { get; set; }

        [JsonPropertyName("structuredContent")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public JsonNode? StructuredContent { get; set; }
    }

    public sealed class McpContent
    {
        [JsonPropertyName("type")]
        public string Type { get; set; } = "text";

        [JsonPropertyName("text")]
        public string Text { get; set; } = "";
    }
}
