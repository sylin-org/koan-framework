using System;
using System.ComponentModel;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Routes;
using Koan.Core.Http;

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// Shared service discovery adapter base for OpenAI-compatible inference servers
/// that expose <c>/v1/models</c> and optionally require Bearer authentication or a loaded model.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class OpenAiCompatibleDiscoveryAdapterBase(
    IConfiguration configuration,
    ILogger logger,
    string connectionStringName)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    private const string ModelsPath = "/v1/models";

    protected override string? ReadExplicitConfiguration() =>
        _configuration.GetConnectionString(connectionStringName);

    protected override string? ReadAspireServiceDiscovery() =>
        _configuration[$"services:{ServiceName}:default:0"];

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ModelsPath.TrimStart('/'));
            using var response = await ProbeHttp(new Uri(route.TrimEnd('/') + "/"))
                .Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached("The server answered its model listing.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }

    /// <summary>
    /// Admits a server only when it lists the caller's required model, read with the caller's key, as discovery
    /// selected before the probe contract. The AI rebuild makes this its validate step.
    /// </summary>
    protected override async ValueTask<bool> Admits(string route, DiscoveryContext context, CancellationToken ct)
    {
        if (context.Parameters?.TryGetValue("requiredModel", out var modelValue) != true
            || modelValue is not string requiredModel
            || string.IsNullOrWhiteSpace(requiredModel))
        {
            return true;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, ModelsPath.TrimStart('/'));
        if (context.Parameters?.TryGetValue("apiKey", out var keyValue) == true
            && keyValue is string apiKey
            && !string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var response = await ProbeHttp(new Uri(route.TrimEnd('/') + "/"))
            .Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
        var payload = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return EndpointHasModel(payload, requiredModel);
    }

    private static bool EndpointHasModel(string payload, string requiredModel)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("data", out var models) ||
                models.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            foreach (var model in models.EnumerateArray())
            {
                if (model.ValueKind == JsonValueKind.Object &&
                    model.TryGetProperty("id", out var idProp))
                {
                    var candidate = idProp.ValueKind switch
                    {
                        JsonValueKind.String => idProp.GetString(),
                        JsonValueKind.Null or JsonValueKind.Undefined => null,
                        _ => idProp.ToString()
                    };
                    if (ModelMatches(candidate, requiredModel))
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool ModelMatches(string? candidate, string requiredModel) =>
        !string.IsNullOrWhiteSpace(candidate)
        && (string.Equals(candidate, requiredModel, StringComparison.OrdinalIgnoreCase)
            || string.Equals(candidate.Split(':')[0], requiredModel, StringComparison.OrdinalIgnoreCase));
}
