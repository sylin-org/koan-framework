using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koan.Canon;
using Koan.Canon.Web.Catalog;
using Koan.Canon.Web.Infrastructure;
using Koan.Canon.Web.Intake;
using Koan.Data.Core.Commands;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Koan.Web.Authorization;
using Koan.Web.Controllers;

namespace Koan.Canon.Web.Controllers;

/// <summary>
/// Canon-aware entity controller that routes writes through the canon runtime.
/// </summary>
/// <typeparam name="TModel">Canonical entity type.</typeparam>
public class CanonEntitiesController<TModel> : EntityReadController<TModel>
    where TModel : CanonEntity, new()
{
    private readonly ICanonRuntime _runtime;
    private readonly ICanonModelCatalog _catalog;

    public CanonEntitiesController(ICanonRuntime runtime, ICanonModelCatalog catalog)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));

        // Ensure a descriptor exists for this model so runtime routes remain deterministic.
        if (!_catalog.TryGetByType(typeof(TModel), out _))
        {
            throw new InvalidOperationException($"No canon model descriptor registered for type '{typeof(TModel).FullName}'.");
        }
    }

    // SEC-0044: an arrival only creates and its identity is resolved by match keys, so the body binds neither its id
    // nor its metadata; the formatter refuses a body that names either.
    [HttpPost("")]
    [Intake(ServerAssignsIdentity = true)]
    public virtual async Task<IActionResult> Upsert([FromBody][ValidateNever] TModel model, CancellationToken ct)
    {
        // SEC-0043: an arrival is a write of the model, admitted by the model's own [Access] gate before anything is weighed.
        var (admitted, refused) = await AdmitWrite(ct);
        if (refused is not null)
        {
            return refused;
        }

        if (model is null)
        {
            return this.Refused(Reason.Invalid("Request body is required."));
        }

        if (await OutsideWriteRows(admitted!, model, ct) is { } outside)
        {
            return outside;
        }

        var options = BuildOptionsFromRequest();
        var result = await _runtime.Canonize(model, options, ct);
        var response = CanonizationResponse<TModel>.FromResult(result);
        return result.Outcome switch
        {
            CanonizationOutcome.Failed => UnprocessableEntity(response),
            CanonizationOutcome.Parked => Accepted(response),
            _ => Ok(response)
        };
    }

    [HttpPost("bulk")]
    [Intake(ServerAssignsIdentity = true)]
    public virtual async Task<IActionResult> UpsertMany([FromBody][ValidateNever] IEnumerable<TModel> models, CancellationToken ct)
    {
        var (admitted, refused) = await AdmitWrite(ct);
        if (refused is not null)
        {
            return refused;
        }

        if (models is null)
        {
            return this.Refused(Reason.Invalid("Request body is required."));
        }

        var list = models.ToList();
        if (list.Count == 0)
        {
            return Ok(Array.Empty<CanonizationResponse<TModel>>());
        }

        // The whole batch is held to the caller's write rows before any item is canonized.
        foreach (var item in list)
        {
            if (item is not null && await OutsideWriteRows(admitted!, item, ct) is { } outside)
            {
                return outside;
            }
        }

        var options = BuildOptionsFromRequest();
        var responses = new List<CanonizationResponse<TModel>>(list.Count);
        foreach (var model in list)
        {
            var result = await _runtime.Canonize(model, options, ct);
            responses.Add(CanonizationResponse<TModel>.FromResult(result));
        }

        return Ok(responses);
    }

    // The reads this controller inherits go through the shared entity endpoint, which the same gate admits; the canon runtime
    // writes through its own pipeline, so the intake asks the gate for the write itself. The admission carries the rows the
    // caller may write; the answer is the admission, or the refusal.
    private async Task<(Admitted<TModel>? Admitted, IActionResult? Refused)> AdmitWrite(CancellationToken ct)
    {
        var gate = HttpContext.RequestServices.GetRequiredService<IEntityGate>();
        var admission = await gate.Admit<TModel>(User, EntityAuthorizeActions.Write, ct);
        return admission.Refused is { } reason ? (null, this.Refused(reason)) : (admission.Admitted, null);
    }

    // An arrival the caller's write rows do not reach is refused, and so is one whose match keys resolve to a stored canonical
    // record they do not reach: canonization merges into that record, so the stored row is held to the same rows as the
    // arrival (as Admitted.Upsert holds the stored row). An unconstrained admission reaches every arrival and record.
    private async Task<IActionResult?> OutsideWriteRows(Admitted<TModel> admitted, TModel model, CancellationToken ct)
    {
        var reaches = await admitted.Reaches(model, ct) && await ReachesStored(admitted, model, ct);
        return reaches
            ? null
            : this.Refused(Reason.Gated("outside-write-rows", "The caller's write access does not reach this record."));
    }

    // The canonical records the arrival's match keys resolve to, found the way canonization's matching resolves them.
    private async Task<bool> ReachesStored(Admitted<TModel> admitted, TModel model, CancellationToken ct)
    {
        if (admitted.Rows is null || HttpContext.RequestServices.GetService<ICanonPersistence>() is not { } persistence)
        {
            return true;
        }

        var rules = CanonModelRules.For(typeof(TModel));
        var tokens = new List<string>(rules.KeyProperties.Count + 1);
        foreach (var property in rules.KeyProperties)
        {
            var formatted = property.GetValue(model) is { } value
                ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
                : null;
            if (!string.IsNullOrWhiteSpace(formatted))
            {
                tokens.Add($"{property.Name}={formatted}");
            }
        }

        if (tokens.Count > 1)
        {
            tokens.Add(string.Join('|', tokens));
        }

        var entityType = typeof(TModel).FullName ?? typeof(TModel).Name;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in tokens)
        {
            var index = await persistence.GetIndex(entityType, token, ct);
            if (string.IsNullOrWhiteSpace(index?.CanonicalId) || !seen.Add(index.CanonicalId))
            {
                continue;
            }

            var stored = await persistence.GetCanonical<TModel>(index.CanonicalId, ct);
            if (stored is not null && !await admitted.Reaches(stored, ct))
            {
                return false;
            }
        }

        return true;
    }

    private CanonizationOptions BuildOptionsFromRequest()
    {
        var options = CanonizationOptions.Default.Copy();
        var request = HttpContext?.Request;
        if (request is null)
        {
            return options;
        }

        var query = request.Query;

        // SEC-0044: the source a Keep.From rule weighs is the admitted caller's, through the application's mapping;
        // an origin the request states (X-Canon-Origin, ?origin=) names its own authority and is not read.
        if (HttpContext!.RequestServices.GetService<ICanonSourceMapping>()?.SourceOf(User) is { Length: > 0 } source)
        {
            options = options.WithOrigin(source);
        }

        if (TryGetCorrelationId(out var correlationIdValue) && correlationIdValue is { Length: > 0 } correlationId)
        {
            options = options with { CorrelationId = correlationId };
        }

        if (TryGetBoolean(query, "forceRebuild", out var forceRebuild) && forceRebuild)
        {
            options = options with { ForceRebuild = true };
        }

        if (TryGetBoolean(query, "skipDistribution", out var skipDistribution) && skipDistribution)
        {
            options = options with { SkipDistribution = true };
        }

        if (query.TryGetValue("stageBehavior", out var stageBehaviorValue) && !StringValues.IsNullOrEmpty(stageBehaviorValue))
        {
            if (Enum.TryParse<CanonStageBehavior>(stageBehaviorValue.ToString(), ignoreCase: true, out var behavior))
            {
                options = options.WithStageBehavior(behavior);
            }
        }

        if (query.TryGetValue("views", out var viewsValue) && !StringValues.IsNullOrEmpty(viewsValue))
        {
            var views = viewsValue
        .SelectMany(static value => (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (views.Length > 0)
            {
                options = options.WithRequestedViews(views);
            }
        }

#pragma warning disable CS8602 // Query keys and headers are populated by ASP.NET and never null for reachable entries.
        foreach (var kvp in query)
        {
            var rawKey = kvp.Key;
            if (string.IsNullOrEmpty(rawKey))
            {
                continue;
            }

            if (rawKey.StartsWith("tag.", StringComparison.OrdinalIgnoreCase))
            {
                var key = rawKey.Length > 4 ? rawKey[4..] : "";
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                if (TryGetTagValue(kvp.Value, out var tagValue))
                {
                    options = AddTagOption(options, key, tagValue);
                }
            }
        }

        if (request.Headers.TryGetValue("X-Canon-Tag", out var tagHeaders))
        {
            foreach (var tagHeader in tagHeaders.Where(static header => !string.IsNullOrWhiteSpace(header)))
            {
                var parts = tagHeader.Split('=', 2, StringSplitOptions.TrimEntries);
                if (parts.Length == 2 && !string.IsNullOrEmpty(parts[0]))
                {
                    options = AddTagOption(options, parts[0], parts[1] ?? "");
                }
            }
        }

        foreach (var header in request.Headers)
        {
            var headerKey = header.Key;
            if (string.IsNullOrEmpty(headerKey))
            {
                continue;
            }

            if (headerKey.StartsWith("X-Canon-Tag-", StringComparison.OrdinalIgnoreCase))
            {
                var key = headerKey.Length > 12 ? headerKey[12..] : "";
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                if (TryGetTagValue(header.Value, out var headerValue))
                {
                    options = AddTagOption(options, key, headerValue);
                }
            }
        }
#pragma warning restore CS8602

        return options;
    }

    private bool TryGetCorrelationId([NotNullWhen(true)] out string? correlationId)
    {
        correlationId = "";
        var context = HttpContext;
        if (context?.Request is not { } request)
        {
            return false;
        }

        if (request.Headers.TryGetValue("X-Correlation-ID", out var primary) && !StringValues.IsNullOrEmpty(primary))
        {
            correlationId = primary.ToString();
            return true;
        }

        if (request.Headers.TryGetValue("X-Request-ID", out var fallback) && !StringValues.IsNullOrEmpty(fallback))
        {
            correlationId = fallback.ToString();
            return true;
        }

        if (!string.IsNullOrWhiteSpace(context.TraceIdentifier))
        {
            correlationId = context.TraceIdentifier;
            return true;
        }

        return false;
    }

    private static bool TryGetBoolean(IQueryCollection query, string key, out bool value)
    {
        value = default;
        if (query.TryGetValue(key, out var raw) && !StringValues.IsNullOrEmpty(raw))
        {
            return bool.TryParse(raw.ToString(), out value);
        }

        return false;
    }

    private static bool TryGetTagValue(StringValues source, [NotNullWhen(true)] out string? value)
    {
        if (StringValues.IsNullOrEmpty(source))
        {
            value = "";
            return false;
        }

        value = source.ToString();
        return !string.IsNullOrEmpty(value);
    }

    // SEC-0044: a tag the request supplies is recorded as supplied, under its own prefix, never as runtime lineage.
    private static CanonizationOptions AddTagOption(CanonizationOptions options, string key, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return options.WithTag(WebConstants.Tags.SuppliedPrefix + key, value ?? "");
    }

    public sealed record CanonizationResponse<T>(
        T Canonical,
        CanonizationOutcome Outcome,
        CanonMetadata Metadata,
        IReadOnlyList<CanonizationEvent> Events,
        bool ReprojectionTriggered,
        bool DistributionSkipped)
        where T : CanonEntity, new()
    {
        public static CanonizationResponse<T> FromResult(CanonizationResult<T> result)
            => new(
                result.Canonical,
                result.Outcome,
                result.Metadata,
                result.Events,
                result.ReprojectionTriggered,
                result.DistributionSkipped);
    }
}
