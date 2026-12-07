using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Relational.Npgsql;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Connector.PgVector;
using Koan.Data.Vector.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.PgVector.Tests;

public sealed class PgVectorUnitSpec
{
    [Fact]
    public void Failure_map_classifies_missing_extension_auth_and_unreachable_codes()
    {
        var factory = new PgVectorVectorAdapterFactory(
            new ConfigurationBuilder().Build(),
            new DataSourceRegistry(),
            Options.Create(new PgVectorOptions()));

        var map = factory.StoreProfile.Failures!;
        Assert.Equal(
            AdapterFailureKind.NotFound,
            map.Classify(new PostgresException("could not open extension control file", "ERROR", "ERROR", "58P01"), out _).Kind);
        Assert.Equal(
            AdapterFailureKind.NotFound,
            map.Classify(new PostgresException("extension not supported", "ERROR", "ERROR", "0A000"), out _).Kind);
        Assert.Equal(
            AdapterFailureKind.Forbidden,
            map.Classify(new PostgresException("permission denied", "ERROR", "ERROR", "42501"), out _).Kind);
        Assert.Equal(
            AdapterFailureKind.Timeout,
            map.Classify(new NpgsqlException("timeout", new TimeoutException()), out _).Kind);
        Assert.Equal(
            AdapterFailureKind.Unauthenticated,
            map.Classify(new PostgresException("password auth failed", "FATAL", "FATAL", "28P01"), out _).Kind);
        Assert.Equal(
            AdapterFailureKind.Unreachable,
            map.Classify(new PostgresException("connection failure", "ERROR", "ERROR", "08006"), out _).Kind);
    }

    [Fact]
    public async Task Source_probe_reports_missing_dependency_misconfigured_and_cancelled_unreachable()
    {
        var ct = TestContext.Current.CancellationToken;
        var sources = new DataSourceRegistry();
        var factory = new PgVectorVectorAdapterFactory(
            new ConfigurationBuilder().Build(),
            sources,
            Options.Create(new PgVectorOptions()));

        using var services = new ServiceCollection()
            .AddSingleton(new NpgsqlConnector())
            .BuildServiceProvider();
        var descriptor = ((IDataSourceNodeFactory)factory).DeclareSource(
            services,
            sources.GetPlan("Default", factory.Provider));

        var probe = (IAdapterProbe)descriptor.Owner!;
        var auto = await probe.Probe("auto", ct);
        Assert.False(auto.Reachable);
        Assert.Equal(AdapterReason.MissingDependency, auto.Reason);

        var invalid = await probe.Probe("Host=", ct);
        Assert.False(invalid.Reachable);
        Assert.Equal(AdapterReason.Misconfigured, invalid.Reason);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var aborted = await probe.Probe("Host=127.0.0.1;Port=5432;Database=koan;Username=postgres", cancelled.Token);
        Assert.False(aborted.Reachable);
        Assert.Equal(AdapterReason.Unreachable, aborted.Reason);
    }

    [Fact]
    public void ToCanonical_and_VectorSimilarity_converge_across_metrics()
    {
        var factory = new PgVectorVectorAdapterFactory(
            new ConfigurationBuilder().Build(),
            new DataSourceRegistry(),
            Options.Create(new PgVectorOptions()));

        using var services = new ServiceCollection().AddSingleton(new NpgsqlConnector()).BuildServiceProvider();
        var store = factory.CreateStore<PgVectorDoc, string>(
            services,
            null!,
            new VectorSpacePlan("Default", "test", 2, VectorMetric.Cosine, VectorVisibility.Session));

        Assert.Equal(1d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 0d)), 6);
        Assert.Equal(0.5d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 1d)), 6);
        Assert.Equal(0d, VectorSimilarity.FromCanonical(VectorMetric.Cosine, store.ToCanonical(VectorMetric.Cosine, 2d)), 6);

        Assert.Equal(1d, VectorSimilarity.FromCanonical(VectorMetric.Euclidean, store.ToCanonical(VectorMetric.Euclidean, 0d)), 6);
        Assert.Equal(1d / 6d, VectorSimilarity.FromCanonical(VectorMetric.Euclidean, store.ToCanonical(VectorMetric.Euclidean, 5d)), 6);

        Assert.Equal(0.880797d, VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, -2d)), 5);
        Assert.Equal(0.5d, VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 0d)), 6);
        Assert.Equal(0.268941d, VectorSimilarity.FromCanonical(VectorMetric.DotProduct, store.ToCanonical(VectorMetric.DotProduct, 1d)), 5);
    }

    private sealed class PgVectorDoc : Koan.Data.Core.Model.Entity;
}
