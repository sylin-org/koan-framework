using Koan.Jobs;
using Koan.Jobs.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Jobs.Adapter.Sqlite.Tests;

/// <summary>Runs the shared <see cref="JobBehaviorSuite"/> on a real SQLite store — same assertions, durable tier. Every
/// spec that observes only rows leases one default host; any other spec starts a host of its own on a copy of a
/// provisioned database.</summary>
public sealed class SqliteBehaviors(SqliteJobsShape shapes) : JobBehaviorSuite, IClassFixture<SqliteJobsShape>
{
    protected override Task<JobsHarness> CreateHost(Action<JobsOptions>? configure = null, Action<IServiceCollection>? configureServices = null, Action? declare = null)
        => shapes.Start(configure, configureServices, declare);

    protected override Task<JobsHarness> LeaseHost() => shapes.Lease();
}
