using System.Diagnostics.CodeAnalysis;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Microsoft.Extensions.DependencyInjection;

namespace AotRelational;

/// <summary>
/// One write and one read through the ordinary <c>Entity&lt;T&gt;</c> surface, against whichever
/// relational connector was referenced at build time. The point of the sample is that this file does
/// not change between SQLite and a server — only the connector reference and the connection string do.
/// </summary>
internal static class Program
{
    // Reflection-based JSON/relational materialization reaches the entity late-bound, so ILC must be told to keep it (nativeaot-howto.md §2).
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Note))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(LegacyItem))]
    internal static async Task<int> Main()
    {
        // A NativeAOT binary turns an unhandled exception into a fail-fast, which Windows reports as
        // a stack-buffer overrun dialog and which blocks an unattended run. Report it instead.
        try
        {
            return await Probe();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL: {ex.GetType().FullName}: {ex.Message}");
            Console.Error.WriteLine(ex.ToString());
            return 1;
        }
    }

    private static async Task<int> Probe()
    {
        using var app = new ServiceCollection().StartKoan();

        // Name the adapter that actually took the call, so a silent fallback cannot pass as a proof.
        var adapter = app.Services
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

        if (adapter.StartsWith("SqliteRepository", StringComparison.Ordinal))
        {
            await app.Services.GetRequiredService<IDataService>()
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

        Console.WriteLine("OK");
        return 0;
    }
}
