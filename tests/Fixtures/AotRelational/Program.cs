using System.Diagnostics.CodeAnalysis;
using Koan.Core;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.Extensions.DependencyInjection;

namespace AotRelational;

/// <summary>
/// One write and one read through the ordinary <c>Entity&lt;T&gt;</c> surface, against whichever
/// relational connector was referenced at build time, then the value-key floor (<see cref="ValueKeyFloor"/>): Guid-keyed
/// Entities through relationships, TTL, soft delete, the data-axis pre-flight and the HTTP surface. The point of the
/// sample is that this file does not change between SQLite and a server — only the connector reference and the
/// connection string do.
/// </summary>
internal static class Program
{
    // Reflection-based JSON/relational materialization and MVC controller discovery reach these types late-bound, so ILC
    // must be told to keep them (nativeaot-howto.md §2); NativeAotRoots.xml keeps them as well.
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Note))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(LegacyItem))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(AotProject))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(AotTask))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(AotComment))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(AotSession))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(AotReceipt))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(AotProjectsController))]
    internal static async Task<int> Main()
    {
        // A NativeAOT binary turns an unhandled exception into a fail-fast, which Windows reports as
        // a stack-buffer overrun dialog and which blocks an unattended run. Report it instead.
        try
        {
            _ = AotJsonContext.Default.AotProject;
            _ = AotJsonContext.Default.AotReceipt;
            return await Probe();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL: {ex.GetType().FullName}: {ex.Message}");
            Console.Error.WriteLine(ex.ToString());
            return 1;
        }
    }

    /// <summary>Whether this build references the SQLite floor. Every relational connector runs the one RelationalStore, so the
    /// adapter type name cannot tell them apart; the connector the project referenced (AotRelational.csproj) is the fact.</summary>
    internal static bool IsSqlite(string adapter) =>
#if KOAN_AOT_SQLITE
        true;
#else
        false;
#endif

    private static async Task<int> Probe()
    {
        // The canonical web grammar, with a server that listens on nothing: the host builds its whole request pipeline
        // at start and the floor answers its HTTP probe in process, so no socket or port is involved.
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddKoan();
        builder.Services.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(options =>
        {
            options.JsonSerializerOptions.TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.Combine(
                AotJsonContext.Default,
                options.JsonSerializerOptions.TypeInfoResolver);
        });
        builder.Services.AddSingleton<IServer, InProcessOnlyServer>();
        await using var app = builder.Build();
        await app.StartAsync();
        try
        {
            return await Exercise(app.Services);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static async Task<int> Exercise(IServiceProvider services)
    {
        // Name the adapter that actually took the call, so a silent fallback cannot pass as a proof.
        var adapter = services
            .GetRequiredService<IDataService>()
            .GetScopeDiagnostics<Note, string>()
            .AdapterName;
        Console.WriteLine($"adapter={adapter}");

        var marker = $"aot-probe-{Guid.NewGuid():N}";
        var written = new Note { Title = marker, Stamp = DateTimeOffset.UtcNow };
        await written.Save();
        Console.WriteLine($"wrote id={written.Id} title={written.Title}");

        var read = await Note.Get(written.Id);
        if (read is null)
        {
            Console.Error.WriteLine("FAIL: the row written a moment ago read back as nothing.");
            return 1;
        }

        if (!string.Equals(read.Title, marker, StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"FAIL: read back title={read.Title}, expected {marker}.");
            return 1;
        }

        Console.WriteLine($"read  id={read.Id} title={read.Title} stamp={read.Stamp:O}");

        if (IsSqlite(adapter))
        {
            await services.GetRequiredService<IDataService>()
                .Direct()
                .Effect(DataOperationEffect.SchemaOrAdmin)
                .Execute(
                    """
                    CREATE TABLE IF NOT EXISTS "aot_legacy_items" (
                        "id" INTEGER PRIMARY KEY AUTOINCREMENT,
                        "label" TEXT NOT NULL,
                        "tier" INTEGER NOT NULL,
                        "created_utc" TEXT NOT NULL
                    )
                    """);

            var legacy = new LegacyItem
            {
                Label = marker,
                Tier = LegacyTier.Priority,
                CreatedUtc = DateTime.UtcNow
            };
            await legacy.Save();
            if (legacy.Id <= 0)
            {
                Console.Error.WriteLine($"FAIL: expected a generated SQLite rowid > 0, got {legacy.Id}.");
                return 1;
            }

            var loaded = await LegacyItem.Get(legacy.Id);
            if (loaded is null ||
                !string.Equals(loaded.Label, marker, StringComparison.Ordinal) ||
                loaded.Tier != LegacyTier.Priority)
            {
                Console.Error.WriteLine("FAIL: the Columns-layout row did not round-trip.");
                return 1;
            }

            var matched = await LegacyItem.Where(item => item.Label == marker && item.Tier == LegacyTier.Priority);
            if (matched.Count != 1 || matched[0].Id != legacy.Id)
            {
                Console.Error.WriteLine($"FAIL: expected 1 Columns-layout query match, got {matched.Count}.");
                return 1;
            }
            Console.WriteLine($"columns id={loaded.Id} label={loaded.Label} tier={loaded.Tier}");
        }

        // Decision A (ARCH-0150): the value-key floor. Any path ILC compiled no native code for fails here, non-zero.
        if (await ValueKeyFloor.Run(services, adapter, marker) != 0) return 1;

        Console.WriteLine("OK");
        return 0;
    }
}
