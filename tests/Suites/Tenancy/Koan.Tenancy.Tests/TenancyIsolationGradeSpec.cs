using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Scope;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Scope;
using Koan.Tenancy.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tenancy.Tests;

/// <summary>
/// Proves <c>Koan:Tenancy:IsolationGrade</c> modes <see cref="IsolationGrade.Container"/> and
/// <see cref="IsolationGrade.Physical"/> end to end through real <c>AddKoan()</c> boots.
/// </summary>
public sealed class TenancyIsolationGradeSpec
{
    public sealed class GradeNote : Entity<GradeNote>
    {
        public string Title { get; set; } = "";
    }

    [Fact]
    public async Task Container_isolation_grade_isolates_tenants_into_distinct_tables_without_row_bleed()
    {
        await using var runtime = await TenancyRuntimeFixture.CreateAsync(extraSettings: new Dictionary<string, string?>
        {
            ["Koan:Tenancy:Posture"] = "Closed",
            ["Koan:Tenancy:IsolationGrade"] = nameof(IsolationGrade.Container)
        });
        runtime.ResetEntityCaches();

        var dataScope = runtime.Services.GetRequiredService<DataScopePlan>().For(typeof(GradeNote));
        dataScope.HasLogicalFields.Should().BeFalse();
        dataScope.ContainerDimensions.Select(d => d.Id).Should().Equal("tenant");

        var unscoped = async () => await new GradeNote { Title = "none" }.Save();
        await unscoped.Should().ThrowAsync<ScopeRequiredException>();

        using (Tenant.Use("acme"))
        {
            await new GradeNote { Id = "shared-id", Title = "acme-secret" }.Save();
        }

        using (Tenant.Use("globex"))
        {
            await new GradeNote { Id = "shared-id", Title = "globex-secret" }.Save();
        }

        using (Tenant.Use("acme"))
        {
            (await GradeNote.All()).Select(n => (n.Id, n.Title)).Should().Equal(("shared-id", "acme-secret"));
        }

        using (Tenant.Use("globex"))
        {
            (await GradeNote.All()).Select(n => (n.Id, n.Title)).Should().Equal(("shared-id", "globex-secret"));
        }

        var tables = TableNames(runtime.DatabasePath, "%GradeNote%");
        tables.Should().HaveCount(2);
        tables.Should().Contain(name => name.Contains("acme", StringComparison.OrdinalIgnoreCase));
        tables.Should().Contain(name => name.Contains("globex", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Physical_isolation_grade_routes_tenants_to_distinct_named_sources_and_fails_closed_for_unconfigured_tenant()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "Koan-Tenancy-Physical", Guid.CreateVersion7().ToString("n"));
        Directory.CreateDirectory(tempRoot);
        var acmeDb = Path.Combine(tempRoot, "acme.db");
        var globexDb = Path.Combine(tempRoot, "globex.db");

        try
        {
            await using var runtime = await TenancyRuntimeFixture.CreateAsync(extraSettings: new Dictionary<string, string?>
            {
                ["Koan:Tenancy:Posture"] = "Closed",
                ["Koan:Tenancy:IsolationGrade"] = nameof(IsolationGrade.Physical),
                ["Koan:Data:Sources:acme:Adapter"] = "sqlite",
                ["Koan:Data:Sources:acme:ConnectionString"] = $"Data Source={acmeDb}",
                ["Koan:Data:Sources:globex:Adapter"] = "sqlite",
                ["Koan:Data:Sources:globex:ConnectionString"] = $"Data Source={globexDb}"
            });
            runtime.ResetEntityCaches();

            var dataScope = runtime.Services.GetRequiredService<DataScopePlan>().For(typeof(GradeNote));
            dataScope.HasLogicalFields.Should().BeFalse();
            dataScope.PhysicalDimensions.Select(d => d.Id).Should().Equal("tenant");

            var unscoped = async () => await new GradeNote { Title = "none" }.Save();
            await unscoped.Should().ThrowAsync<ScopeRequiredException>();

            using (Tenant.Use("acme"))
            {
                await new GradeNote { Id = "shared-id", Title = "acme-physical" }.Save();
            }

            using (Tenant.Use("globex"))
            {
                await new GradeNote { Id = "shared-id", Title = "globex-physical" }.Save();
            }

            using (Tenant.Use("acme"))
            {
                (await GradeNote.All()).Select(n => (n.Id, n.Title)).Should().Equal(("shared-id", "acme-physical"));
            }

            using (Tenant.Use("globex"))
            {
                (await GradeNote.All()).Select(n => (n.Id, n.Title)).Should().Equal(("shared-id", "globex-physical"));
            }

            File.Exists(acmeDb).Should().BeTrue();
            File.Exists(globexDb).Should().BeTrue();
            TableNames(acmeDb, "%GradeNote%").Should().NotBeEmpty();
            TableNames(globexDb, "%GradeNote%").Should().NotBeEmpty();
            TableNames(runtime.DatabasePath, "%GradeNote%").Should().BeEmpty();

            using (Tenant.Use("unconfigured"))
            {
                var missingSource = async () => await new GradeNote { Title = "nope" }.Save();
                await missingSource.Should().ThrowAsync<InvalidOperationException>()
                    .WithMessage("*unconfigured*");
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // best effort cleanup
            }
        }
    }

    private static IReadOnlyList<string> TableNames(string dbPath, string like)
    {
        if (!File.Exists(dbPath))
        {
            return [];
        }

        using var connection = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE @like ORDER BY name";
        command.Parameters.AddWithValue("@like", like);

        var names = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
}
