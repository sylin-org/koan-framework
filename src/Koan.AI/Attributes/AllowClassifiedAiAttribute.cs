using Koan.Data.Abstractions.Annotations;

namespace Koan.AI;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method | AttributeTargets.Property)]
public sealed class AllowClassifiedAiAttribute : Attribute, IAllowClassifiedAiAttribute
{
}
