using Koan.Core.Composition;
using Koan.Data.Abstractions;
using Koan.Mcp.CustomTools;
using Koan.Mcp.Execution;
using Koan.Web.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace Koan.Mcp.Initialization;

/// <summary>
/// ARCH-0155 — reports every tool the host lists as an exposure, from the three registries that own the tools: an Entity's tools
/// under the gate its call is judged by (<see cref="McpEntityGate.GatesOf"/>), a custom verb under what it declares, and an AI work
/// type under its input Entity's read gate and its own.
/// </summary>
internal static class McpToolExposure
{
    public static void Report(
        KoanCompositionBuilder composition,
        McpEntityRegistry entities,
        McpCustomToolRegistry custom,
        McpAiWorkRegistry? aiWorks,
        IAccessGateCache gates,
        AuthorizeDefault fallback)
    {
        foreach (var registration in entities.Registrations)
        {
            foreach (var tool in registration.Tools)
            {
                composition.AddExposure(
                    KoanExposure.Mcp,
                    tool.Name,
                    registration.EntityType.Name,
                    McpEntityGate.ActionFor(tool),
                    ExposureGate.Of(fallback, [.. McpEntityGate.GatesOf(gates, registration.EntityType, tool)]));
            }
        }

        foreach (var tool in custom.Tools)
        {
            var gate = ExposureGate.Of(AuthorizeDefault.Allow, gates.GetOrCompile(tool.Method).For(tool.GateAction));
            var metadata = tool.Route?.Action.EndpointMetadata;
            if (gate == KoanExposure.OpenGate && metadata is not null
                && metadata.OfType<IAuthorizeData>().Any() && !metadata.OfType<IAllowAnonymous>().Any())
            {
                gate = ExposureGate.Authenticated;
            }

            composition.AddExposure(KoanExposure.Mcp, tool.Name, null, tool.GateAction, gate);
        }

        foreach (var tool in aiWorks?.Tools.Where(static tool => tool.IsMcpExposed) ?? [])
        {
            var isEntity = typeof(IEntity).IsAssignableFrom(tool.InputType);
            composition.AddExposure(
                KoanExposure.Mcp,
                tool.Name,
                isEntity ? tool.InputType.Name : null,
                tool.GateAction,
                ExposureGate.Of(
                    fallback,
                    isEntity ? gates.GetOrCompile(tool.InputType).For(EntityAuthorizeActions.Read) : null,
                    gates.GetOrCompile(tool.WorkType).For(tool.GateAction)));
        }
    }
}
