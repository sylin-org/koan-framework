using Koan.AI.Contracts.Models;
using Koan.AI.Web.Options;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.AI.Web.Authorization;

/// <summary>
/// The one place a request bound from HTTP is admitted before it reaches the AI pipeline: size and token caps, a model
/// name that cannot be read as a command-line switch, and the caller-chosen source and vendor option bag, which are
/// honored outside Production and refused in Production unless the operator consents.
/// </summary>
public sealed class AiCallerBoundary(
    IOptions<AiWebOptions> options,
    KoanEnvironment environment,
    ILogger<AiCallerBoundary> logger)
{
    private static readonly KoanMagic CallerRoutingMagic = new(
        Capability: "caller-chosen AI source and vendor options",
        Risk: "an HTTP caller can pick any composed source, including the most expensive or a subscription CLI, and set provider payload fields such as tools or token limits",
        Remedy: "set Koan:AI:Web:AllowCallerRoutingInProduction=true");

    private readonly AiWebOptions _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
    private readonly KoanEnvironment _environment = environment ?? throw new ArgumentNullException(nameof(environment));
    private readonly ILogger<AiCallerBoundary> _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    private int _announced;

    /// <summary>Admits a chat request, returning the copy that may reach the pipeline, or the refusal to answer.</summary>
    public bool TryAdmit(AiChatRequest request, out AiChatRequest admitted, out ObjectResult? refusal)
    {
        admitted = request;
        refusal = null;

        if (IsSwitchLike(request.Model))
        {
            refusal = new Problem(StatusCodes.Status400BadRequest, "The model name is not valid.").ToResult();
            return false;
        }

        var limit = _options.MaxInputCharacters;
        if (limit > 0)
        {
            long total = 0;
            foreach (var message in request.Messages ?? [])
            {
                total += message?.Content?.Length ?? 0;
                foreach (var part in message?.Parts ?? [])
                {
                    total += part?.Text?.Length ?? 0;
                }
            }

            if (total > limit)
            {
                refusal = TooLarge($"The prompt exceeds the maximum allowed size of {limit} characters.");
                return false;
            }
        }

        var options = request.Options;
        var cap = _options.MaxOutputTokens;
        if (cap > 0 && (options?.MaxOutputTokens is null || options.MaxOutputTokens > cap))
        {
            options = (options ?? new AiPromptOptions()) with { MaxOutputTokens = cap };
        }

        var route = request.Route;
        if (!CallerRoutingAllowed())
        {
            route = null;
            if (options?.VendorOptions is not null)
            {
                options = options with { VendorOptions = null };
            }
        }

        admitted = request with { Options = options, Route = route };
        return true;
    }

    /// <summary>Admits an embeddings request, or returns the refusal to answer.</summary>
    public bool TryAdmit(AiEmbeddingsRequest request, out ObjectResult? refusal)
    {
        refusal = null;

        if (IsSwitchLike(request.Model))
        {
            refusal = new Problem(StatusCodes.Status400BadRequest, "The model name is not valid.").ToResult();
            return false;
        }

        var inputs = request.Input ?? [];
        if (_options.MaxEmbeddingInputs > 0 && inputs.Count > _options.MaxEmbeddingInputs)
        {
            refusal = TooLarge($"The request exceeds the maximum of {_options.MaxEmbeddingInputs} embedding inputs.");
            return false;
        }

        var limit = _options.MaxInputCharacters;
        if (limit > 0 && inputs.Sum(static input => (long)(input?.Length ?? 0)) > limit)
        {
            refusal = TooLarge($"The inputs exceed the maximum allowed size of {limit} characters.");
            return false;
        }

        return true;
    }

    private static bool IsSwitchLike(string? model) => model is not null && model.TrimStart().StartsWith('-');

    private static ObjectResult TooLarge(string detail) => new Problem(StatusCodes.Status413PayloadTooLarge, detail).ToResult();

    private bool CallerRoutingAllowed()
    {
        var posture = _environment.Snapshot;
        var magic = CallerRoutingMagic with { Consent = _options.AllowCallerRoutingInProduction };
        if (Interlocked.Exchange(ref _announced, 1) == 0)
        {
            KoanEnv.Gate.Announce(magic, posture, _logger);
        }

        return KoanEnv.Gate.Allows(magic, posture);
    }
}
