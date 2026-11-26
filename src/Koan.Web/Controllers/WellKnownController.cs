using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Koan.Core;
using Koan.Core.Extensions;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Observability;
using Koan.Core.Observability.Health;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Web.Infrastructure;
using Koan.Web.Options;
using System.Diagnostics;

namespace Koan.Web.Controllers;

[ApiController]
[Produces("application/json")]
[Route(KoanWebConstants.Routes.WellKnownBase)]
public sealed class WellKnownController(
    IHostEnvironment env,
    IOptions<KoanWebOptions> webOptions,
    IOptions<ObservabilityOptions>? obsOptions,
    IConfiguration cfg,
    IServiceProvider sp,
    Koan.Data.Core.IDataService? data,
    IKoanRuntimeFacts runtimeFacts
) : ControllerBase
{
    // SEC-0018: the one decision koan://facts also asks.
    private bool CanExposeObservability() => ObservabilityExposure.Allowed(env, webOptions?.Value);

    [HttpGet("observability")]
    public IActionResult Observability()
    {
        if (!CanExposeObservability()) return NotFound();

        var entry = System.Reflection.Assembly.GetEntryAssembly();
        var serviceName = entry?.GetName().Name ?? "Koan-app";
        var serviceVersion = entry?.GetName().Version?.ToString() ?? "0.0.0";
        var serviceInstanceId = Environment.MachineName;

        var opts = obsOptions?.Value ?? new ObservabilityOptions();
        // Respect OTLP env vars if Options not configured
        var otlpEndpoint = opts.Otlp.Endpoint
            ?? cfg.Read<string?>(Core.Infrastructure.Constants.Configuration.Otel.Exporter.Otlp.Endpoint, null);

        var payload = new
        {
            enabled = opts.Enabled && (!string.IsNullOrWhiteSpace(otlpEndpoint) || KoanEnv.Gate.DevelopmentOnly(env)),
            resource = new { serviceName, serviceVersion, serviceInstanceId },
            traces = new
            {
                enabled = opts.Traces.Enabled,
                sampleRate = Math.Clamp(opts.Traces.SampleRate, 0.0, 1.0),
                aspNetCoreInstrumentation = opts.Traces.Enabled,
                httpClientInstrumentation = opts.Traces.Enabled,
                exporter = new { type = string.IsNullOrWhiteSpace(otlpEndpoint) ? "none" : "otlp", endpoint = otlpEndpoint },
                currentTraceId = Activity.Current?.TraceId.ToString()
            },
            metrics = new
            {
                enabled = opts.Metrics.Enabled,
                runtimeMetrics = opts.Metrics.Enabled,
                exporter = new { type = string.IsNullOrWhiteSpace(otlpEndpoint) ? "none" : "otlp", endpoint = otlpEndpoint }
            },
            propagation = new[] { "tracecontext", "baggage" },
            headers = new { responseTraceHeader = KoanWebConstants.Headers.KoanTraceId }
        };

        Response.Headers.CacheControl = KoanWebConstants.Policies.NoStore;
        Response.Headers.CacheControl = KoanWebConstants.Policies.NoStore;
        return Ok(payload);
    }

    [HttpGet(KoanWebConstants.Routes.WellKnownFacts)]
    public IActionResult Facts()
    {
        if (!CanExposeObservability()) return NotFound();

        Response.Headers.CacheControl = KoanWebConstants.Policies.NoStore;
        return Content(
            KoanFactJson.Serialize(runtimeFacts.Current),
            KoanWebConstants.ContentTypes.ApplicationJson);
    }

    [HttpGet("aggregates")]
    public IActionResult Aggregates()
    {
        if (!CanExposeObservability()) return NotFound();

        // Use cached assemblies instead of bespoke AppDomain scanning
        var aggregates = AssemblyCache.Instance.GetAllAssemblies()
            .SelectMany(a => KoanWebHelpers.SafeGetTypes(a))
            .Where(t => t.IsClass && !t.IsAbstract)
            .Select(t => new { Type = t, Root = t.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEntity<>)) })
            .Where(x => x.Root is not null)
            .Select(x => new { x.Type, KeyType = x.Root!.GetGenericArguments()[0] })
            .GroupBy(x => x.Type)
            .Select(g => g.First())
            .ToList();

        var items = aggregates.Select(x =>
        {
            string[] query = [], write = [];

            if (data is not null)
            {
                try
                {
                    var repo = KoanWebHelpers.GetRepository(sp, data, x.Type, x.KeyType);
                    // ARCH-0084: self-report the declared capability tokens directly from the unified set.
                    var caps = DataCaps.Describe(repo, repo.GetType().Name);
                    query = caps.All.Where(c => c.Id.StartsWith("query.", StringComparison.Ordinal)).Select(c => c.Id).ToArray();
                    write = caps.All.Where(c => c.Id.StartsWith("write.", StringComparison.Ordinal)).Select(c => c.Id).ToArray();
                }
                catch (Exception ex)
                {
                    // Degradable diagnostics: one aggregate's capability self-report failed (repo resolution /
                    // Describe). Report empty tokens for it rather than failing the whole /aggregates endpoint.
                    // Broad by design — ANY per-aggregate self-report fault must degrade this one item, never
                    // fail the endpoint (e.g. MakeGenericMethod ArgumentException, or a custom adapter throw).
                    sp.GetService<ILoggerFactory>()?.CreateLogger<WellKnownController>()
                        .LogDebug(ex, "Capability self-report failed for {AggregateType}; reporting empty query/write tokens.", x.Type.FullName);
                }
            }

            // Report the provider observed by Data's canonical runtime path. Diagnostics must never
            // independently elect a provider or imply that an unavailable decoration succeeded.
            var provider = KoanWebHelpers.ResolveObservedProvider(x.Type, x.KeyType, sp);

            return new
            {
                type = x.Type.FullName,
                key = KoanWebHelpers.ToKeyName(x.KeyType),
                provider,
                query,
                write
            };
        }).ToArray();

        var payload = new
        {
            aggregates = items,
            links = new[]
            {
                new { rel = "observability", href = $"/{KoanWebConstants.Routes.WellKnownBase}/{KoanWebConstants.Routes.WellKnownObservability}" },
                new { rel = "facts", href = $"/{KoanWebConstants.Routes.WellKnownBase}/{KoanWebConstants.Routes.WellKnownFacts}" }
            }
        };
        Response.Headers.CacheControl = KoanWebConstants.Policies.NoStore;
        return Ok(payload);
    }
}
