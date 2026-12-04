using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Testing.Integration;
using Koan.Data.Core.Polymorphism;

namespace Koan.Data.Connector.Json.Tests.Specs.Persistence;

public sealed class JsonCanonicalFileSpec
{
    [Fact]
    public async Task Existing_aggregate_file_remains_readable_by_the_primitive_layout()
    {
        var root = Path.Combine(Path.GetTempPath(), $"koan-json-old-file-{Guid.CreateVersion7():N}");
        try
        {
            Directory.CreateDirectory(root);
            var oldRecord = EntityJsonSerialization.SerializeDocumentObject(new AliasProbe { Id = "legacy", Value = "kept" });
            await File.WriteAllTextAsync(Path.Combine(root, "AliasProbe.json"), "[" + oldRecord.ToJsonString() + "]");
            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
                    ["Koan:Data:Sources:Default:Adapter"] = "json",
                    ["Koan:Data:Json:DirectoryPath"] = root
                })
                .ConfigureServices(static services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);
            AppHost.Current = host.Services;
            (await AliasProbe.Get("legacy")).Should().BeEquivalentTo(new AliasProbe { Id = "legacy", Value = "kept" });
        }
        finally
        {
            AppHost.Current = null;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Directory_symlink_source_aliases_share_the_same_physical_file_boundary()
    {
        var root = Path.Combine(Path.GetTempPath(), $"koan-json-link-target-{Guid.CreateVersion7():N}");
        var alias = Path.Combine(Path.GetTempPath(), $"koan-json-link-{Guid.CreateVersion7():N}");
        var linkCreated = false;
        Directory.CreateDirectory(root);
        try
        {
            try { Directory.CreateSymbolicLink(alias, root); linkCreated = true; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                alias = Path.Combine(root, "."); // Exercise the same physical-address exclusion with a lexical alias.
            }

            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
                    ["Koan:Data:Sources:AliasA:Adapter"] = "json",
                    ["Koan:Data:Sources:AliasA:json:DirectoryPath"] = root,
                    ["Koan:Data:Sources:AliasB:Adapter"] = "json",
                    ["Koan:Data:Sources:AliasB:json:DirectoryPath"] = alias
                })
                .ConfigureServices(static services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);
            AppHost.Current = host.Services;

            await Task.WhenAll(Enumerable.Range(0, 24).Select(async index =>
            {
                using (EntityContext.Source(index % 2 == 0 ? "AliasA" : "AliasB"))
                    await new AliasProbe { Id = $"link-{index:D2}", Value = "shared" }.Save();
            }));

            using (EntityContext.Source("AliasA")) (await AliasProbe.All()).Should().HaveCount(24);
            using (EntityContext.Source("AliasB")) (await AliasProbe.All()).Should().HaveCount(24);
        }
        finally
        {
            AppHost.Current = null;
            if (linkCreated && Directory.Exists(alias)) Directory.Delete(alias);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Independent_hosts_in_one_process_share_the_physical_file_snapshot_and_write_gate()
    {
        var root = Path.Combine(Path.GetTempPath(), $"koan-json-host-alias-{Guid.CreateVersion7():N}");
        try
        {
            await using var first = await JsonHost(root);
            await using var second = await JsonHost(root);
            using (AppHost.PushScope(first.Services))
                await new AliasProbe { Id = "seed", Value = "visible" }.Save();
            using (AppHost.PushScope(second.Services))
                (await AliasProbe.Get("seed"))!.Value.Should().Be("visible");

            await Task.WhenAll(Enumerable.Range(0, 24).Select(async index =>
            {
                var services = index % 2 == 0 ? first.Services : second.Services;
                using var hostScope = AppHost.PushScope(services);
                await new AliasProbe { Id = $"host-{index:D2}", Value = "shared" }.Save();
            }));

            using (AppHost.PushScope(first.Services)) (await AliasProbe.All()).Should().HaveCount(25);
            using (AppHost.PushScope(second.Services)) (await AliasProbe.All()).Should().HaveCount(25);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static Task<IntegrationHost> JsonHost(string root) => KoanIntegrationHost.Configure()
        .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
            ["Koan:Data:Sources:Default:Adapter"] = "json",
            ["Koan:Data:Json:DirectoryPath"] = root
        })
        .ConfigureServices(static services => services.AddKoan())
        .Start(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Source_aliases_for_one_canonical_file_share_one_live_snapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"koan-json-alias-{Guid.CreateVersion7():N}");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
                    ["Koan:Data:Sources:Default:Adapter"] = "json",
                    ["Koan:Data:Json:DirectoryPath"] = root,
                    ["Koan:Data:Sources:AliasA:Adapter"] = "json",
                    ["Koan:Data:Sources:AliasA:json:DirectoryPath"] = root,
                    ["Koan:Data:Sources:AliasB:Adapter"] = "json",
                    ["Koan:Data:Sources:AliasB:json:DirectoryPath"] = Path.Combine(root, ".")
                })
                .ConfigureServices(static services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);
            AppHost.Current = host.Services;

            using (EntityContext.Source("AliasA"))
                await new AliasProbe { Id = "a", Value = "first" }.Save();
            using (EntityContext.Source("AliasB"))
                await new AliasProbe { Id = "b", Value = "second" }.Save();

            using (EntityContext.Source("AliasA"))
                (await AliasProbe.All()).Select(static item => item.Id).Should().Equal("a", "b");

            await Task.WhenAll(Enumerable.Range(0, 20).Select(async index =>
            {
                using (EntityContext.Source(index % 2 == 0 ? "AliasA" : "AliasB"))
                    await new AliasProbe { Id = $"parallel-{index:D2}", Value = "coordinated" }.Save();
            }));

            using (EntityContext.Source("AliasB"))
                (await AliasProbe.All()).Should().HaveCount(22);
        }
        finally
        {
            AppHost.Current = null;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Host_file_admission_accepts_exactly_1024_canonical_files()
    {
        var root = Path.Combine(Path.GetTempPath(), $"koan-json-bound-{Guid.CreateVersion7():N}");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
                    ["Koan:Data:Sources:Default:Adapter"] = "json",
                    ["Koan:Data:Json:DirectoryPath"] = root
                })
                .ConfigureServices(static services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);
            AppHost.Current = host.Services;

            for (var index = 0; index < 1024; index++)
            {
                using (EntityContext.Partition($"partition-{index:D4}"))
                    (await AliasProbe.All()).Should().BeEmpty();
            }

            Func<Task> overflow = async () =>
            {
                using (EntityContext.Partition("partition-overflow"))
                    await AliasProbe.All();
            };
            await overflow.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("*host bound of 1024 canonical entity files*");
        }
        finally
        {
            AppHost.Current = null;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private sealed class AliasProbe : Entity
    {
        public string Value { get; set; } = "";
    }
}
