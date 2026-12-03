namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Marks an entity property (<see cref="long"/>, <see cref="int"/>, or <see cref="string"/>) as an optimistic concurrency token.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class VersionAttribute : Attribute, IEntityDeclaration;

/// <summary>
/// Alias for <see cref="VersionAttribute"/> marking an entity property as an optimistic concurrency token.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ConcurrencyTokenAttribute : Attribute, IEntityDeclaration;
