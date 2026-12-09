using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Stores;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Relational.Orchestration;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Relational.TestKit;

/// <summary>
/// Sample native error codes or SQLSTATE / error-type tokens that each relational adapter's
/// <see cref="FailureMap"/> must classify (Rel §3 Failure map, §9).
/// </summary>
public sealed record RelationalFailureSamples(
    IReadOnlyList<string> PrimaryKeyCodes,
    IReadOnlyList<string> UniqueCodes,
    IReadOnlyList<string> TransientCodes);

/// <summary>
/// Relational family's single conformance class (ARCH-0151, Rel §9). Derives Data's
/// <see cref="DataAdapterConformance{TFixture}"/> and pins the relational mandates and capability specs:
/// <see cref="SchemaValidation_validates_column_family_nullability_and_key_membership"/>,
/// <see cref="IndexDrift_replaces_drifted_index_when_gate_allows_and_degrades_when_closed"/>,
/// <see cref="RelationalFailureClassification_classifies_pk_unique_and_transient_codes"/>,
/// <see cref="Connector_assembly_holds_no_dml_text_outside_dialect"/>,
/// <see cref="HeldTransaction_commits_rolls_back_or_fails_closed"/>, and
/// <see cref="LexicalSearch_indexes_ranks_and_updates_when_claimed"/>.
/// </summary>
public abstract partial class RelationalConformance<TFixture>(TFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<TFixture>(fixture, output)
    where TFixture : KoanContainerFixture
{
    private static readonly Regex DmlStatementPattern = new(
        @"""[^""\r\n]*\b(?:INSERT\s+(?:OR\s+\w+\s+)?INTO|UPDATE\s+OR\s+INSERT\s+INTO|DELETE\s+FROM|MERGE\s+INTO|REPLACE\s+INTO)\b|\b(?:INSERT\s+(?:OR\s+\w+\s+)?INTO|UPDATE\s+OR\s+INSERT\s+INTO|DELETE\s+FROM|MERGE\s+INTO|REPLACE\s+INTO)\b|\bUPDATE\s+[^;\r\n""']+\bSET\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Repository-relative source directories belonging to this relational connector.</summary>
    protected abstract IReadOnlyList<string> ConnectorSourcePaths { get; }

    /// <summary>Representative native primary-key, unique-key, and transient error codes for this engine.</summary>
    protected abstract RelationalFailureSamples FailureSamples { get; }

    private async Task<IntegrationHost> BootEnvironment(string environment, Action<KoanApplicationBuilder> declare)
    {
        var settings = new Dictionary<string, string?>(Fixture.SettingsForBoot(), StringComparer.Ordinal)
        {
            ["Koan:Environment"] = environment
        };
        const string defaultPrefix = "Koan:Data:Sources:Default:";
        foreach (var kv in settings.ToArray())
        {
            if (kv.Key.StartsWith(defaultPrefix, StringComparison.Ordinal))
                settings["Koan:Data:Sources:rel-drift:" + kv.Key[defaultPrefix.Length..]] = kv.Value;
        }
        if (string.Equals(environment, "Production", StringComparison.OrdinalIgnoreCase))
        {
            // Embedded relational stores (SQLite, DuckDB) default to AutoCreate even in Production unless DdlPolicy
            // closes the gate explicitly; closing it via both provider keys and the source key keeps every store's
            // gate closed here while allowing read-only schema validation.
            settings["Koan:Data:Sources:Default:DdlPolicy"] = nameof(RelationalDdlPolicy.Validate);
            settings["Koan:Data:Sources:rel-drift:DdlPolicy"] = nameof(RelationalDdlPolicy.Validate);
            settings["Koan:Data:Sqlite:DdlPolicy"] = nameof(RelationalDdlPolicy.Validate);
            settings["Koan:Data:DuckDb:DdlPolicy"] = nameof(RelationalDdlPolicy.Validate);
        }
        return await KoanIntegrationHost.Configure()
            .WithEnvironment(environment)
            .WithSettings(settings)
            .ConfigureServices(services => services.AddKoan(declare))
            .Start(TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
    }

    // ==================== Relational mandate specs (Rel §3, §9) ====================

    [Fact]
    public async Task SchemaValidation_validates_column_family_nullability_and_key_membership()
    {
        RequireBackingStore();
        var ct = TestContext.Current.CancellationToken;
        var table = $"KSCH_{Guid.CreateVersion7():N}"[..16];

        // Host 1: clean initial table + SchemaValidate must report Healthy with zero unverified column findings.
        await using (var host1 = await BootEnvironment("Test", koan => koan.Data.Source("Default").Map<RelationalSchemaProbeV1>(m => m
            .Container(table)
            .Key(static x => x.Id).Name("Id")
            .Property(static x => x.Val).Name("Val"))))
        using (host1.Enter())
        {
            await new RelationalSchemaProbeV1 { Id = "s1", Val = "hello" }.Save(ct);
            var report = await host1.Services.GetRequiredService<IDataService>()
                .Execute<RelationalSchemaProbeV1, string, IReadOnlyDictionary<string, object?>>(
                    new Instruction(RelationalInstructions.SchemaValidate), ct);

            report["TableExists"].Should().Be(true);
            report["State"].Should().Be("Healthy");
            var findings = (string[])report["Findings"]!;
            findings.Should().NotContain(static f => f.Contains("cannot describe its definition", StringComparison.OrdinalIgnoreCase));
        }

        // Host 2: Val changed from string -> long on the same table must detect type/family drift.
        await using (var host2 = await BootEnvironment("Test", koan => koan.Data.Source("Default").Map<RelationalSchemaProbeV2>(m => m
            .Container(table)
            .Key(static x => x.Id).Name("Id")
            .Property(static x => x.Val).Name("Val"))))
        using (host2.Enter())
        {
            var data = host2.Services.GetRequiredService<IDataService>();
            try
            {
                var report = await data.Execute<RelationalSchemaProbeV2, string, IReadOnlyDictionary<string, object?>>(
                    new Instruction(RelationalInstructions.SchemaValidate), ct);
                var findings = (string[])report["Findings"]!;
                findings.Should().NotContain(static f => f.Contains("cannot describe its definition", StringComparison.OrdinalIgnoreCase));
                report["State"].Should().NotBe("Healthy", "column Val drifted from string to long and must not validate clean");
                findings.Should().Contain(static f => f.Contains("Val", StringComparison.OrdinalIgnoreCase));
            }
            catch (SchemaMismatchException mismatch)
            {
                mismatch.Findings.Should().Contain(static f =>
                    string.Equals(f.Subject, "Val", StringComparison.OrdinalIgnoreCase) ||
                    f.Detail.Contains("Val", StringComparison.OrdinalIgnoreCase));
            }
        }

        // Host 3: Key swapped to Val instead of Id must fail closed with PrimaryKey drift.
        await using (var host3 = await BootEnvironment("Test", koan => koan.Data.Source("Default").Map<RelationalSchemaProbeV3>(m => m
            .Container(table)
            .Key(static x => x.Val).Name("Val")
            .Property(static x => x.Id).Name("Id"))))
        using (host3.Enter())
        {
            Func<Task> saveSwappedKey = () => new RelationalSchemaProbeV3 { Id = "s3", Val = "v3" }.Save(ct);
            var mismatch = (await saveSwappedKey.Should().ThrowAsync<SchemaMismatchException>()).Which;
            mismatch.Findings.Should().Contain(static f =>
                string.Equals(f.Subject, "PrimaryKey", StringComparison.OrdinalIgnoreCase) ||
                f.Detail.Contains("Primary key", StringComparison.OrdinalIgnoreCase));
        }

        // Host 4: Identity column type changed from string -> long must fail closed on Id drift.
        await using (var host4 = await BootEnvironment("Test", koan => koan.Data.Source("Default").Map<RelationalSchemaProbeV4>(m => m
            .Container(table)
            .Key(static x => x.Id).Name("Id")
            .Property(static x => x.Val).Name("Val"))))
        using (host4.Enter())
        {
            Func<Task> saveLongKey = () => new RelationalSchemaProbeV4 { Id = 42, Val = "v4" }.Save(ct);
            var mismatch = (await saveLongKey.Should().ThrowAsync<SchemaMismatchException>()).Which;
            mismatch.Findings.Should().Contain(static f =>
                string.Equals(f.Subject, "Id", StringComparison.OrdinalIgnoreCase) ||
                f.Detail.Contains("Id", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task IndexDrift_replaces_drifted_index_when_gate_allows_and_degrades_when_closed()
    {
        RequireBackingStore();
        var ct = TestContext.Current.CancellationToken;
        var table = $"KDRF_{Guid.CreateVersion7():N}"[..16];

        // Host 1 (Test, gate open): create table + non-unique [Index] on Code.
        await using (var host1 = await BootEnvironment("Test", koan => koan.Data.Source("rel-drift").Map<RelationalIndexDriftV1>(m => m
            .Container(table)
            .Key(static x => x.Id).Name("Id")
            .Property(static x => x.Code).Name("Code")
            .Property(static x => x.Rank).Name("Rank"))))
        using (host1.Enter())
        {
            await new RelationalIndexDriftV1 { Id = "d1", Code = 42, Rank = 1 }.Save(ct);
        }

        // Host 2a (Production, gate closed): non-required drifted unique index degrades without throwing or healing.
        await using (var host2a = await BootEnvironment("Production", koan => koan.Data.Source("rel-drift").Map<RelationalIndexDriftV2>(m => m
            .Container(table)
            .Key(static x => x.Id).Name("Id")
            .Property(static x => x.Code).Name("Code")
            .Property(static x => x.Rank).Name("Rank"))))
        using (host2a.Enter())
        {
            var report = await host2a.Services.GetRequiredService<IDataService>()
                .Execute<RelationalIndexDriftV2, string, IReadOnlyDictionary<string, object?>>(
                    new Instruction(RelationalInstructions.SchemaValidate), ct);
            report["State"].Should().Be("Degraded",
                "a non-required index that drifted while the DDL gate is closed must degrade readiness rather than report Healthy");
        }

        // Host 2b (Production, gate closed): Required drifted index fails closed.
        await using (var host2b = await BootEnvironment("Production", koan => koan.Data.Source("rel-drift").Map<RelationalIndexDriftV2Required>(m => m
            .Container(table)
            .Key(static x => x.Id).Name("Id")
            .Property(static x => x.Code).Name("Code")
            .Property(static x => x.Rank).Name("Rank"))))
        using (host2b.Enter())
        {
            Func<Task> act = () => new RelationalIndexDriftV2Required { Id = "d2r", Code = 77, Rank = 1 }.Save(ct);
            await act.Should().ThrowAsync<SchemaMismatchException>();
        }

        // Host 3 (Test, gate open): drop + recreate drifted index in one step, then prove uniqueness is enforced.
        await using (var host3 = await BootEnvironment("Test", koan => koan.Data.Source("rel-drift").Map<RelationalIndexDriftV2>(m => m
            .Container(table)
            .Key(static x => x.Id).Name("Id")
            .Property(static x => x.Code).Name("Code")
            .Property(static x => x.Rank).Name("Rank"))))
        using (host3.Enter())
        {
            await new RelationalIndexDriftV2 { Id = "d2", Code = 99, Rank = 2 }.Save(ct);
            var report = await host3.Services.GetRequiredService<IDataService>()
                .Execute<RelationalIndexDriftV2, string, IReadOnlyDictionary<string, object?>>(
                    new Instruction(RelationalInstructions.SchemaValidate), ct);
            report["State"].Should().Be("Healthy");

            Func<Task> dupUnique = () => new RelationalIndexDriftV2 { Id = "d3", Code = 42, Rank = 3 }.Save(ct);
            await dupUnique.Should().ThrowAsync<UniqueValueConflictException>();
        }
    }

    [Fact]
    public async Task RelationalFailureClassification_classifies_pk_unique_and_transient_codes()
    {
        RequireBackingStore();
        var ct = TestContext.Current.CancellationToken;
        var table = $"KFLR_{Guid.CreateVersion7():N}"[..16];

        await using var host = await BootEnvironment("Test", koan => koan.Data.Source("Default").Map<RelationalFailureProbe>(m => m
            .Container(table)
            .Key(static x => x.Id).Name("Id")
            .Property(static x => x.Code).Name("Code")
            .Property(static x => x.Title).Name("Title")));
        using var scope = host.Enter();

        // Live PK duplicate via InsertOnly + live unique index violation.
        await new RelationalFailureProbe { Id = "pk-1", Code = 10, Title = "first" }.Save(ct);
        var pkDup = await Data<RelationalFailureProbe, string>.Insert(
            new RelationalFailureProbe { Id = "pk-1", Code = 20, Title = "dup" }, ct: ct);
        pkDup.Outcome.Should().Be(MutationOutcome.Conflict);
        pkDup.CommitOutcome.Should().Be(DataCommitOutcome.NotCommitted);

        Func<Task> uniqueDup = () => new RelationalFailureProbe { Id = "pk-2", Code = 10, Title = "dup-code" }.Save(ct);
        var uniqueConflict = (await uniqueDup.Should().ThrowAsync<UniqueValueConflictException>()).Which;
        uniqueConflict.Failure.Kind.Should().Be(AdapterFailureKind.Conflict);
        uniqueConflict.Failure.DataKind.Should().Be(DataFailureKind.UniqueConflict);
        uniqueConflict.Failure.CommitOutcome.Should().Be(DataCommitOutcome.NotCommitted);
        uniqueConflict.Failure.Retry.Should().Be(DataRetryDisposition.Never);

        // Code-only FailureMap verification for PK, unique, and transient codes.
        var node = ResolveNode(host.Services.GetRequiredService<AdapterGraph>());
        var provider = node?.Id.Split(':', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1);
        var storeFactory = provider is null
            ? null
            : host.Services.GetServices<IDataStoreFactory>()
                .FirstOrDefault(f => string.Equals(f.Provider, provider, StringComparison.OrdinalIgnoreCase));
        var map = storeFactory?.Profile.Failures;
        map.Should().NotBeNull("every relational provider must declare a core FailureMap on StoreProfile (Rel §3, §9)");

        foreach (var code in FailureSamples.PrimaryKeyCodes)
        {
            var meaning = map!.Classify(code);
            meaning.Kind.Should().Be(AdapterFailureKind.Conflict, $"primary-key code '{code}' must classify as Conflict");
            meaning.FamilyKind.Should().Be(DataFailureKind.UniqueConflict, $"primary-key code '{code}' must map to DataFailureKind.UniqueConflict");
        }

        foreach (var code in FailureSamples.UniqueCodes)
        {
            var meaning = map!.Classify(code);
            meaning.Kind.Should().Be(AdapterFailureKind.Conflict, $"unique code '{code}' must classify as Conflict");
            meaning.FamilyKind.Should().Be(DataFailureKind.UniqueConflict, $"unique code '{code}' must map to DataFailureKind.UniqueConflict");
        }

        foreach (var code in FailureSamples.TransientCodes)
        {
            var meaning = map!.Classify(code);
            meaning.Kind.Should().Be(AdapterFailureKind.Transient, $"transient/deadlock code '{code}' must classify as Transient");
        }
    }

    [Fact]
    public void Connector_assembly_holds_no_dml_text_outside_dialect()
    {
        var root = FindRepositoryRoot();
        ConnectorSourcePaths.Should().NotBeEmpty();

        var violations = new List<string>();
        foreach (var relativeDir in ConnectorSourcePaths)
        {
            var fullDir = Path.Combine(root, relativeDir.Replace('/', Path.DirectorySeparatorChar));
            Directory.Exists(fullDir).Should().BeTrue($"connector source path '{relativeDir}' must exist");

            foreach (var file in Directory.EnumerateFiles(fullDir, "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                    rel.Contains("/obj/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var fileName = Path.GetFileName(file);
                if (IsAllowedDmlFile(fileName)) continue;

                var inBlockComment = false;
                var lineNo = 0;
                foreach (var rawLine in File.ReadLines(file))
                {
                    lineNo++;
                    var line = rawLine.TrimStart();
                    if (inBlockComment)
                    {
                        if (line.Contains("*/", StringComparison.Ordinal)) inBlockComment = false;
                        continue;
                    }
                    if (line.StartsWith("/*", StringComparison.Ordinal))
                    {
                        if (!line.Contains("*/", StringComparison.Ordinal)) inBlockComment = true;
                        continue;
                    }
                    if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("*", StringComparison.Ordinal))
                        continue;

                    if (DmlStatementPattern.IsMatch(line))
                    {
                        violations.Add($"{rel}:{lineNo} -> {line}");
                    }
                }
            }
        }

        if (violations.Count > 0)
        {
            var report = new StringBuilder();
            report.AppendLine("DML text found outside connector dialect files (Rel §3 Statements, §9):");
            foreach (var v in violations) report.AppendLine($"  {v}");
            Assert.Fail(report.ToString());
        }
    }

    // ==================== Relational capability specs (Rel §4, §9) ====================

    [Fact]
    public async Task HeldTransaction_commits_rolls_back_or_fails_closed()
    {
        RequireBackingStore();
        var ct = TestContext.Current.CancellationToken;
        var host = await SharedHost();
        using var hostScope = host.Enter();
        using var lease = Lease(NewPartition("rel-hold"));

        var caps = ResolveCapabilities<ConformancePartitionDoc, string>(host.Services);
        await new ConformancePartitionDoc { Id = "seed", Title = "seed" }.Save(ct);

        if (caps.HeldTransaction)
        {
            using (await EntityContext.Hold("rel-conf-abort", ct))
            {
                await new ConformancePartitionDoc { Id = "aborted", Title = "nope" }.Save(ct);
                (await ConformancePartitionDoc.Get("aborted", ct)).Should().NotBeNull();
            }

            (await ConformancePartitionDoc.Get("aborted", ct)).Should().BeNull(
                "disposing a held transaction without EntityContext.Commit must roll back");

            using (await EntityContext.Hold("rel-conf-commit", ct))
            {
                await new ConformancePartitionDoc { Id = "committed", Title = "yes" }.Save(ct);
                await EntityContext.Commit(ct);
            }

            (await ConformancePartitionDoc.Get("committed", ct))?.Title.Should().Be("yes");
        }
        else
        {
            Func<Task> act = async () =>
            {
                using var _ = await EntityContext.Hold("rel-conf-unsupported", ct);
            };
            await act.Should().ThrowAsync<NotSupportedException>();
        }
    }

    [Fact]
    public async Task LexicalSearch_indexes_ranks_and_updates_when_claimed()
    {
        RequireBackingStore();
        var ct = TestContext.Current.CancellationToken;
        var host = await SharedHost();
        using var hostScope = host.Enter();
        using var lease = Lease(NewPartition("rel-lexical"));

        var caps = ResolveCapabilities<RelationalLexicalProbe, string>(host.Services);
        if (caps.Lexical)
        {
            var both = await new RelationalLexicalProbe
            {
                Title = "alpha beta",
                Body = "notes covering both terms",
                Author = "zelda"
            }.Save(ct);
            var one = await new RelationalLexicalProbe
            {
                Title = "alpha",
                Body = "notes covering a single term",
                Author = "zelda"
            }.Save(ct);
            var other = await new RelationalLexicalProbe
            {
                Title = "gamma",
                Body = "completely unrelated note",
                Author = "zelda"
            }.Save(ct);

            var ranked = await RelationalLexicalProbe.Search("alpha beta", 10, ct);
            ranked.Select(static x => x.Id).Should().Equal(both.Id, one.Id);
            (await RelationalLexicalProbe.Search("zelda", 10, ct)).Should().BeEmpty(
                "Author is not marked [Searchable] and must stay outside the lexical index");

            one.Title = "delta";
            await one.Save(ct);
            await other.Remove(ct);

            (await RelationalLexicalProbe.Search("delta", 10, ct)).Select(static x => x.Id).Should().Equal(one.Id);
            (await RelationalLexicalProbe.Search("gamma", 10, ct)).Should().BeEmpty();
        }
        else
        {
            Func<Task> act = () => RelationalLexicalProbe.SearchIndex.Status(ct);
            await act.Should().ThrowAsync<NotSupportedException>();
        }
    }

    private static bool IsAllowedDmlFile(string fileName) =>
        fileName.Contains("Dialect", StringComparison.OrdinalIgnoreCase) ||
        fileName.Contains("FullText", StringComparison.OrdinalIgnoreCase) ||
        fileName.Contains("Lexical", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(fileName, "DuckDbAnalyticsProjectionSink.cs", StringComparison.OrdinalIgnoreCase);

    private static string FindRepositoryRoot([CallerFilePath] string sourceFile = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(sourceFile)!, Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Koan.sln"))) return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not locate the Koan repository root.");
    }
}

// File-local and routed to a non-default source so TablesAtBoot never auto-provisions them into the shared test database before IndexDrift maps them.
[DataSource("rel-drift")]
file sealed class RelationalIndexDriftV1 : Entity
{
    [Index(Name = "IX_RelDrift_Code")]
    public int Code { get; set; }

    public int Rank { get; set; }
}

[DataSource("rel-drift")]
file sealed class RelationalIndexDriftV2 : Entity
{
    [Index(Name = "IX_RelDrift_Code", Unique = true)]
    public int Code { get; set; }

    public int Rank { get; set; }
}

[DataSource("rel-drift")]
file sealed class RelationalIndexDriftV2Required : Entity
{
    [Index(Name = "IX_RelDrift_Code", Unique = true, Required = true)]
    public int Code { get; set; }

    public int Rank { get; set; }
}
