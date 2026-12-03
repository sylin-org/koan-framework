using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Koan.Core;
using Koan.Core.Nodes;
using Koan.Core.Observability.Health;
using Koan.Core.Observability.Probes;
using Koan.Web.Infrastructure;

namespace Koan.Web.Controllers;

[ApiController]
[Produces("application/json")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route(KoanWebConstants.Routes.HealthBase)]
public sealed class HealthController(IHostEnvironment env, Koan.Core.Observability.Health.IHealthAggregator aggregator) : ControllerBase
{
    // Human-friendly info endpoint; simple up check (no dependencies)
    [HttpGet]
    public IActionResult Info() => Ok(new { status = "ok" });

    // Liveness: process is running; no dependency checks
    [HttpGet(KoanWebConstants.Routes.HealthLive)]
    public IActionResult Live() => Ok(new { status = "healthy" });

    // Readiness: dependencies are ready; returns 503 when any critical check is unhealthy
    [HttpGet(KoanWebConstants.Routes.HealthReady)]
    [Produces("application/health+json", "application/json")]
    public async Task<IActionResult> Ready()
    {
        await Task.Yield(); // keep signature async-friendly
                            // Invite contributors to refresh status synchronously via bridge
        aggregator.RequestProbe(ProbeReason.PolicyRefresh, component: null);
        var snap = aggregator.GetSnapshot();

        // Every environment names each node, its state and its reason kind (an enum value, no detail); the message,
        // the correction and the other components' detail stay behind the Development gate.
        var nodes = snap.Components
            .Where(static c => c.Component.StartsWith(AdapterGraph.HealthComponentPrefix, StringComparison.Ordinal))
            .Select(static c => new
            {
                id = c.Component[AdapterGraph.HealthComponentPrefix.Length..],
                state = c.Facts?.GetValueOrDefault("state"),
                reason = c.Facts?.GetValueOrDefault("reason")
            })
            .ToArray();
        object payload = env.IsDevelopment()
            ? new
            {
                status = snap.Overall.ToString().ToLowerInvariant(),
                nodes,
                components = snap.Components
                    .Select(c => new
                    {
                        name = c.Component,
                        state = c.Status.ToString().ToLowerInvariant(),
                        message = c.Message,
                        ttl = c.Ttl?.ToString(),
                        facts = c.Facts
                    })
            }
            : new { status = snap.Overall.ToString().ToLowerInvariant(), nodes };

        Response.Headers["Cache-Control"] = KoanWebConstants.Policies.NoStore;
        if (snap.Overall == Koan.Core.Observability.Health.HealthStatus.Unhealthy)
        {
            // Important: return an ObjectResult with 503, not Ok(payload) which would override the status code.
            return StatusCode(StatusCodes.Status503ServiceUnavailable, payload);
        }

        return Ok(payload);
    }
}
