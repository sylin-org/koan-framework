using System.Data.Common;
using System.Reflection;
using Koan.Core.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Execution;

public abstract partial class RelationalRepositoryBase<TEntity, TKey>
{
    // Koan's managed convention (RelationalManagedMapping): the identity column and the document column.
    private const string DocumentKeyColumn = "Id";
    private const string DocumentObjectColumn = "Json";

    /// <summary>
    /// Answers <see cref="DataInstructions.SchemaInvestigate"/> (DATA-0183, ruling Q4): how this Entity binds the table
    /// its route names, from the catalog alone. Never readies, never issues DDL, never reads a row, and never binds or
    /// caches a Columns plan; a binding that would refuse is reported as its findings rather than thrown.
    /// </summary>
    internal async Task<SchemaInvestigationReport> InvestigateCore(CancellationToken ct)
    {
        var policy = _layout.Policy;
        var columnsLayout = _layout.Layout == StorageLayout.Columns;
        if (columnsLayout && HasActivePartitionRefusal) throw PartitionRefusal();

        using var _ = columnsLayout ? SuppressIgnoredAmbientPartition() : null;
        var address = DeclaredMapping?.Container ?? DefaultStorageAddress(ResolveTableName());
        var probe = CreateEntityPlan(RelationalColumnsMapping.Probe(typeof(TEntity), SourcePlan.Source, address));
        var table = CatalogTable(probe);
        var container = ContainerLabel(probe);
        var findings = new List<SchemaInvestigationFinding>();

        RelationalTableShape? catalog;
        try
        {
            catalog = await DescribeCatalog(probe, ct).ConfigureAwait(false);
        }
        catch (DbException error)
        {
            // The exception type only: a provider message can carry a server name or a connection detail.
            findings.Add(Finding(SchemaInvestigationCodes.CatalogUnreachable, SchemaFindingSeverity.Warning, TableSubject,
                $"Catalog of {container} could not be read ({error.GetType().Name}).", correction: null));
            return Report(SchemaParadigm.Unknown, layout: LayoutWord(), container, catalog: null, findings) with
            {
                ContainerExists = null
            };
        }

        var paradigm = ParadigmOf(catalog);
        IReadOnlyList<SchemaPropertyBinding> properties = [];
        IReadOnlyList<SchemaPhysicalColumn> columns = [];
        string? suggestion = null;
        bool reads;
        var writes = true;

        if (DeclaredMapping is not null)
        {
            var validation = await ValidateSchema(Plan(), ct).ConfigureAwait(false);
            findings.AddRange(validation.Findings.Select(static finding => new SchemaInvestigationFinding
            {
                Code = finding.Code ?? SchemaInvestigationCodes.Validation,
                Severity = finding.Corrective ? SchemaFindingSeverity.Refusal : SchemaFindingSeverity.Warning,
                Subject = finding.Subject,
                Detail = finding.Detail
            }));
            properties = DeclaredMapping.Bindings
                .Where(static binding => binding.Descriptor.Authority == MappingAuthority.Canonical && !binding.LogicalPath.IsRoot)
                .Select(static binding => new SchemaPropertyBinding
                {
                    Property = binding.LogicalPath.ToString(),
                    ClrType = RelationalColumnNames.FriendlyName(binding.LogicalType),
                    State = binding.PhysicalPath.IsNested ? SchemaBindingState.InDocument : SchemaBindingState.Bound,
                    Column = binding.PhysicalPath.Name,
                    Rule = RelationalColumnNames.RuleDeclared,
                    Encoding = binding.Descriptor.Codec?.Id ?? RelationalColumnNames.EncodingDriver
                })
                .ToArray();
            columns = Physical(catalog, boundTo: column => DeclaredMapping.Bindings
                .FirstOrDefault(binding => string.Equals(binding.PhysicalPath.Name, column, StringComparison.OrdinalIgnoreCase))
                ?.LogicalPath.ToString());
            reads = validation.IsServiceable;
        }
        else if (columnsLayout)
        {
            var resolution = Resolve(probe, address, catalog, table, container);
            findings.AddRange(resolution.Findings);
            properties = resolution.Properties;
            columns = resolution.Columns;
            suggestion = resolution.SuggestedEntitySource;
            reads = !resolution.Findings.Any(static finding => finding.Severity == SchemaFindingSeverity.Refusal);
            if (resolution.Binding is { } binding)
            {
                if (binding.InsertsRefused)
                    findings.Add(Finding(SchemaInvestigationCodes.UnmappedRequiredColumn, SchemaFindingSeverity.Warning,
                        TableSubject, binding.UnmappedRequired(id: null), correction: null));
                writes = !binding.InsertsRefused && binding.HasWritableColumn;
            }
        }
        else
        {
            switch (paradigm)
            {
                case SchemaParadigm.RelationalFlatColumns:
                {
                    findings.Add(Finding(SchemaInvestigationCodes.LayoutDetectedColumns, SchemaFindingSeverity.Warning,
                        TableSubject,
                        $"Table {container} has no Koan document column; {typeof(TEntity).Name} is configured for the Document layout.",
                        $"Declare [Storage(Layout = StorageLayout.Columns)] on {typeof(TEntity).Name} or set " +
                        $"Koan:Data:Sources:{SourcePlan.Source}:Layout=Columns."));
                    findings.Add(Finding(SchemaInvestigationCodes.DryRun, SchemaFindingSeverity.Info, EntitySubjectWord,
                        $"The findings that follow are a dry run of the Columns binding of {typeof(TEntity).Name} on {container}.",
                        correction: null));
                    var dryRun = Resolve(probe, address, catalog, table, container);
                    findings.AddRange(dryRun.Findings);
                    properties = dryRun.Properties;
                    columns = dryRun.Columns;
                    suggestion = dryRun.SuggestedEntitySource;
                    reads = false;
                    break;
                }
                case SchemaParadigm.RelationalDocument:
                {
                    var key = RelationalColumnsMapping.KeyPropertyOf(typeof(TEntity));
                    properties = key is null
                        ? []
                        : RelationalColumnsMapping.PersistedProperties(typeof(TEntity), key)
                            .Select(static property => new SchemaPropertyBinding
                            {
                                Property = property.Name,
                                ClrType = RelationalColumnNames.FriendlyName(property.PropertyType),
                                State = SchemaBindingState.InDocument,
                                Column = DocumentObjectColumn
                            })
                            .ToArray();
                    columns = Physical(catalog, boundTo: column =>
                        string.Equals(column, DocumentKeyColumn, StringComparison.OrdinalIgnoreCase) ? key?.Name
                        : string.Equals(column, DocumentObjectColumn, StringComparison.OrdinalIgnoreCase) ? MappingPath.Root.ToString()
                        : null);
                    var unowned = catalog!.Columns
                        .Where(static pair =>
                            !string.Equals(pair.Key, DocumentKeyColumn, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(pair.Key, DocumentObjectColumn, StringComparison.OrdinalIgnoreCase) &&
                            pair.Value?.IsProjected != true)
                        .Select(static pair => pair.Key)
                        .ToArray();
                    if (unowned.Length != 0)
                        findings.Add(Finding(SchemaInvestigationCodes.UnownedColumns, SchemaFindingSeverity.Info, TableSubject,
                            $"Table {container} holds column(s) [{string.Join(", ", unowned)}] beside Koan's document; " +
                            "Koan neither reads nor writes them.",
                            correction: null));
                    reads = true;
                    break;
                }
                default:
                {
                    if (SourcePlan.UsesLegacyProvisioningReadiness)
                    {
                        findings.Add(Finding(SchemaInvestigationCodes.TableAbsent, SchemaFindingSeverity.Info, TableSubject,
                            $"Table {container} does not exist; Koan creates it on first use.", correction: null));
                        reads = true;
                    }
                    else
                    {
                        findings.Add(Finding(SchemaInvestigationCodes.TableAbsent, SchemaFindingSeverity.Warning, TableSubject,
                            $"{typeof(TEntity).Name} is stored as a document but table {container} does not exist on source " +
                            $"'{SourcePlan.Source}', and this source does not provision it.",
                            "Create the table, correct [Storage(Name = ...)], or give the source StorageLifecycle=Managed and Access=ReadWrite."));
                        reads = false;
                    }
                    break;
                }
            }

            // T3b (05 section 3): declared encodings and a row converter are inert on the Document layout.
            findings.AddRange(DocumentInertDeclarations(container));
        }

        var report = Report(paradigm, LayoutWord(), container, catalog, findings) with
        {
            Properties = properties,
            Columns = columns,
            SuggestedEntitySource = suggestion,
            ReadsServiceable = reads,
            WritesServiceable = reads && writes && !policy.ReadOnly && SourcePlan.Access == DataSourceAccess.ReadWrite
        };
        return report;
    }

    private const string TableSubject = "Table";
    private const string EntitySubjectWord = "Entity";

    private RelationalColumnsResolution Resolve(
        RelationalEntityPlan<TEntity, TKey> probe,
        StorageAddress address,
        RelationalTableShape? catalog,
        RelationalTableDefinition table,
        string container) =>
        RelationalColumnsMapping.Resolve(new RelationalColumnsRequest(
            typeof(TEntity), typeof(TKey), SourcePlan.Source, address, catalog,
            probe.Dialect.ForeignValues, JsonTextColumnsQueryable, Scope.For(typeof(TEntity)),
            SchemaPolicy.Matching, ReportMode: true)
        {
            Provider = ProviderName,
            Table = table,
            Container = container,
            AcceptsConverter = static converter => converter is EntityRowConverter<TEntity>,
            ReadOnly = _layout.Policy.ReadOnly
        });

    /// <summary>
    /// Info <c>stored-not-applicable</c> for each <c>[Stored]</c> property and Info <c>converter-not-applicable</c> for a
    /// <c>[RowConverter&lt;T&gt;]</c> of an Entity stored as a document, where Koan writes its own encoding (DATA-0183).
    /// </summary>
    private static IEnumerable<SchemaInvestigationFinding> DocumentInertDeclarations(string container)
    {
        var entity = typeof(TEntity).Name;
        foreach (var property in typeof(TEntity).GetProperties(BindingFlags.Instance | BindingFlags.Public)
                     .Where(static property => property.GetIndexParameters().Length == 0 &&
                                               property.GetCustomAttribute<StoredAttribute>(inherit: true) is not null)
                     .OrderBy(static property => DeclarationOrder.Of(property)))
            yield return Finding(SchemaInvestigationCodes.StoredNotApplicable, SchemaFindingSeverity.Info, property.Name,
                $"{entity}.{property.Name} declares [Stored(...)], which applies only to the Columns layout; {entity} is " +
                $"stored as a document in {container}, where Koan writes the value in its own encoding.",
                correction: null);

        if (typeof(TEntity).GetCustomAttribute<RowConverterAttribute>(inherit: false) is { } converter)
            yield return Finding(SchemaInvestigationCodes.ConverterNotApplicable, SchemaFindingSeverity.Info, EntitySubjectWord,
                $"{entity} declares row converter {converter.ConverterType.Name}; it applies only to the Columns layout.",
                correction: null);
    }

    private SchemaParadigm ParadigmOf(RelationalTableShape? catalog)
    {
        if (catalog is null) return SchemaParadigm.Absent;
        var document = DeclaredMapping?.Bindings
            .FirstOrDefault(static binding => binding.Shape == MappingValueShape.Object && binding.LogicalPath.IsRoot)
            ?.PhysicalPath.Name ?? DocumentObjectColumn;
        var key = DeclaredMapping?.Identity.Parts is [var part] ? part.PhysicalPath.Name : DocumentKeyColumn;
        var hasDocument = catalog.Columns.Keys.Any(column => string.Equals(column, document, StringComparison.OrdinalIgnoreCase));
        return hasDocument && catalog.Identity.Count == 1 &&
               string.Equals(catalog.Identity[0], key, StringComparison.OrdinalIgnoreCase)
            ? SchemaParadigm.RelationalDocument
            : SchemaParadigm.RelationalFlatColumns;
    }

    private string LayoutWord() =>
        DeclaredMapping is not null ? SchemaInvestigationCodes.LayoutDeclaredMap
        : _layout.Layout == StorageLayout.Columns ? SchemaInvestigationCodes.LayoutColumns
        : SchemaInvestigationCodes.LayoutDocument;

    private SchemaInvestigationReport Report(
        SchemaParadigm paradigm,
        string layout,
        string container,
        RelationalTableShape? catalog,
        IReadOnlyList<SchemaInvestigationFinding> findings) => new()
        {
            Entity = typeof(TEntity).FullName ?? typeof(TEntity).Name,
            Source = SourcePlan.Source,
            Provider = ProviderName,
            Paradigm = paradigm,
            Layout = layout,
            LayoutReason = _layout.ReasonCode,
            ReadOnly = _layout.Policy.ReadOnly,
            ReadOnlyReason = _layout.Policy.ReadOnlyReason,
            Container = container,
            ContainerExists = catalog is not null,
            PrimaryKey = catalog?.Identity.ToArray() ?? [],
            Findings = findings.ToArray()
        };

    private static IReadOnlyList<SchemaPhysicalColumn> Physical(RelationalTableShape? catalog, Func<string, string?> boundTo) =>
        catalog is null
            ? []
            : catalog.Columns.Select(pair => new SchemaPhysicalColumn
            {
                Name = pair.Key,
                NativeType = pair.Value?.NativeType,
                Family = pair.Value?.Family.ToString(),
                Nullable = pair.Value?.Nullable,
                HasDefault = pair.Value?.HasDefault,
                IsGenerated = pair.Value?.IsGenerated == true,
                IsComputed = pair.Value?.IsProjected == true,
                IsKey = catalog.Identity.Contains(pair.Key, StringComparer.Ordinal),
                BoundTo = boundTo(pair.Key)
            }).ToArray();

    private static SchemaInvestigationFinding Finding(
        string code,
        SchemaFindingSeverity severity,
        string subject,
        string detail,
        string? correction) => new()
        {
            Code = code,
            Severity = severity,
            Subject = subject,
            Detail = detail,
            Correction = correction
        };
}
