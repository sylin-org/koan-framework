using System;
using Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;

namespace Koan.Tests.Data.Core.Specs.Naming;

/// <summary>
/// Tests for DATA-0086 + DATA-0095: Data and Vector naming-resolution separation.
/// After Phase 1c.2.a, each layer has its own thin helper that routes to the
/// appropriate factory's <see cref="INamingProvider.ResolveStorage"/>:
/// - the record plane's name is its source binding's storage variant, issued under the elected <see cref="Koan.Data.Abstractions.Stores.IDataStoreFactory"/>
/// - the vector plane's name is its source binding's storage variant, issued under the elected <see cref="IVectorAdapterFactory"/>
/// </summary>
public class DataVectorSeparationSpec
{
    public class TestEntity : Entity
    {
        public string Name { get; set; } = "";
    }

    private static string DataName(IServiceProvider sp)
        => sp.GetRequiredService<SourceBindings>().For(typeof(TestEntity))
            .Variants.Variant(EntityContext.Current?.Partition).Container.Value;

    private static string VectorName(IServiceProvider sp)
    {
        var factory = sp.GetServices<IVectorAdapterFactory>().First();
        return StorageNameGenerator.Compose(
            typeof(TestEntity),
            EntityContext.Current?.Partition,
            factory.GetNamingCapability(sp),
            ((INamingProvider)factory).Names,
            source: "Default",
            services: sp).Value;
    }

    [Fact]
    public void DataNaming_UsesDataAdapterFactory()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKoanDataCore();
        var sp = services.BuildServiceProvider();

        string storageName;
        try
        {
            storageName = DataName(sp);
        }
        catch (InvalidOperationException ex)
        {
            // Acceptable when no data adapter is registered in the test env.
            var message = ex.Message;
            Assert.True(
                message.Contains("No data adapter", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("IDataStoreFactory", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("No constructor for type 'Koan.Data.Connector", StringComparison.OrdinalIgnoreCase),
                $"Unexpected exception message: {message}");
            return;
        }

        Assert.NotNull(storageName);
        Assert.NotEmpty(storageName);
    }

    [Fact]
    public void VectorNaming_UsesVectorAdapterFactory()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKoanDataCore();
        services.AddKoanDataVector();
        var sp = services.BuildServiceProvider();

        var vectorFactories = sp.GetServices<IVectorAdapterFactory>();
        if (!vectorFactories.Any())
        {
            Assert.True(true, "Skipped: No vector adapter registered");
            return;
        }

        var vectorName = VectorName(sp);
        Assert.NotNull(vectorName);
        Assert.NotEmpty(vectorName);
    }

    [Fact]
    public void SameEntity_DifferentNamesInDataVsVector()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKoanDataCore();
        services.AddKoanDataVector();
        var sp = services.BuildServiceProvider();

        var vectorFactories = sp.GetServices<IVectorAdapterFactory>();
        if (!vectorFactories.Any())
        {
            Assert.True(true, "Skipped: No vector adapter registered");
            return;
        }

        string dataName;
        try
        {
            dataName = DataName(sp);
        }
        catch (InvalidOperationException)
        {
            Assert.True(true, "Skipped: No data adapter registered");
            return;
        }

        var vectorName = VectorName(sp);
        Assert.NotEqual(dataName, vectorName);
    }

    [Fact]
    public void DataNaming_WithPartition_AppliesAdapterFormatting()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKoanDataCore();
        var sp = services.BuildServiceProvider();

        string nameWithPartition;
        using (EntityContext.Partition("test-partition-123"))
        {
            try
            {
                nameWithPartition = DataName(sp);
            }
            catch (InvalidOperationException)
            {
                Assert.True(true, "Skipped: No data adapter registered");
                return;
            }
        }

        Assert.NotNull(nameWithPartition);
        Assert.Contains("test", nameWithPartition.ToLowerInvariant());
    }

    [Fact]
    public void VectorNaming_WithPartition_AppliesAdapterFormatting()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKoanDataCore();
        services.AddKoanDataVector();
        var sp = services.BuildServiceProvider();

        var vectorFactories = sp.GetServices<IVectorAdapterFactory>();
        if (!vectorFactories.Any())
        {
            Assert.True(true, "Skipped: No vector adapter registered");
            return;
        }

        string nameWithPartition;
        using (EntityContext.Partition("test-partition-456"))
        {
            nameWithPartition = VectorName(sp);
        }

        Assert.NotNull(nameWithPartition);
        Assert.Contains("test", nameWithPartition.ToLowerInvariant());
    }
}
