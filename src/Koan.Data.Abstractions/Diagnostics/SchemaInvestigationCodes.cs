namespace Koan.Data.Abstractions.Diagnostics;

/// <summary>
/// Stable codes of the Columns layout and of schema investigation (DATA-0183): bind refusals, query and write
/// refusals, schema-validation findings, investigation findings, the binding fact, report caveats and reasons, and
/// the report's layout words. One code serves as <c>RelationalSchemaFinding.Code</c>, as
/// <see cref="SchemaInvestigationFinding.Code"/> and as the <c>"&lt;code&gt;: "</c> prefix of an operation refusal.
/// </summary>
public static class SchemaInvestigationCodes
{
    /// <summary>Report layout word: the Entity binds native columns.</summary>
    public const string LayoutColumns = "columns";

    /// <summary>Report layout word: the Entity is stored as Koan's identity plus one document.</summary>
    public const string LayoutDocument = "document";

    /// <summary>Report layout word: the Entity is stored through an explicit DATA-0110 map.</summary>
    public const string LayoutDeclaredMap = "declared-map";

    /// <summary>Bind refusal: the table the Columns layout binds does not exist.</summary>
    public const string TableAbsent = "koan.data.columns.table-absent";

    /// <summary>Bind refusal: the Entity carries framework-managed fields the table has no column for.</summary>
    public const string ManagedFieldsUnsupported = "koan.data.columns.managed-fields-unsupported";

    /// <summary>Bind refusal: the Entity is part of a polymorphic family, whose discriminator lives in Koan's document.</summary>
    public const string PolymorphismUnsupported = "koan.data.columns.polymorphism-unsupported";

    /// <summary>Bind refusal: the Entity declares expiry, and Koan never deletes rows from a table it does not own.</summary>
    public const string TtlUnsupported = "koan.data.columns.ttl-unsupported";

    /// <summary>Bind refusal: the Entity declares lexical search, which needs DDL the Columns layout never issues.</summary>
    public const string LexicalUnsupported = "koan.data.columns.lexical-unsupported";

    /// <summary>Bind refusal: the Entity declares a required index on a table Koan does not own.</summary>
    public const string RequiredIndexUnsupported = "koan.data.columns.required-index-unsupported";

    /// <summary>Bind refusal: the table has no primary key.</summary>
    public const string NoPrimaryKey = "koan.data.columns.no-primary-key";

    /// <summary>Bind refusal: the table's primary key spans more than one column.</summary>
    public const string CompositeKey = "koan.data.columns.composite-key";

    /// <summary>Bind refusal: the key property declares a column the table does not have.</summary>
    public const string KeyUnresolved = "koan.data.columns.key-unresolved";

    /// <summary>Bind refusal: the key property resolves to a column that is not the primary key.</summary>
    public const string KeyNotPrimary = "koan.data.columns.key-not-primary";

    /// <summary>Bind refusal: the key property's type does not match the key column.</summary>
    public const string KeyTypeMismatch = "koan.data.columns.key-type-mismatch";

    /// <summary>Bind refusal: a store-generated key column needs an integral key property.</summary>
    public const string GeneratedKeyType = "koan.data.columns.generated-key-type";

    /// <summary>Bind refusal: a property declares a column the table does not have.</summary>
    public const string DeclaredColumnAbsent = "koan.data.columns.declared-column-absent";

    /// <summary>Bind refusal: no column of the table resolves for a persisted property.</summary>
    public const string UnresolvedProperty = "koan.data.columns.unresolved-property";

    /// <summary>Bind refusal: a property matches more than one column at the same tier.</summary>
    public const string AmbiguousColumn = "koan.data.columns.ambiguous-column";

    /// <summary>Bind refusal: one column is claimed by two properties.</summary>
    public const string DuplicateColumn = "koan.data.columns.duplicate-column";

    /// <summary>Bind refusal: the property type and the column family cannot be read and written faithfully.</summary>
    public const string TypeIncompatible = "koan.data.columns.type-incompatible";

    /// <summary>Bind refusal: a <c>[Classified]</c> property needs a text column for its ciphertext.</summary>
    public const string ClassifiedRequiresText = "koan.data.columns.classified-requires-text";

    /// <summary>Bind refusal: an enum property's column cannot be described, so names and numbers cannot be told apart.</summary>
    public const string EnumStorageUnknown = "koan.data.columns.enum-storage-unknown";

    /// <summary>Bind refusal: a Guid stored as binary, whose byte order is writer-specific.</summary>
    public const string GuidBinaryUnsupported = "koan.data.columns.guid-binary-unsupported";

    /// <summary>Bind refusal: a scalar stored as text on a store whose driver gives no canonical text form for it.</summary>
    public const string TextScalarUnsupported = "koan.data.columns.text-scalar-unsupported";

    /// <summary>Bind refusal: a temporal value stored as an integer, whose unit cannot be known.</summary>
    public const string TemporalIntegerAmbiguous = "koan.data.columns.temporal-integer-ambiguous";

    /// <summary>Bind refusal: a TimeSpan stored as an integer, whose unit cannot be known.</summary>
    public const string TimespanUnitAmbiguous = "koan.data.columns.timespan-unit-ambiguous";

    /// <summary>Bind information (a query refusal later): a JSON-text collection whose elements the store cannot query.</summary>
    public const string JsonCollectionElementUnsupported = "koan.data.columns.json-collection-element-unsupported";

    /// <summary>Bind refusal: a DateTimeOffset bound to a column that stores no offset (ruling Q3).</summary>
    public const string NaiveTimestampZoneRequired = "koan.data.columns.naive-timestamp-zone-required";

    /// <summary>Strict refusal: a non-nullable property bound to a column that accepts NULL.</summary>
    public const string NullableMismatch = "koan.data.columns.nullable-mismatch";

    /// <summary>A column of the table that no property binds.</summary>
    public const string ColumnUnmapped = "koan.data.columns.column-unmapped";

    /// <summary>An unmapped NOT NULL column whose default the store cannot describe.</summary>
    public const string ColumnDefaultUnknown = "koan.data.columns.column-default-unknown";

    /// <summary>A bound column the store computes or generates, so Koan never writes it.</summary>
    public const string ColumnStoreComputed = "koan.data.columns.column-store-computed";

    /// <summary>Schema validation: a column is missing from a table Koan does not own.</summary>
    public const string ColumnMissing = "koan.data.columns.column-missing";

    /// <summary>A property bound through a prior name declared with <c>[RenamedFrom]</c>.</summary>
    public const string RenamedFrom = "koan.data.columns.renamed-from";

    /// <summary>Write refusal: no mapped column is writable, so Save cannot change a row.</summary>
    public const string NoWritableColumn = "koan.data.columns.no-writable-column";

    /// <summary>A structured member written into a JSON column in Koan's own encoding; its nested scalars are never
    /// pushed down to the store.</summary>
    public const string JsonMemberKoanEncoding = "koan.data.columns.json-member-koan-encoding";

    /// <summary>Query refusal: a filter operator the binding's stored form cannot honour.</summary>
    public const string FilterUnsupported = "koan.data.columns.filter-unsupported";

    /// <summary>Query refusal: a collection operator over JSON text the store cannot query.</summary>
    public const string CollectionFilterUnsupported = "koan.data.columns.collection-filter-unsupported";

    /// <summary>Query refusal: an aggregate the store cannot compute faithfully over the stored form.</summary>
    public const string AggregateUnsupported = "koan.data.columns.aggregate-unsupported";

    /// <summary>Query refusal: an ambient partition on an Entity bound with the Columns layout.</summary>
    public const string PartitionUnsupported = "koan.data.columns.partition-unsupported";

    /// <summary>Query refusal: analytics composition over an Entity bound with the Columns layout.</summary>
    public const string AnalyticsUnsupported = "koan.data.columns.analytics-unsupported";

    /// <summary>Write refusal: a default integral key on a key column that is not store-generated.</summary>
    public const string DefaultKey = "koan.data.columns.default-key";

    /// <summary>Write refusal: an update in place under a store-generated key found no row.</summary>
    public const string GeneratedKeyAbsent = "koan.data.columns.generated-key-absent";

    /// <summary>Write refusal: an insert is needed and the table has unmapped NOT NULL columns without a default.</summary>
    public const string UnmappedRequiredColumn = "koan.data.columns.unmapped-required-column";

    /// <summary>Write refusal: an insert with an explicit key into a store-generated key column.</summary>
    public const string GeneratedKeyExplicit = "koan.data.columns.generated-key-explicit";

    /// <summary>Write refusal: fast removal on a table Koan does not own.</summary>
    public const string FastRemoveRefused = "koan.data.columns.fast-remove-refused";

    /// <summary>Bind refusal: a <c>[Stored(...)]</c> declaration combines encodings that exclude each other, or names one
    /// that does not apply to the property type.</summary>
    public const string StoredDeclarationInvalid = "koan.data.columns.stored-declaration-invalid";

    /// <summary>Bind refusal: a declared encoding does not apply to the column's family.</summary>
    public const string StoredEncodingFamily = "koan.data.columns.stored-encoding-family";

    /// <summary>Bind refusal: a declared <c>Fallback</c> is not one of the declared tokens.</summary>
    public const string StoredFallbackInvalid = "koan.data.columns.stored-fallback-invalid";

    /// <summary>Bind refusal: a declared <c>Zone</c> is not a time zone the host knows.</summary>
    public const string StoredZoneUnknown = "koan.data.columns.stored-zone-unknown";

    /// <summary>Investigation: a <c>[Stored(...)]</c> declaration on an Entity stored as a document, where it is inert.</summary>
    public const string StoredNotApplicable = "koan.data.columns.stored-not-applicable";

    /// <summary>Read failure: a row value the binding's encoding does not recognize (<see cref="StoredValueException"/>).</summary>
    public const string StoredValueUnrecognized = "koan.data.columns.stored-value-unrecognized";

    /// <summary>Bind refusal: a declared custom codec is not a usable <see cref="IDataMappingCodec"/> for the property.</summary>
    public const string CodecTypeInvalid = "koan.data.columns.codec-type-invalid";

    /// <summary>Bind refusal: the declared row converter does not derive from the Entity's <see cref="EntityRowConverter{TEntity}"/>.</summary>
    public const string ConverterTypeInvalid = "koan.data.columns.converter-type-invalid";

    /// <summary>Bind refusal: the row converter claims a name that is not a persisted property of the Entity.</summary>
    public const string ConverterPropertyUnknown = "koan.data.columns.converter-property-unknown";

    /// <summary>Bind refusal: the row converter declares a column the table does not have.</summary>
    public const string ConverterColumnAbsent = "koan.data.columns.converter-column-absent";

    /// <summary>Bind refusal: a column declared by the row converter is also bound to a property or the key.</summary>
    public const string ConverterColumnClaimed = "koan.data.columns.converter-column-claimed";

    /// <summary>Bind refusal: the row converter writes a column the store computes or generates.</summary>
    public const string ConverterColumnComputed = "koan.data.columns.converter-column-computed";

    /// <summary>Query refusal: a filter, sort or aggregate over a property the row converter produces.</summary>
    public const string ConverterClaimedQuery = "koan.data.columns.converter-claimed-query";

    /// <summary>Write refusal: the row converter left a declared write column unset.</summary>
    public const string ConverterWriteIncomplete = "koan.data.columns.converter-write-incomplete";

    /// <summary>Write refusal: the row converter set a column it did not declare.</summary>
    public const string ConverterWriteUndeclared = "koan.data.columns.converter-write-undeclared";

    /// <summary>Investigation: a row converter on an Entity stored as a document, where it is inert.</summary>
    public const string ConverterNotApplicable = "koan.data.columns.converter-not-applicable";

    /// <summary>Schema validation (F11): a convention Entity on an existing table without Koan's document column.</summary>
    public const string ForeignTable = "koan.data.schema.foreign-table";

    /// <summary>Schema validation: a projection would replace a column that holds its own values.</summary>
    public const string ProjectionOverValue = "koan.data.schema.projection-over-value";

    /// <summary>Investigation: a Document Entity found a table without Koan's document column.</summary>
    public const string LayoutDetectedColumns = "koan.data.schema.layout-detected-columns";

    /// <summary>Investigation: a Document table holds columns Koan does not own.</summary>
    public const string UnownedColumns = "koan.data.schema.unowned-columns";

    /// <summary>Investigation: the adapter does not answer schema investigation.</summary>
    public const string InvestigationUnsupported = "koan.data.schema.investigation-unsupported";

    /// <summary>Investigation: the catalog could not be read.</summary>
    public const string CatalogUnreachable = "koan.data.schema.catalog-unreachable";

    /// <summary>Investigation: the requested Entity name resolves to no unique Entity.</summary>
    public const string EntityUnknown = "koan.data.schema.entity-unknown";

    /// <summary>Investigation: a schema-validation finding of an explicit map that carries no code of its own.</summary>
    public const string Validation = "koan.data.schema.validation";

    /// <summary>Investigation: the findings that follow are a dry run of the Columns binding on a Document Entity.</summary>
    public const string DryRun = "koan.data.schema.dry-run";

    /// <summary>The fact recording a Columns binding or its refusal.</summary>
    public const string Columns = "koan.data.schema.columns";

    /// <summary>Caveats a binding carries into its fact and the report.</summary>
    public static class Caveats
    {
        /// <summary>A <c>[Classified]</c> column holds ciphertext that other readers of the table see.</summary>
        public const string ClassifiedForeignReaders = "classified-foreign-readers";

        /// <summary>A decimal bound to a floating-point column.</summary>
        public const string DecimalOnReal = "decimal-on-real";

        /// <summary>A scalar stored as text in the driver's own text form.</summary>
        public const string TextScalarDriverForm = "text-scalar-driver-form";

        /// <summary>A Guid stored as text compares in its stored text form, by equality only.</summary>
        public const string GuidTextForm = "guid-text-form";

        /// <summary>A Guid primary key stored as text orders and seeks in the store's text order.</summary>
        public const string GuidKeyStoreOrder = "guid-key-store-order";

        /// <summary>A date column holds no time of day.</summary>
        public const string DateDropsTime = "date-drops-time";

        /// <summary>A declared zone repeats a wall-clock hour; an ambiguous stored wall time reads with the standard offset.</summary>
        public const string ZoneAmbiguousHour = "zone-ambiguous-hour";
    }

    /// <summary>Reason codes of the Columns binding fact.</summary>
    public static class Reasons
    {
        /// <summary>The binding compiled with every guarantee.</summary>
        public const string ColumnsBindingCompiled = "columns-binding-compiled";

        /// <summary>The binding compiled with warnings, unmapped required columns or reduced comparisons.</summary>
        public const string ColumnsBindingDegraded = "columns-binding-degraded";

        /// <summary>The binding was refused.</summary>
        public const string ColumnsBindingRefused = "columns-binding-refused";
    }
}
