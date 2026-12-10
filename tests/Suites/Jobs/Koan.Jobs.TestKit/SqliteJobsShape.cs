using System.IO;
using Koan.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Jobs.TestKit;

/// <summary>
/// The SQLite job hosts of one spec class, one per shape (a class fixture). The default shape (no options, services or
/// declarations) is one host every spec leases with the ledger's rows cleared (<see cref="JobsHarness.Lease"/>), so a
/// spec pays for no boot. Any other shape gets a host of its own on a copy of a database whose schema was provisioned
/// once, so it pays for the boot but not for the schema. The files live in a directory the fixture owns and deletes.
/// </summary>
public sealed class SqliteJobsShape : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "koan-jobs-shapes-" + Guid.CreateVersion7().ToString("n"));
    private JobsHarness? _default;

    private string Template => Path.Combine(_directory, "template.db");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        await using (await JobsHarness.StartSqliteAt(Template, clearOnStart: true, ownsDb: false)) { }
        _default = await JobsHarness.StartSqliteAt(Copy(), clearOnStart: false, ownsDb: true);
    }

    /// <summary>The default shape's host, lent to the calling spec with an empty ledger.</summary>
    public Task<JobsHarness> Lease()
        => (_default ?? throw new InvalidOperationException("The shape fixture has not been initialized.")).Lease();

    /// <summary>A host of its own for a shape other than the default, on a copy of the provisioned database.</summary>
    public Task<JobsHarness> Start(Action<JobsOptions>? configure = null, Action<IServiceCollection>? configureServices = null, Action? declare = null)
        => JobsHarness.StartSqliteAt(Copy(), clearOnStart: true, ownsDb: true, configure, configureServices, declare);

    private string Copy()
    {
        var path = Path.Combine(_directory, $"{Guid.CreateVersion7():n}.db");
        File.Copy(Template, path);
        foreach (var suffix in new[] { "-wal", "-shm" })
            if (File.Exists(Template + suffix)) File.Copy(Template + suffix, path + suffix);
        return path;
    }

    public async ValueTask DisposeAsync()
    {
        if (_default is not null) await _default.DisposeAsync();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
