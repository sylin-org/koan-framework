using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core;

namespace Koan.Mcp.Operations;

/// <summary>
/// DATA-0183 — the <c>schema</c> operational toolset (opt-in via <c>Koan:Mcp:Operations:Schema</c>). One read-only
/// verb: investigate how one Entity binds its store's schema. It reads catalog metadata only: never a row, never DDL,
/// never readiness or provisioning. Requires an <c>@ops:schema</c> grant; an anonymous or STDIO caller cannot hold one.
/// The report is the one <c>TEntity.Schema.Investigate()</c> returns, through <see cref="EntitySchemaInvestigation"/>.
/// </summary>
[McpOperationalToolset(SchemaToolset.ToolsetKey)]
public sealed class SchemaToolset : Toolset
{
    /// <summary>The toolset key: the <c>Koan:Mcp:Operations:Schema</c> flag and the <c>@ops:schema</c> grant.</summary>
    internal const string ToolsetKey = "schema";

    private const string EntityUnknownCorrection = "Pass an Entity's full type name or a unique short name.";

    [McpTool(Name = "koan_schema_investigate", Description = "Investigate how one Entity binds its store's schema (read-only; catalog only, no rows). Requires an @ops:schema grant.")]
    [McpReadOnly]
    public async Task<object> Investigate(string entity, ClaimsPrincipal? user, CancellationToken ct)
    {
        await OpsGate.RequireGrant(user, ToolsetKey, ct);
        if (!EntitySchemaInvestigation.TryResolve(entity, out var type))
            return new { error = SchemaInvestigationCodes.EntityUnknown, entity, correction = EntityUnknownCorrection };
        return await EntitySchemaInvestigation.Investigate(type, ct);
    }
}
