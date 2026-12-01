namespace Koan.Data.Abstractions.Diagnostics;

/// <summary>
/// Stable codes and reasons of the storage policy (DATA-0183): how an Entity's layout and read-only posture were
/// decided on a source, the facts that record those decisions, and the refusals and startup failures they cause.
/// A code is the <c>"&lt;code&gt;: "</c> prefix of every message that carries it; a reason is the
/// <c>LayoutReason</c>/<c>ReadOnlyReason</c> of the resolved policy and the <c>ReasonCode</c> of its fact.
/// </summary>
public static class StoragePolicyCodes
{
    /// <summary>The fact recording a layout election that is not the default.</summary>
    public const string LayoutFact = "koan.data.storage.layout";

    /// <summary>The fact recording a read-only election that is not the default.</summary>
    public const string ReadOnlyFact = "koan.data.storage.read-only";

    /// <summary>A write refused because the Entity is read-only on its route.</summary>
    public const string ReadOnlyRefused = "koan.data.storage.read-only-refused";

    /// <summary>Startup failure: the transactional outbox is active and its source is Access=ReadOnly.</summary>
    public const string OutboxReadOnly = "koan.data.storage.outbox-read-only";

    /// <summary>Startup failure: the durable jobs ledger is active and its source is Access=ReadOnly.</summary>
    public const string JobsReadOnly = "koan.data.storage.jobs-read-only";

    /// <summary>Startup failure: an Entity-family variant declares its own Layout or ReadOnly.</summary>
    public const string VariantDeclaration = "koan.data.storage.variant-declaration";

    /// <summary>The fact recording a declared row converter that does not apply on the Entity's route.</summary>
    public const string ConverterFact = "koan.data.storage.converter";

    /// <summary>Layout reason: nothing declared or configured, so the Entity is stored as a document.</summary>
    public const string LayoutDefault = "layout-default-document";

    /// <summary>Layout reason: the Entity declares <c>[Storage(Layout = StorageLayout.Columns)]</c>.</summary>
    public const string LayoutEntityColumns = "layout-columns-entity";

    /// <summary>Layout reason: the source sets <c>Koan:Data:Sources:{s}:Layout=Columns</c>.</summary>
    public const string LayoutSourceColumns = "layout-columns-source";

    /// <summary>Layout reason: the source sets <c>Koan:Data:Sources:{s}:Layout=Document</c>.</summary>
    public const string LayoutSourceDocument = "layout-document-source";

    /// <summary>Layout reason: a framework Entity ignored the source's Layout setting and kept its own declaration.</summary>
    public const string LayoutShielded = "layout-framework-shielded";

    /// <summary>Layout reason: an explicit DATA-0110 map is declared, which is never the Columns layout.</summary>
    public const string LayoutExplicitMap = "layout-explicit-map";

    /// <summary>Layout reason: the Columns layout resolved on an adapter that does not honour it, so it stores a document.</summary>
    public const string LayoutNotApplicable = "layout-columns-not-applicable";

    /// <summary>Read-only reason: the source is <c>Access=ReadOnly</c>, the ceiling nothing loosens.</summary>
    public const string ReadOnlyAccess = "read-only-source-access";

    /// <summary>Read-only reason: the Entity declares <c>[Storage(ReadOnly = true)]</c>.</summary>
    public const string ReadOnlyEntity = "read-only-entity";

    /// <summary>Read-only reason: the source sets <c>Koan:Data:Sources:{s}:ReadOnly=true</c>.</summary>
    public const string ReadOnlySource = "read-only-source-setting";

    /// <summary>Writable reason: the source sets <c>Koan:Data:Sources:{s}:ReadOnly=false</c>.</summary>
    public const string WritableSource = "writable-source-setting";

    /// <summary>Writable reason: nothing declared or configured, so the Entity is writable.</summary>
    public const string WritableDefault = "writable-default";

    /// <summary>Read-only reason: a framework Entity ignored the source's ReadOnly setting and kept its own declaration.</summary>
    public const string ReadOnlyShielded = "read-only-framework-shielded";

    /// <summary>Converter reason: a row converter is declared, but the Entity's layout is not Columns or its adapter does
    /// not honour the Columns layout, so the converter is inert.</summary>
    public const string ConverterNotApplicable = "converter-not-applicable";
}
