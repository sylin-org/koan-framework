using System.Reflection;
using Koan.Data.Core.Commands;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Koan.Web.Infrastructure;

namespace Koan.Mcp.Execution;

/// <summary>
/// WEB-0087 for the tools no entity controller realizes: a bare <c>[McpEntity]</c> and an <c>EntityToolset</c> serve the entity's own
/// rows and no partition a caller names with <c>set</c>, unless the toolset declares <see cref="PartitionsAttribute"/>. A controller
/// serves what its routes serve, so its tools are judged by the one rule its routes are.
/// </summary>
internal static class McpPartitions
{
    /// <summary>What a caller naming <paramref name="partition"/> through <paramref name="realization"/> is refused with, or null where it is served.</summary>
    public static Reason? Refusal(Type? realization, string? partition)
    {
        if (string.IsNullOrWhiteSpace(partition)) return null;
        if (realization is not null && EntityOperation.EntityOf(realization) is not null) return PartitionsAttribute.Refusal(realization, partition);

        return realization?.GetCustomAttribute<PartitionsAttribute>(inherit: true)?.Serves(partition) == true
            ? null
            : Reason.Invalid(KoanWebConstants.Query.Set, $"This address serves no partition '{partition}'.");
    }
}
