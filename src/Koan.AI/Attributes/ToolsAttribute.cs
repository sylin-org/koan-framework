namespace Koan.AI;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public class ToolsAttribute(params Type[] entityTypes) : Attribute
{
    public IReadOnlyList<Type> EntityTypes { get; } = entityTypes ?? [];
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class ToolsAttribute<T1>() : ToolsAttribute(typeof(T1));

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class ToolsAttribute<T1, T2>() : ToolsAttribute(typeof(T1), typeof(T2));

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class ToolsAttribute<T1, T2, T3>() : ToolsAttribute(typeof(T1), typeof(T2), typeof(T3));

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class ToolsAttribute<T1, T2, T3, T4>() : ToolsAttribute(typeof(T1), typeof(T2), typeof(T3), typeof(T4));
