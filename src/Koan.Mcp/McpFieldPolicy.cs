using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Mcp;

/// <summary>
/// Unconditional MCP exclusions and wire names. Schema generation consumes these static facts;
/// request-bound serialization and path admission pass the exclusions to Web's field access owner.
/// </summary>
internal static class McpFieldPolicy
{
    /// <summary>True when the member must not be serialized into MCP results.</summary>
    public static bool IsExcludedFromOutput(MemberInfo member)
    {
        // SEC-0045: the agent egress question. The predicate takes any member the serializer reaches (nested, or not an
        // Entity's), so its policy is resolved from the member itself.
        if (!FieldPolicy.Resolve(member).MayLeave(Egress.Agent))
            return true;

        var attribute = member.GetCustomAttribute<McpIgnoreAttribute>(inherit: true);
        return attribute is not null && (attribute.Direction & McpFieldDirection.Output) != 0;
    }

    /// <summary>True when the member must not appear in input schemas or be set from caller payloads.</summary>
    public static bool IsExcludedFromInput(MemberInfo member)
    {
        if (!FieldPolicy.Resolve(member).MayLeave(Egress.Agent))
            return true;

        var attribute = member.GetCustomAttribute<McpIgnoreAttribute>(inherit: true);
        if (attribute is not null && (attribute.Direction & McpFieldDirection.Input) != 0)
            return true;

        return member.IsDefined(typeof(IgnoreStorageAttribute), inherit: true)
            || member.IsDefined(typeof(NotMappedAttribute), inherit: true);
    }

    /// <summary>
    /// Resolves the JSON wire name for a member, honoring a <see cref="JsonPropertyNameAttribute"/> rename.
    /// The wire name is the explicit rename when present, otherwise the canonical camelCase member name.
    /// Keeping the schema in sync with this prevents the input schema from advertising a property name
    /// the entity never round-trips.
    /// </summary>
    public static string ResolveWireName(MemberInfo member)
    {
        var jsonProperty = member.GetCustomAttribute<JsonPropertyNameAttribute>(inherit: true);
        if (jsonProperty is not null && !string.IsNullOrWhiteSpace(jsonProperty.Name))
        {
            return jsonProperty.Name;
        }

        return JsonNamingPolicy.CamelCase.ConvertName(member.Name);
    }
}
