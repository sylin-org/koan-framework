using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Koan.Core.Json;
using Koan.Data.Abstractions.Annotations;

namespace Koan.AI;

/// <summary>
/// The agent egress for values rendered into a prompt (SEC-0045): a member that may not leave to an agent
/// (<see cref="FieldPolicy.MayLeave(Egress)"/> with <see cref="Egress.Agent"/>) is omitted, at every nesting depth the
/// serializer reaches. <see cref="AllowClassifiedAiAttribute"/> on the member or its owning type opts a privileged
/// member back in, never past a write-only member.
/// </summary>
public static class AiPromptEgress
{
    internal static readonly JsonSerializerOptions Options = Create();

    /// <summary>True when <paramref name="member"/> of <paramref name="owner"/> may be rendered into a prompt.</summary>
    public static bool MayLeave(MemberInfo member, Type owner)
    {
        // One fold across the member and every property it overrides (SEC-0047): an override keeps its base's
        // [Privileged] and its base's opt-in alike.
        var facts = MemberFacts.Of(member);
        var policy = facts.Policy;
        if (policy.MayLeave(Egress.Agent)) return true;
        if (policy.IsNeverForAi) return false;
        return facts.AllowsClassifiedAi
            || owner.IsDefined(typeof(AllowClassifiedAiAttribute), inherit: true);
    }

    private static JsonSerializerOptions Create()
    {
        var options = KoanJson.CreateWireOptions();
        var resolver = (DefaultJsonTypeInfoResolver)options.TypeInfoResolver!;
        resolver.Modifiers.Add(static typeInfo =>
        {
            if (typeInfo.Kind != JsonTypeInfoKind.Object) return;
            foreach (var property in typeInfo.Properties)
            {
                if (property.IsExtensionData) continue;
                if (property.AttributeProvider is MemberInfo member && !MayLeave(member, typeInfo.Type))
                    property.ShouldSerialize = static (_, _) => false;
            }
        });
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
