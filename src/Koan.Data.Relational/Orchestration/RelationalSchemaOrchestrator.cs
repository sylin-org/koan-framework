using System.Collections.Immutable;
using System.Reflection;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Execution;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Relational.Orchestration;

/// <param name="graph">The graph of the host this orchestrator serves; core's provisioning gate judges DDL by its
/// environment.</param>
/// <param name="scope">The host's row-scoped scope plan (the tenant). A unique index on an entity it scopes
/// leads with the scope's managed fields (DATA-0150). Without it no index is scoped.</param>
/// <param name="logger">Where the redundant global index an earlier version built is reported.</param>
internal sealed class RelationalSchemaOrchestrator(
    Koan.Core.Nodes.AdapterGraph graph,
    DataScopePlan? scope = null,
    ILogger<RelationalSchemaOrchestrator>? logger = null) : IRelationalSchemaOrchestrator
{
    /// <summary>The unproved claim a declared index carries on a table Koan does not own (DATA-0183 S4).</summary>
    private const string IndexNotBuiltClaim = "IndexNotBuilt:";

    private const string IndexDriftCode = "index-drift";

    /// <summary>The DDL refusal on a table Koan does not own (DATA-0183 S6).</summary>
    private const string ForeignDdlRefusal =
        "The Columns layout binds a table Koan does not own; Koan never creates or alters it (DATA-0183).";

    public RelationalSchemaPlan Plan(
        MappingPlan mapping,
        IRelationalDialect dialect,
        RelationalSchemaPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(policy);

        var json = dialect as IRelationalJsonPaths;
        var hasLexical = dialect is IRelationalFullText;
        var projectsScalarColumns = json?.ProjectsScalarColumns ?? false;
        var maxJsonDepth = json?.MaxDepth ?? 0;
        var hasJsonFunctions = maxJsonDepth > 1;
        var supportsMappedIndexes = true;
        var supportsRewriteFree = json?.RewriteFreeIndexes ?? true;
        var supportsManagedFieldIndexParts = json?.IndexesManagedFields ?? false;
        var grammar = dialect is INamingProvider naming ? naming.Names : NameGrammar.Unbounded;
        var containerName = mapping.Container.Name;

        var identityIds = mapping.Identity.Parts
            .Select(static part => part.Id)
            .ToHashSet(StringComparer.Ordinal);
        var columns = mapping.Bindings
            .GroupBy(static binding => binding.PhysicalPath.Name, StringComparer.Ordinal)
            .Select(group => CompileColumn(group, identityIds))
            .ToList();
        var rowScope = ScopeOf(mapping);
        columns.AddRange(CompileProjections(
            mapping,
            projectsScalarColumns && hasJsonFunctions,
            columns,
            supportsManagedFieldIndexParts ? rowScope.Parts : []));
        if (maxJsonDepth == 1)
            columns.AddRange(CompileShadowColumns(mapping, columns, rowScope.Parts));

        var unproved = new List<string>();
        var refused = new List<string>();
        var foreign = policy.TableOwnership == RelationalTableOwnership.Foreign;
        var indexes = mapping.Indexes.Select(index =>
        {
            // DATA-0150: a unique index on a row-scoped entity is unique per scope (per tenant), so it leads with the
            // scope's managed fields, read the way every filter reads them.
            var scopable = rowScope.Parts.Length != 0 && index.Unique && !index.Primary;
            var scoped = scopable && supportsManagedFieldIndexParts;
            // A store that cannot key a managed field keeps the global index it always built, and says so.
            if (scopable && !scoped) unproved.Add($"TenantScope:{index.Name}");

            var memberNames = index.Bindings.Select(static binding => binding.LogicalPath.Leaf).ToArray();
            var issuedName = index.Primary
                ? null
                : StorageNameGenerator.IssueIndexName(
                    containerName,
                    index.NameDeclared ? index.Name : null,
                    memberNames,
                    index.Unique,
                    grammar,
                    partitioned: policy.Partitioned,
                    scopeLeading: scoped ? rowScope.FieldNames : null);
            var name = issuedName?.Value ?? index.Name;

            var nested = scoped || index.Bindings.Any(static binding => binding.PhysicalPath.IsNested);
            var derived = index.Bindings.Any(static binding =>
                binding.Descriptor.Authority == MappingAuthority.Derived);
            var rewriteFree = !derived || supportsRewriteFree;
            var keysSupported = index.Bindings.All(binding => dialect.CanIndexKey(binding.PhysicalType)) &&
                (!scoped || rowScope.Parts.All(part => dialect.CanIndexKey(part.PhysicalType)));
            var depthExceeded = !foreign && !index.Primary && index.Bindings.Any(binding =>
                binding.PhysicalPath.IsNested && binding.PhysicalPath.Segments.Count > maxJsonDepth);

            if (foreign)
            {
                // A table Koan does not own (DATA-0183): Koan builds no index on it, so every declared one is unproved
                // and a required one is refused.
                if (!index.Primary)
                {
                    unproved.Add($"{IndexNotBuiltClaim}{name}");
                    if (index.Required)
                        refused.Add(
                            $"Index '{name}' is required and Koan does not build indexes on a table it does not own " +
                            "(Columns layout, DATA-0183). Build it in the database, or drop Required.");
                }
            }
            else
            {
                var shortfalls = new List<string>();
                if (!index.Primary && !supportsMappedIndexes) shortfalls.Add($"Index:{name}");
                if (derived && !rewriteFree) shortfalls.Add($"RewriteFree:{name}");
                if (nested && !supportsRewriteFree)
                    shortfalls.Add($"ExpressionIndex:{name}");
                if (index.Ttl && !index.FallbackPlainIndex) shortfalls.Add($"TTL:{name}");
                if (!index.Primary && !keysSupported) shortfalls.Add($"IndexKey:{name}");
                unproved.AddRange(shortfalls);
                // Declared as depended upon, and this store cannot build it. Reporting that as unproved would leave
                // the application to discover under load what it already said it could not accept (DATA-0119 rule 3).
                if (index.Required && shortfalls.Count != 0)
                    refused.Add(
                        $"Index '{name}' is required and {dialect.ProviderName} cannot build it " +
                        $"({string.Join(", ", shortfalls)}). Drop Required to accept the reads resolving without it, " +
                        "index a value this store can key, or select a store that can.");
                if (depthExceeded)
                    refused.Add(
                        $"Index '{name}' references a nested path exceeding {dialect.ProviderName}'s MaxDepth={maxJsonDepth}.");
            }
            var parts = index.Bindings.Select(static binding => new RelationalIndexPart(
                binding.PhysicalPath, binding.PhysicalType, EncodingId(binding))).ToArray();
            var definition = new RelationalIndexDefinition(
                name,
                scoped ? rowScope.Parts.Concat(parts) : parts,
                index.Unique,
                index.Primary,
                index.Ttl,
                rewriteFree,
                keysSupported,
                index.Required,
                index.NameDeclared)
            {
                IssuedName = issuedName,
                MappingName = index.Name,
                FallbackPlainIndex = index.FallbackPlainIndex,
                DepthExceeded = depthExceeded
            };
            if (!scoped) return definition;

            var unscopedIssued = StorageNameGenerator.IssueIndexName(
                containerName,
                index.NameDeclared ? index.Name : null,
                memberNames,
                index.Unique,
                grammar,
                partitioned: policy.Partitioned,
                scopeLeading: null);
            var unpartitionedName = policy.Partitioned && index.NameDeclared
                ? StorageNameGenerator.IssueIndexName(
                    containerName,
                    index.Name,
                    memberNames,
                    index.Unique,
                    grammar,
                    partitioned: false,
                    scopeLeading: null).Value
                : null;
            return definition with
            {
                Unscoped = new RelationalIndexDefinition(
                    unscopedIssued.Value,
                    parts,
                    index.Unique,
                    index.Primary,
                    index.Ttl,
                    rewriteFree,
                    index.Bindings.All(binding => dialect.CanIndexKey(binding.PhysicalType)),
                    index.Required,
                    index.NameDeclared)
                {
                    IssuedName = unscopedIssued,
                    MappingName = index.Name,
                    FallbackPlainIndex = index.FallbackPlainIndex,
                    UnpartitionedName = unpartitionedName
                }
            };
        }).ToArray();

        var table = new RelationalTableDefinition(
            mapping.Container.Namespace.Count == 0
                ? ResolveSchema(policy)
                : string.Join('.', mapping.Container.Namespace),
            mapping.Container.Name,
            columns,
            mapping.Identity.Parts.Select(static part => part.PhysicalPath.Name).ToArray());
        // A lexical index is declared beside the keyed indexes and served from a structure of its own. A store that
        // cannot keep one records the claim as unproved and builds nothing; the Data facade refuses the entity's first
        // write on such a route, so the shortfall is never discovered under load.
        RelationalLexicalDefinition? lexical = null;
        if (mapping.Lexical is { } declared)
        {
            var lexicalName = StorageNameGenerator.IssueLexicalIndexName(containerName, grammar).Value;
            lexical = new RelationalLexicalDefinition(
                lexicalName,
                declared.Bindings.Select(static binding => new RelationalIndexPart(
                    binding.PhysicalPath, binding.PhysicalType, EncodingId(binding))).ToArray(),
                declared.Language);
            if (!hasLexical) unproved.Add($"Lexical:{lexicalName}");
        }

        var plan = new RelationalSchemaPlan(mapping, table, indexes, unproved, refused, lexical);
        RelationalPlanGuard.Validate(mapping, plan);
        return plan;
    }

    public async Task<RelationalSchemaValidation> Validate(
        MappingPlan mapping,
        IRelationalDdlExecutor ddl,
        IRelationalDialect dialect,
        RelationalSchemaPolicy policy,
        CancellationToken ct = default)
    {
        var (validation, _, _, _) = await ValidateCore(mapping, ddl, dialect, policy, ct).ConfigureAwait(false);
        return validation;
    }

    private async Task<(
        RelationalSchemaValidation Validation,
        RelationalTableShape? Shape,
        IReadOnlyDictionary<string, string>? Stamps,
        bool LexicalExists)> ValidateCore(
        MappingPlan mapping,
        IRelationalDdlExecutor ddl,
        IRelationalDialect dialect,
        RelationalSchemaPolicy policy,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ddl);
        ArgumentNullException.ThrowIfNull(dialect);
        ct.ThrowIfCancellationRequested();
        var plan = Plan(mapping, dialect, policy);
        var unverified = plan.UnprovedClaims
            .Select(static claim => new RelationalSchemaFinding(
                claim,
                RelationalSchemaFindingKind.Unverified,
                $"Mapped intent {claim} has no proven native form on this store.",
                Corrective: false))
            .ToArray();

        var refusals = plan.RefusedRequirements
            .Select(static detail => new RelationalSchemaFinding(
                "RequiredIndex", RelationalSchemaFindingKind.Drift, detail, Corrective: true))
            .ToArray();

        // One depth across every relational store (Rel §3, §7): presence, family, nullability, key membership.
        var foreign = policy.TableOwnership == RelationalTableOwnership.Foreign;
        var shape = await ddl.Describe(plan.Table, ct).ConfigureAwait(false);
        if (shape is null)
            return (
                new RelationalSchemaValidation(
                    plan,
                    tableExists: false,
                    plan.Table.Columns.Select(column => foreign ? ForeignAbsent(column) : Absent(column, policy))
                        .Concat(refusals).Concat(unverified)),
                null,
                null,
                false);

        var found = new List<RelationalSchemaFinding>();

        // F11: Koan's own convention meeting a table that has no document column. Adding the column would make every
        // existing row load as an empty entity, so the table is refused before EnsureCreated could alter it.
        var root = policy.TableOwnership == RelationalTableOwnership.Framework
            ? mapping.Bindings.FirstOrDefault(static binding =>
                binding.Shape == MappingValueShape.Object && binding.LogicalPath.IsRoot)
            : null;
        var foreignTable = root is not null && !shape.Columns.ContainsKey(root.PhysicalPath.Name);
        if (foreignTable)
            found.Add(new RelationalSchemaFinding(
                root!.PhysicalPath.Name,
                RelationalSchemaFindingKind.Drift,
                ForeignTableDetail(mapping, plan.Table, policy, root.PhysicalPath.Name),
                Corrective: true) { Code = SchemaInvestigationCodes.ForeignTable });

        foreach (var expected in plan.Table.Columns)
        {
            if (foreignTable && string.Equals(expected.Name, root!.PhysicalPath.Name, StringComparison.Ordinal))
                continue;
            if (!shape.Columns.TryGetValue(expected.Name, out var actual))
            {
                found.Add(foreign ? ForeignAbsent(expected) : Absent(expected, policy));
                continue;
            }
            // A table Koan does not own is never compared column by column: its types are the foreign writer's.
            if (foreign) continue;
            if (actual is null)
            {
                found.Add(new RelationalSchemaFinding(
                    expected.Name,
                    RelationalSchemaFindingKind.Unverified,
                    $"Column {expected.Name} is present; this store cannot describe its definition.",
                    Corrective: false));
                continue;
            }
            // A column that holds its own values is never rebuilt into a projection, on any ownership.
            if (expected.IsProjected && actual is { IsProjected: false })
            {
                found.Add(new RelationalSchemaFinding(
                    expected.Name,
                    RelationalSchemaFindingKind.Drift,
                    $"Column {expected.Name} holds its own values (it is not computed); Koan will not replace it with a " +
                    "projection. Rename the column or map it explicitly.",
                    Corrective: true) { Code = SchemaInvestigationCodes.ProjectionOverValue });
                continue;
            }
            if (Matches(dialect, expected, actual)) continue;
            found.Add(new RelationalSchemaFinding(
                expected.Name,
                RelationalSchemaFindingKind.Drift,
                $"Column {expected.Name} must be {Describe(expected, dialect)}; found {actual}.",
                Corrective: IsCorrective(expected, policy)));
        }

        if (!plan.Table.Identity.SequenceEqual(shape.Identity, StringComparer.OrdinalIgnoreCase))
            found.Add(new RelationalSchemaFinding(
                "PrimaryKey",
                RelationalSchemaFindingKind.Drift,
                $"Primary key must be [{string.Join(", ", plan.Table.Identity)}]; " +
                $"found [{string.Join(", ", shape.Identity)}].",
                Corrective: true));

        // A store-level concern the neutral column model cannot express — a storage engine, a collation default.
        // It is reported in the store's own words and always stops the mapping, because a store that raises one
        // has said this container cannot serve the shape at all.
        found.AddRange(shape.Incompatible.Select(static detail => new RelationalSchemaFinding(
            "Container", RelationalSchemaFindingKind.Drift, detail, Corrective: true)));

        IReadOnlyDictionary<string, string>? stamps = null;
        var lexicalExists = false;
        if (!foreign)
        {
            var managedIndexes = plan.Indexes.Where(IsManagedIndex).ToArray();
            var lexical = plan.Lexical is { } l && dialect is IRelationalFullText ? l : null;
            if (managedIndexes.Length > 0 || lexical is not null)
            {
                var slots = new List<string>(managedIndexes.Length + (lexical is null ? 0 : 1));
                foreach (var index in managedIndexes)
                    slots.Add(RelationalStampStore.IndexSlot(plan.Table, index.Name));
                if (lexical is not null)
                    slots.Add(RelationalStampStore.LexicalSlot(plan.Table, lexical.Name));

                stamps = await ddl.ReadStamps(plan.Table.Schema, slots, ct).ConfigureAwait(false);
                if (stamps is not null && managedIndexes.Length > 0)
                {
                    var existingNames = shape.Indexes
                        .Select(static index => index.Name)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var index in managedIndexes)
                    {
                        var exists = existingNames.Contains(index.Name);
                        var expectedStamp = RelationalStampStore.StampFor(dialect, plan.Table, index);
                        var slot = RelationalStampStore.IndexSlot(plan.Table, index.Name);
                        var matches = exists &&
                                      stamps.TryGetValue(slot, out var held) &&
                                      string.Equals(held, expectedStamp, StringComparison.Ordinal);
                        if (matches) continue;
                        found.Add(new RelationalSchemaFinding(
                            $"Index:{index.Name}",
                            RelationalSchemaFindingKind.Drift,
                            exists
                                ? $"Index '{index.Name}' on {plan.Table} has drifted from the declared index plan."
                                : $"Index '{index.Name}' on {plan.Table} is missing.",
                            Corrective: index.Required)
                        { Code = IndexDriftCode });
                    }
                }
            }

            if (lexical is not null)
            {
                lexicalExists = await ddl.HasLexicalIndex(plan.Table, lexical, ct).ConfigureAwait(false);
                var expectedStamp = RelationalStampStore.StampForLexical(dialect, plan.Table, lexical);
                var lexicalMatches = lexicalExists &&
                                     (stamps is null ||
                                      (stamps.TryGetValue(RelationalStampStore.LexicalSlot(plan.Table, lexical.Name), out var held) &&
                                       string.Equals(held, expectedStamp, StringComparison.Ordinal)));
                if (!lexicalMatches)
                {
                    found.Add(new RelationalSchemaFinding(
                        $"Lexical:{lexical.Name}",
                        RelationalSchemaFindingKind.Unverified,
                        lexicalExists
                            ? $"Lexical index {lexical.Name} has drifted from the declaration."
                            : $"Lexical index {lexical.Name} is not present.",
                        Corrective: false));
                }
            }
        }

        return (
            new RelationalSchemaValidation(plan, tableExists: true, found.Concat(refusals).Concat(unverified)),
            shape,
            stamps,
            lexicalExists);
    }

    public async Task<RelationalSchemaValidation> EnsureCreated(
        MappingPlan mapping,
        IRelationalDdlExecutor ddl,
        IRelationalDialect dialect,
        RelationalSchemaPolicy policy,
        CancellationToken ct = default)
    {
        var (validation, shape, stamps, lexicalExists) = await ValidateCore(mapping, ddl, dialect, policy, ct)
            .ConfigureAwait(false);
        var plan = validation.Plan;
        var allowed = IsDdlAllowed(policy);

        // Drift is not repairable by adding columns, so it is reported before consent is even considered:
        // whether Koan may issue DDL has no bearing on a table that is already the wrong shape.
        // Index drift is repairable when the DDL gate is open, so it stops boot only when the gate is closed.
        var drift = validation.Findings
            .Where(finding =>
                finding.Kind == RelationalSchemaFindingKind.Drift &&
                finding.Corrective &&
                !(allowed && string.Equals(finding.Code, IndexDriftCode, StringComparison.Ordinal)))
            .ToArray();
        if (drift.Length != 0)
            throw new SchemaMismatchException(
                mapping.EntityType.FullName ?? mapping.EntityType.Name,
                plan.Table,
                policy.Matching,
                drift,
                allowed);

        var absent = validation.Absent
            .Select(finding => plan.Table.Columns.FirstOrDefault(column =>
                string.Equals(column.Name, finding.Subject, StringComparison.Ordinal)))
            .OfType<RelationalColumnDefinition>()
            .ToArray();

        // No ALTER makes an existing table key on a column it does not have, so an absent identity column on a
        // table that exists is a mismatch to report, not work to schedule.
        if (validation.TableExists && absent.Any(static column => column.IsIdentity))
            throw new SchemaMismatchException(
                mapping.EntityType.FullName ?? mapping.EntityType.Name,
                plan.Table,
                policy.Matching,
                validation.Absent.Where(finding => absent.Any(column =>
                    column.IsIdentity && string.Equals(column.Name, finding.Subject, StringComparison.Ordinal)))
                    .ToArray(),
                allowed);

        if (!validation.TableExists || absent.Length != 0)
        {
            EnsureDdlAllowed(policy, dialect, plan.Table);
            if (!validation.TableExists)
            {
                await ddl.Create(plan.Table, ct).ConfigureAwait(false);
            }
            else
            {
                foreach (var column in absent)
                    await ddl.AddColumn(plan.Table, column, ct).ConfigureAwait(false);
            }
        }

        // The one drift an existing table is corrected into rather than merely told about. A projected column
        // holds no value of its own — the store recomputes it from the document — so rebuilding one loses
        // nothing whatever it had drifted into, and an upgraded database repairs itself on the boot that
        // notices, under the same consent that would have created the column. Nothing else is repaired: replacing
        // a column that holds its own value is how a framework destroys data by being wrong about what it sees.
        // Rebuilding precedes index creation so an index is never built over an expression about to change.
        if (allowed)
        {
            foreach (var column in RepairableProjections(validation))
                await ddl.RebuildProjection(plan.Table, column, ct).ConfigureAwait(false);
        }

        var foreign = policy.TableOwnership == RelationalTableOwnership.Foreign;
        if (allowed && !foreign)
        {
            var existingNames = shape?.Indexes
                .Select(static index => index.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
                ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var index in plan.Indexes.Where(IsManagedIndex))
            {
                var exists = existingNames.Contains(index.Name);
                var slot = RelationalStampStore.IndexSlot(plan.Table, index.Name);
                var expectedStamp = RelationalStampStore.StampFor(dialect, plan.Table, index);
                var matches = exists &&
                              stamps is not null &&
                              stamps.TryGetValue(slot, out var held) &&
                              string.Equals(held, expectedStamp, StringComparison.Ordinal);
                if (!matches)
                {
                    await ddl.CreateIndex(plan.Table, index, replace: exists, ct).ConfigureAwait(false);
                    await ddl.WriteStamp(plan.Table.Schema, slot, expectedStamp, ct).ConfigureAwait(false);
                }

                if (index.Unscoped is { } global)
                    ReportGlobal(plan.Table, index, global, shape);
            }

            if (plan.Lexical is { } lexical && dialect is IRelationalFullText)
            {
                var slot = RelationalStampStore.LexicalSlot(plan.Table, lexical.Name);
                var expectedStamp = RelationalStampStore.StampForLexical(dialect, plan.Table, lexical);
                var matches = lexicalExists &&
                              stamps is not null &&
                              stamps.TryGetValue(slot, out var held) &&
                              string.Equals(held, expectedStamp, StringComparison.Ordinal);
                if (!matches)
                {
                    await ddl.CreateLexicalIndex(plan.Table, lexical, replace: lexicalExists, ct).ConfigureAwait(false);
                    await ddl.WriteStamp(plan.Table.Schema, slot, expectedStamp, ct).ConfigureAwait(false);
                }
            }
        }

        return await Validate(mapping, ddl, dialect, policy, ct).ConfigureAwait(false);
    }

    private static bool IsManagedIndex(RelationalIndexDefinition index) =>
        !index.Primary &&
        !(index.Ttl && !index.FallbackPlainIndex) &&
        (index.RewriteFree || !index.IsExpression) &&
        index.KeysSupported &&
        !index.DepthExceeded;

    /// <summary>
    /// Drift the framework can correct: a projected column, and only a projected column.
    ///
    /// <para>Corrective drift has already stopped the boot by the time this is reached, so what remains is the
    /// drift a store can serve around. Of that, a projection is the repairable case, because the store derives
    /// it and can derive it again.</para>
    /// </summary>
    private static IEnumerable<RelationalColumnDefinition> RepairableProjections(
        RelationalSchemaValidation validation) =>
        validation.Findings
            .Where(static finding => finding.Kind == RelationalSchemaFindingKind.Drift)
            .Select(finding => validation.Plan.Table.Columns.FirstOrDefault(column =>
                column.IsProjected && string.Equals(column.Name, finding.Subject, StringComparison.Ordinal)))
            .OfType<RelationalColumnDefinition>();

    /// <summary>
    /// A column the store does not hold.
    ///
    /// <para>A projected column exists so the planner can reach a mapped value directly; reads still resolve
    /// through the structured root without it. Relaxed matching therefore tolerates its absence, which is the
    /// one place MySQL's private validation was right to be lenient and the other three had no opinion.</para>
    /// </summary>
    private static RelationalSchemaFinding Absent(RelationalColumnDefinition column, RelationalSchemaPolicy policy) =>
        new(column.Name,
            RelationalSchemaFindingKind.Absent,
            $"Column {column.Name} is missing.",
            Corrective: policy.Matching == RelationalSchemaMatchingMode.Strict || !column.IsProjected);

    /// <summary>A column missing from a table Koan does not own (DATA-0183 S3): Koan never adds it, so it always stops.</summary>
    private static RelationalSchemaFinding ForeignAbsent(RelationalColumnDefinition column) =>
        new(column.Name,
            RelationalSchemaFindingKind.Absent,
            $"Column {column.Name} is missing from a table Koan does not own; Koan will not add it. Restore the column or re-bind.",
            Corrective: true) { Code = SchemaInvestigationCodes.ColumnMissing };

    /// <summary>The F11 text (DATA-0183 S1): a convention Entity on an existing table without Koan's document column.</summary>
    private static string ForeignTableDetail(
        MappingPlan mapping,
        RelationalTableDefinition table,
        RelationalSchemaPolicy policy,
        string root)
    {
        var entity = mapping.EntityType.Name;
        var label = string.Equals(table.Schema, ResolveSchema(policy), StringComparison.Ordinal)
            ? table.Name
            : $"{table.Schema}.{table.Name}";
        return $"Table {label} already exists without Koan's document column '{root}'. Koan will not add a column to it: " +
               "existing rows would load as empty entities. If this is a legacy table, declare " +
               $"[Storage(Layout = StorageLayout.Columns)] on {entity} or set Koan:Data:Sources:{mapping.Source}:Layout=Columns, " +
               $"then run {entity}.Schema.Investigate(). If an earlier Koan wrote it under another document column name, " +
               "declare an explicit map with .Object(\"<name>\").";
    }

    /// <summary>
    /// Whether drift on this column stops the mapping. Identity and the structured document cannot drift on any
    /// matching mode — one addresses rows and the other holds them — and Strict tolerates no drift at all.
    /// </summary>
    private static bool IsCorrective(RelationalColumnDefinition column, RelationalSchemaPolicy policy) =>
        policy.Matching == RelationalSchemaMatchingMode.Strict ||
        column.IsIdentity ||
        column.Shape == RelationalStorageShape.Structured;

    private static RelationalColumnDefinition CompileColumn(
        IGrouping<string, MappingBindingPlan> group,
        IReadOnlySet<string> identityIds)
    {
        var bindings = group.ToArray();
        var identity = bindings.All(binding => identityIds.Contains(binding.Id));
        var generated = bindings.All(static binding =>
            binding.Descriptor.Generation == MappingGeneration.Provider);
        var structured = bindings.Any(static binding =>
            binding.Shape == MappingValueShape.Object || binding.PhysicalPath.IsNested);
        return new RelationalColumnDefinition(
            group.Key,
            structured ? typeof(DataObject) : bindings[0].PhysicalType,
            Shape: structured ? RelationalStorageShape.Structured : RelationalStorageShape.Scalar,
            IsIdentity: identity,
            IsGenerated: generated);
    }

    /// <summary>
    /// Columns the store computes out of the structured root, so a filter or an order on a mapped value reaches
    /// a materialized column instead of reading the document.
    ///
    /// <para>Two adapters built these and two did not, from private copies of one predicate, and the framework
    /// could not see them at all. The decision is single — every scalar property that has no physical column of
    /// its own — and a store answers only whether it can hold one.</para>
    /// </summary>
    private static IEnumerable<RelationalColumnDefinition> CompileProjections(
        MappingPlan mapping,
        bool enableProjections,
        IReadOnlyList<RelationalColumnDefinition> physical,
        RelationalIndexPart[] managedParts)
    {
        if (!enableProjections) yield break;
        if (!mapping.Bindings.Any(static binding =>
                binding.Shape == MappingValueShape.Object && binding.LogicalPath.IsRoot)) yield break;

        var taken = physical.Select(static column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var binding in mapping.Bindings.Where(static binding =>
                     binding.Descriptor.Authority == MappingAuthority.Derived &&
                     binding.Shape == MappingValueShape.Scalar &&
                     binding.LogicalPath.Segments.Count == 1))
        {
            var member = global::Koan.Data.Core.Model.EntityDescriptor.TryFor(mapping.EntityType, out var descriptor)
                ? descriptor.Member(binding.LogicalPath.Leaf)
                : null;
            // Ruling Q1 (DATA-0183): the projected column takes the member's column name ([Column], else property
            // [StorageName]), the one Classification and Vector read. The projection still reads the document path.
            var column = member?.ColumnName ?? binding.LogicalPath.Leaf;
            if (!taken.Add(column)) continue;
            if (member is not null && (member.Flags & global::Koan.Data.Core.Model.EntityMemberFlags.Classified) != 0)
                continue;

            yield return new RelationalColumnDefinition(
                column,
                binding.PhysicalType,
                IsProjected: true,
                ProjectedFrom: binding.PhysicalPath);
        }

        foreach (var part in managedParts)
        {
            if (!part.Path.IsNested) continue;
            var name = part.Path.Segments[^1];
            if (!taken.Add(name)) continue;
            yield return new RelationalColumnDefinition(
                name,
                part.PhysicalType,
                IsProjected: true,
                ProjectedFrom: part.Path);
        }
    }

    private static IEnumerable<RelationalColumnDefinition> CompileShadowColumns(
        MappingPlan mapping,
        IReadOnlyList<RelationalColumnDefinition> physical,
        RelationalIndexPart[] scopeParts)
    {
        if (!mapping.Bindings.Any(static binding =>
                binding.Shape == MappingValueShape.Object && binding.LogicalPath.IsRoot)) yield break;

        var taken = physical.Select(static column => column.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var indexed = mapping.Indexes
            .Where(static index => !index.Primary)
            .SelectMany(static index => index.Bindings)
            .Where(static binding => binding.PhysicalPath.IsNested && binding.PhysicalPath.Segments.Count == 1)
            .Select(static binding => binding.PhysicalPath.Segments[0])
            .ToHashSet(StringComparer.Ordinal);

        foreach (var field in ManagedFieldRegistry.ForType(mapping.EntityType))
        {
            if (!taken.Add(field.StorageName)) continue;
            yield return new RelationalColumnDefinition(field.StorageName, typeof(string));
        }

        foreach (var part in scopeParts)
        {
            if (!part.Path.IsNested) continue;
            var name = part.Path.Segments[^1];
            if (!taken.Add(name)) continue;
            yield return new RelationalColumnDefinition(name, typeof(string));
        }

        foreach (var binding in mapping.Bindings.Where(static binding =>
                     binding.PhysicalPath.IsNested &&
                     binding.PhysicalPath.Segments.Count == 1 &&
                     binding.Shape == MappingValueShape.Scalar))
        {
            var name = binding.PhysicalPath.Segments[0];
            if (!taken.Add(name)) continue;
            yield return new RelationalColumnDefinition(
                name,
                binding.PhysicalType,
                IsIndexed: indexed.Contains(name));
        }
    }

    /// <summary>
    /// The managed fields that scope this entity's rows (DATA-0150), as index parts inside the document root, and the
    /// suffix a scoped index name carries. Empty when the host has no row-scoped segmentation for the entity, or the
    /// map has no document root to hold managed fields (an explicit map refuses managed fields before this).
    /// </summary>
    private (RelationalIndexPart[] Parts, string[] FieldNames) ScopeOf(MappingPlan mapping)
    {
        var fields = scope?.For(mapping.EntityType).Fields ?? ImmutableArray<DataScopeField>.Empty;
        var root = mapping.Bindings.FirstOrDefault(static binding =>
            binding.Shape == MappingValueShape.Object && binding.LogicalPath.IsRoot);
        if (fields.IsDefaultOrEmpty || root is null) return ([], []);
        return (
            fields.Select(field => new RelationalIndexPart(
                new PhysicalPath(root.PhysicalPath.Name, field.StorageName),
                field.ClrType,
                $"clr:{field.ClrType.AssemblyQualifiedName}")).ToArray(),
            fields.Select(static field => field.StorageName).ToArray());
    }

    /// <summary>
    /// After a scoped unique index is built, an existing database may still hold the global one an earlier version
    /// built for the same declaration. Koan never drops an index; it says the old one is redundant, that it still
    /// refuses a value another tenant holds until it is dropped, and how to drop it.
    /// </summary>
    private void ReportGlobal(
        RelationalTableDefinition table,
        RelationalIndexDefinition scoped,
        RelationalIndexDefinition global,
        RelationalTableShape? shape)
    {
        if (logger is null || shape is null) return;
        var existing = shape.Indexes.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, global.Name, StringComparison.OrdinalIgnoreCase) ||
            (global.UnpartitionedName is not null &&
             string.Equals(candidate.Name, global.UnpartitionedName, StringComparison.OrdinalIgnoreCase)));
        if (existing is null) return;
        logger.LogWarning(
            "{Table} keeps the global unique index {Index}, built by an earlier Koan before unique indexes became " +
            "unique per tenant. Koan built {Scoped} beside it and never drops an index. Until {Index} is dropped, a " +
            "value one tenant holds is still refused for every other tenant. Confirm {Scoped} exists, then drop the " +
            "old index: {Drop}",
            table.ToString(), existing.Name, scoped.Name, existing.Name, scoped.Name, existing.DropStatement);
    }

    private static string EncodingId(MappingBindingPlan binding) =>
        binding.Descriptor.Codec?.Id ?? $"clr:{binding.PhysicalType.AssemblyQualifiedName}";

    private static string ResolveSchema(RelationalSchemaPolicy policy) =>
        string.IsNullOrWhiteSpace(policy.DefaultSchema) ? "dbo" : policy.DefaultSchema;

    private void EnsureDdlAllowed(
        RelationalSchemaPolicy policy,
        IRelationalDialect dialect,
        RelationalTableDefinition table)
    {
        if (IsDdlAllowed(policy)) return;
        var reason = policy.TableOwnership == RelationalTableOwnership.Foreign
            ? ForeignDdlRefusal
            : policy.StorageLifecycle != StorageLifecycle.Managed
            ? $"StorageLifecycle={policy.StorageLifecycle} forbids shape mutation."
            : policy.Access != DataSourceAccess.ReadWrite
                ? $"Access={policy.Access} forbids shape mutation."
                : policy.Ddl != RelationalDdlPolicy.AutoCreate
                    ? $"DDL is disabled by policy '{policy.Ddl}'."
                    : Koan.Core.Nodes.ProvisioningGate.Refusal;
        throw new InvalidOperationException(
            $"Relational schema creation was rejected for {dialect.ProviderName}/{table}. {reason}");
    }

    private bool IsDdlAllowed(RelationalSchemaPolicy policy) =>
        policy.TableOwnership != RelationalTableOwnership.Foreign &&
        policy.StorageLifecycle == StorageLifecycle.Managed &&
        policy.Access == DataSourceAccess.ReadWrite &&
        policy.Ddl == RelationalDdlPolicy.AutoCreate &&
        Koan.Core.Nodes.ProvisioningGate.Allows(graph, policy.AllowProductionDdl);

    /// <summary>
    /// Compares at the single relational depth (Rel §3): column family via <see cref="IRelationalDialect.FamilyOf"/>,
    /// any store key collation requirement carried in <see cref="IRelationalDialect.StoreType"/>, nullability on key
    /// columns, store generation, and projection state/stamp.
    /// </summary>
    private static bool Matches(
        IRelationalDialect dialect,
        RelationalColumnDefinition expected,
        RelationalColumnState actual)
    {
        var expectedStoreType = dialect.StoreType(expected);
        var expectedFamily = dialect.FamilyOf(expectedStoreType);
        var actualFamily = actual.Family != RelationalColumnFamily.Unknown
            ? actual.Family
            : actual.NativeType is not null
                ? dialect.FamilyOf(actual.NativeType)
                : RelationalColumnFamily.Unknown;

        if (expectedFamily == RelationalColumnFamily.Unknown || actualFamily != expectedFamily)
            return false;

        if (expected.IsIdentity &&
            ExtractCollation(expectedStoreType) is { } expectedCollation &&
            ExtractCollation(actual.NativeType) is { } actualCollation &&
            !string.Equals(expectedCollation, actualCollation, StringComparison.OrdinalIgnoreCase))
            return false;

        if (expected.IsIdentity && actual.Nullable) return false;
        if (expected.IsGenerated && !actual.IsGenerated) return false;
        if (expected.IsProjected != actual.IsProjected) return false;

        if (expected.IsProjected &&
            (dialect is IRelationalJsonPaths { StampsProjections: true } || actual.ProjectionStamp is not null))
            return string.Equals(
                actual.ProjectionStamp,
                RelationalProjectionStamp.For(dialect, expected),
                StringComparison.Ordinal);

        return true;
    }

    private static string? ExtractCollation(string? storeType)
    {
        if (string.IsNullOrWhiteSpace(storeType)) return null;
        const string marker = " COLLATE ";
        var at = storeType.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var rest = storeType[(at + marker.Length)..].TrimStart();
        if (rest.Length == 0) return null;
        var end = rest.IndexOf(' ');
        return end < 0 ? rest : rest[..end];
    }

    private static string Describe(RelationalColumnDefinition column, IRelationalDialect dialect) =>
        $"{dialect.FamilyOf(dialect.StoreType(column))}/{column.Shape}/{column.ClrType.Name}/" +
        $"generated={column.IsGenerated}/projected={column.IsProjected}";
}
