namespace Koan.Data.Abstractions.Annotations;

/// <summary>Marks an Entity a Koan package owns as infrastructure (a ledger, an outbox, an audit trail). A source's
/// Layout or ReadOnly setting does not apply to it; only its own declaration does (DATA-0183).</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class FrameworkEntityAttribute : Attribute, IEntityDeclaration;
