using System.Data.Common;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Relational.Execution;

public sealed partial class RelationalStore<TEntity, TKey>
{
    private const string DocumentKeyColumn = "Id";
    private const string DocumentObjectColumn = "Json";
    private const string TableSubject = "Table";
    private const string EntitySubjectWord = "Entity";
    private const string IndexDriftCode = "index-drift";

    private async Task<RelationalTableShape?> DescribeTable(RelationalTableDefinition table, CancellationToken ct)
    {
        if (_operations.DescribeTable is { } customDescribe)
            return await customDescribe(table, ct).ConfigureAwait(false);

        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        var ddl = _operations.CreateDdl();
        try
        {
            return await ddl.Describe(table, ct).ConfigureAwait(false);
        }
        finally
        {
            await DisposeDdl(ddl).ConfigureAwait(false);
        }
    }

    private async Task<RelationalSchemaValidation> ValidateSchema(
        RelationalRoutePlan<TEntity, TKey> route,
        CancellationToken ct)
    {
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        var ddl = _operations.CreateDdl();
        try
        {
            return await _schema.Validate(
                route.Mapping, ddl, Dialect, _bindingPlan.EffectiveSchemaPolicy(route.Container), ct).ConfigureAwait(false);
        }
        finally
        {
            await DisposeDdl(ddl).ConfigureAwait(false);
        }
    }

    private async ValueTask<DataTargetValidation> ValidateTarget(ContainerName container, CancellationToken ct)
    {
        _operations.CurrentTransactionUnit?.Invoke()?.OnRollback(
            $"variant:{container.Value}",
            () => _binding.BindingNode.Forget($"variant:{container.Value}"));

        RelationalRoutePlan<TEntity, TKey> route;
        try
        {
            route = await EnsureRoute(container, ct).ConfigureAwait(false);
        }
        catch (SchemaMismatchException mismatch)
        {
            return DataTargetValidation.Invalid(
                AdapterReason.Misconfigured,
                mismatch.Message,
                "Align the existing table schema with the Entity Columns binding.",
                untilChanged: false,
                error: () => mismatch);
        }
        catch (NotSupportedException unsupported)
        {
            return DataTargetValidation.Invalid(
                AdapterReason.Misconfigured,
                unsupported.Message,
                "Review the Entity layout and partition configuration.",
                untilChanged: false,
                error: () => unsupported);
        }

        var policy = _bindingPlan.EffectiveSchemaPolicy(container);
        var validation = await ValidateSchema(route, ct).ConfigureAwait(false);
        var mayAutoProvision = SourcePlan.UsesLegacyProvisioningReadiness && policy.Ddl == RelationalDdlPolicy.AutoCreate;
        var graph = _services.GetRequiredService<AdapterGraph>();
        var ddlGateOpen = mayAutoProvision &&
                          RelationalDdlGate.MayCreate(graph, SourcePlan, policy.Ddl, policy.AllowProductionDdl);

        var drift = validation.Findings
            .Where(finding =>
                finding.Kind == RelationalSchemaFindingKind.Drift &&
                finding.Corrective &&
                !(ddlGateOpen && string.Equals(finding.Code, IndexDriftCode, StringComparison.Ordinal)))
            .ToArray();

        if (!validation.TableExists)
        {
            if (mayAutoProvision)
            {
                return DataTargetValidation.Missing(
                    $"Table '{route.TableName}' does not exist.",
                    $"Allow provisioning to create '{route.TableName}'.",
                    whenUncreatable: () => CreateSchemaMismatchException(validation.Plan.Table, validation.Corrective, policy));
            }

            if (policy.Ddl == RelationalDdlPolicy.NoDdl)
            {
                var detail = $"Relational schema creation was rejected for {Dialect.ProviderName}/{validation.Plan.Table} ({typeof(TEntity).FullName ?? typeof(TEntity).Name}). " +
                             $"DDL is disabled by policy '{policy.Ddl}'.";
                return DataTargetValidation.Invalid(
                    AdapterReason.MissingDependency,
                    detail,
                    $"Create table '{route.TableName}' or enable DDL provisioning.",
                    untilChanged: false,
                    error: () => new InvalidOperationException(detail));
            }

            return DataTargetValidation.Invalid(
                AdapterReason.MissingDependency,
                $"Table '{route.TableName}' does not exist on source '{SourcePlan.Source}'.",
                $"Create table '{route.TableName}' or enable DDL provisioning.",
                untilChanged: false,
                error: () => CreateSchemaMismatchException(validation.Plan.Table, validation.Corrective, policy));
        }

        var absentIdentity = validation.Absent.Where(finding =>
            validation.Plan.Table.Columns.Any(col => col.IsIdentity && string.Equals(col.Name, finding.Subject, StringComparison.Ordinal)))
            .ToArray();

        if (drift.Length != 0)
        {
            return DataTargetValidation.Invalid(
                AdapterReason.Misconfigured,
                $"Table '{route.TableName}' has schema drift.",
                $"Align table '{route.TableName}' with the entity schema.",
                untilChanged: false,
                error: () => CreateSchemaMismatchException(validation.Plan.Table, drift, policy));
        }

        if (absentIdentity.Length != 0)
        {
            return DataTargetValidation.Invalid(
                AdapterReason.Misconfigured,
                $"Table '{route.TableName}' is missing its primary key column.",
                $"Align the primary key columns of '{route.TableName}'.",
                untilChanged: false,
                error: () => CreateSchemaMismatchException(validation.Plan.Table, absentIdentity, policy));
        }

        var needsLexical = validation.Findings.Any(static f => f.Subject.StartsWith("Lexical:", StringComparison.Ordinal));
        if (ddlGateOpen && (!validation.IsComplete || needsLexical))
        {
            return DataTargetValidation.Missing(
                $"Table '{route.TableName}' requires schema synchronization.",
                "Allow provisioning to add missing columns or indexes.",
                whenUncreatable: () => CreateSchemaMismatchException(validation.Plan.Table, validation.Corrective, policy));
        }

        if (!validation.IsServiceable)
        {
            return DataTargetValidation.Invalid(
                AdapterReason.Misconfigured,
                $"Table '{route.TableName}' is not serviceable under schema policy {policy.Matching}.",
                "Resolve corrective schema findings or enable AutoCreate.",
                untilChanged: false,
                error: () => CreateSchemaMismatchException(validation.Plan.Table, validation.Corrective, policy));
        }

        if (validation.Findings.Count > 0)
        {
            return DataTargetValidation.Degraded(
                AdapterReason.MissingDependency,
                validation.Findings[0].Detail,
                "Inspect schema validation findings.");
        }

        return DataTargetValidation.Present;
    }

    private async ValueTask<StepVerdict> ProvisionTarget(ContainerName container, CancellationToken ct)
    {
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var policy = _bindingPlan.EffectiveSchemaPolicy(container);
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        var ddl = _operations.CreateDdl();
        try
        {
            await _schema.EnsureCreated(route.Mapping, ddl, Dialect, policy, ct).ConfigureAwait(false);
            return StepVerdict.Fine;
        }
        finally
        {
            await DisposeDdl(ddl).ConfigureAwait(false);
        }
    }

    private async ValueTask<StepVerdict> VerifyTarget(ContainerName container, CancellationToken ct)
    {
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var policy = _bindingPlan.EffectiveSchemaPolicy(container);
        var validation = await ValidateSchema(route, ct).ConfigureAwait(false);
        if (!validation.IsServiceable)
            throw CreateSchemaMismatchException(validation.Plan.Table, validation.Corrective, policy);
        if (validation.Findings.Count > 0)
            return StepVerdict.Degraded(
                AdapterReason.MissingDependency,
                validation.Findings[0].Detail,
                "Inspect schema validation findings.");
        return StepVerdict.Fine;
    }

    private SchemaMismatchException CreateSchemaMismatchException(
        RelationalTableDefinition table,
        IReadOnlyList<RelationalSchemaFinding> findings,
        RelationalSchemaPolicy policy) => new(
        typeof(TEntity).FullName ?? typeof(TEntity).Name,
        table,
        policy.Matching,
        findings,
        IsDdlAllowed(policy));

    private bool IsDdlAllowed(RelationalSchemaPolicy policy) =>
        policy.TableOwnership != RelationalTableOwnership.Foreign &&
        policy.StorageLifecycle == StorageLifecycle.Managed &&
        policy.Access == DataSourceAccess.ReadWrite &&
        policy.Ddl == RelationalDdlPolicy.AutoCreate &&
        RelationalDdlGate.MayCreate(_services.GetRequiredService<AdapterGraph>(), SourcePlan, policy.Ddl, policy.AllowProductionDdl);

    internal async Task<SchemaInvestigationReport> InvestigateCore(ContainerName current, CancellationToken ct)
    {
        var layoutDecision = _bindingPlan.LayoutDecision;
        var policy = layoutDecision.Policy;
        var columnsLayout = _bindingPlan.EffectiveLayout == StorageLayout.Columns;

        if (columnsLayout && _bindingPlan.HasPartitionRefusal(current))
            throw _bindingPlan.PartitionRefusal(current);

        var address = _bindingPlan.DeclaredMapping?.Container ?? _bindingPlan.DefaultStorageAddress(current);
        var probeMapping = RelationalColumnsMapping.Probe(typeof(TEntity), SourcePlan.Source, address);
        var table = RelationalBindingPlan<TEntity, TKey>.CatalogTable(probeMapping, _bindingPlan.BaseSchemaPolicy.DefaultSchema);
        var containerLabel = RelationalBindingPlan<TEntity, TKey>.ContainerLabel(probeMapping, _bindingPlan.BaseSchemaPolicy.DefaultSchema);
        var findings = new List<SchemaInvestigationFinding>();

        RelationalTableShape? catalog;
        try
        {
            catalog = await DescribeTable(table, ct).ConfigureAwait(false);
        }
        catch (DbException error)
        {
            findings.Add(Finding(SchemaInvestigationCodes.CatalogUnreachable, SchemaFindingSeverity.Warning, TableSubject,
                $"Catalog of {containerLabel} could not be read ({error.GetType().Name}).", correction: null));
            return Report(SchemaParadigm.Unknown, layout: LayoutWord(), containerLabel, catalog: null, findings) with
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

        if (_bindingPlan.DeclaredMapping is { } declared)
        {
            var route = GetOrCompileVariant(current, _bindingPlan.CurrentBound!);
            var validation = await ValidateSchema(route, ct).ConfigureAwait(false);
            findings.AddRange(validation.Findings.Select(static finding => new SchemaInvestigationFinding
            {
                Code = finding.Code ?? SchemaInvestigationCodes.Validation,
                Severity = finding.Corrective ? SchemaFindingSeverity.Refusal : SchemaFindingSeverity.Warning,
                Subject = finding.Subject,
                Detail = finding.Detail
            }));
            properties = declared.Bindings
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
            columns = Physical(catalog, boundTo: column => declared.Bindings
                .FirstOrDefault(binding => string.Equals(binding.PhysicalPath.Name, column, StringComparison.OrdinalIgnoreCase))
                ?.LogicalPath.ToString());
            reads = validation.IsServiceable;
        }
        else if (columnsLayout)
        {
            var resolution = ResolveInvestigation(address, catalog, table, containerLabel);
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
                        $"Table {containerLabel} has no Koan document column; {typeof(TEntity).Name} is configured for the Document layout.",
                        $"Declare [Storage(Layout = StorageLayout.Columns)] on {typeof(TEntity).Name} or set " +
                        $"Koan:Data:Sources:{SourcePlan.Source}:Layout=Columns."));
                    findings.Add(Finding(SchemaInvestigationCodes.DryRun, SchemaFindingSeverity.Info, EntitySubjectWord,
                        $"The findings that follow are a dry run of the Columns binding of {typeof(TEntity).Name} on {containerLabel}.",
                        correction: null));
                    var dryRun = ResolveInvestigation(address, catalog, table, containerLabel);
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
                            $"Table {containerLabel} holds column(s) [{string.Join(", ", unowned)}] beside Koan's document; " +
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
                            $"Table {containerLabel} does not exist; Koan creates it on first use.", correction: null));
                        reads = true;
                    }
                    else
                    {
                        findings.Add(Finding(SchemaInvestigationCodes.TableAbsent, SchemaFindingSeverity.Warning, TableSubject,
                            $"{typeof(TEntity).Name} is stored as a document but table {containerLabel} does not exist on source " +
                            $"'{SourcePlan.Source}', and this source does not provision it.",
                            "Create the table, correct [Storage(Name = ...)], or give the source StorageLifecycle=Managed and Access=ReadWrite."));
                        reads = false;
                    }
                    break;
                }
            }

            findings.AddRange(DocumentInertDeclarations(containerLabel));
        }

        return Report(paradigm, LayoutWord(), containerLabel, catalog, findings) with
        {
            Properties = properties,
            Columns = columns,
            SuggestedEntitySource = suggestion,
            ReadsServiceable = reads,
            WritesServiceable = reads && writes && !policy.ReadOnly && SourcePlan.Access == DataSourceAccess.ReadWrite
        };
    }

    private RelationalColumnsResolution ResolveInvestigation(
        StorageAddress address,
        RelationalTableShape? catalog,
        RelationalTableDefinition table,
        string container) =>
        RelationalColumnsMapping.Resolve(new RelationalColumnsRequest(
            typeof(TEntity), typeof(TKey), SourcePlan.Source, address, catalog,
            Dialect.ForeignValues, _operations.JsonTextColumnsQueryable, _bindingPlan.Scope,
            _bindingPlan.BaseSchemaPolicy.Matching, ReportMode: true)
        {
            Provider = ProviderName,
            Table = table,
            Container = container,
            AcceptsConverter = static converter => converter is EntityRowConverter<TEntity>,
            ReadOnly = _bindingPlan.LayoutDecision.Policy.ReadOnly
        });

    private static IEnumerable<SchemaInvestigationFinding> DocumentInertDeclarations(string container)
    {
        var descriptor = Koan.Data.Core.Model.EntityDescriptor.For<TEntity>();
        var entity = typeof(TEntity).Name;
        foreach (var member in descriptor.Members
                     .Where(static member => member.Stored?.Attribute is not null)
                     .OrderBy(static member => DeclarationOrder.Of(member.Property)))
            yield return Finding(SchemaInvestigationCodes.StoredNotApplicable, SchemaFindingSeverity.Info, member.Name,
                $"{entity}.{member.Name} declares [Stored(...)], which applies only to the Columns layout; {entity} is " +
                $"stored as a document in {container}, where Koan writes the value in its own encoding.",
                correction: null);

        if (descriptor.Policy.RowConverter is { } converter)
            yield return Finding(SchemaInvestigationCodes.ConverterNotApplicable, SchemaFindingSeverity.Info, EntitySubjectWord,
                $"{entity} declares row converter {converter.ConverterType.Name}; it applies only to the Columns layout.",
                correction: null);
    }

    private SchemaParadigm ParadigmOf(RelationalTableShape? catalog)
    {
        if (catalog is null) return SchemaParadigm.Absent;
        var document = _bindingPlan.DeclaredMapping?.Bindings
            .FirstOrDefault(static binding => binding.Shape == MappingValueShape.Object && binding.LogicalPath.IsRoot)
            ?.PhysicalPath.Name ?? DocumentObjectColumn;
        var key = _bindingPlan.DeclaredMapping?.Identity.Parts is [var part] ? part.PhysicalPath.Name : DocumentKeyColumn;
        var hasDocument = catalog.Columns.Keys.Any(column => string.Equals(column, document, StringComparison.OrdinalIgnoreCase));
        return hasDocument && catalog.Identity.Count == 1 &&
               string.Equals(catalog.Identity[0], key, StringComparison.OrdinalIgnoreCase)
            ? SchemaParadigm.RelationalDocument
            : SchemaParadigm.RelationalFlatColumns;
    }

    private string LayoutWord() =>
        _bindingPlan.DeclaredMapping is not null ? SchemaInvestigationCodes.LayoutDeclaredMap
        : _bindingPlan.EffectiveLayout == StorageLayout.Columns ? SchemaInvestigationCodes.LayoutColumns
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
            LayoutReason = _bindingPlan.LayoutDecision.ReasonCode,
            ReadOnly = _bindingPlan.LayoutDecision.Policy.ReadOnly,
            ReadOnlyReason = _bindingPlan.LayoutDecision.Policy.ReadOnlyReason,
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
