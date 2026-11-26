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

    protected override async Task<bool> ValidateServiceHealth(
        string serviceUrl,
        DiscoveryContext context,
        CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = context.HealthCheckTimeout };
        var endpoint = new Uri(
            new Uri(serviceUrl.TrimEnd('/') + "/"),
            ModelsPath.TrimStart('/'));
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);

        if (context.Parameters?.TryGetValue("apiKey", out var keyValue) == true
            && keyValue is string apiKey
            && !string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return false;

        if (context.Parameters?.TryGetValue("requiredModel", out var modelValue) != true
            || modelValue is not string requiredModel
            || string.IsNullOrWhiteSpace(requiredModel))
        {
            return true;
        }

        var payload = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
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
