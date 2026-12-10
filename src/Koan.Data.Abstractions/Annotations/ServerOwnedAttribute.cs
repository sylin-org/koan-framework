namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Declares a FACT: the server sets this member, a client may see it and must not choose it (SEC-0044). On wire input an
/// absent value keeps the stored one, a value equal to the stored one is accepted (a client may round-trip what it read),
/// and any other value, or any value on create, is refused. Application and framework code set it freely; the storage
/// serializer does not consult it. Resolves to <see cref="FieldPolicy.IsWireWriteDenied"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ServerOwnedAttribute : Attribute, IEntityDeclaration;
