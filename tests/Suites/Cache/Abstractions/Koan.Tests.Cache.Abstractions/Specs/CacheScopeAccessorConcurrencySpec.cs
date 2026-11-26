using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;
using Koan.Core;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Cache.Abstractions.Specs;

public class CacheScopeAccessorConcurrencySpec
{
    private const int ParallelTasks = 32;

    [Fact]
    public async Task Parallel_nested_scopes_on_CacheScopeAccessor_never_throw_or_leak_across_sibling_tasks()
    {
        var services = new ServiceCollection();
        services.AddKoan();
        await using var provider = services.BuildServiceProvider();

        var accessor = provider.GetRequiredService<ICacheScopeAccessor>();
        accessor.GetType().Name.Should().Be("CacheScopeAccessor");
        accessor.Current.Should().Be(CacheScopeContext.Empty);

        var tasks = Enumerable.Range(0, ParallelTasks).Select(async index =>
        {
            await Task.Yield();
            var outerId = $"outer-{index}";
            var outerRegion = $"region-{index}";
            var outer = accessor.Push(outerId, outerRegion);
            try
            {
                accessor.Current.Should().Be(new CacheScopeContext(outerId, outerRegion));
                await Task.Yield();
                accessor.Current.Should().Be(new CacheScopeContext(outerId, outerRegion));

                var innerId = $"inner-{index}";
                var innerRegion = $"inner-region-{index}";
                var inner = accessor.Push(innerId, innerRegion);
                try
                {
                    accessor.Current.Should().Be(new CacheScopeContext(innerId, innerRegion));
                    await Task.Delay(1, TestContext.Current.CancellationToken);
                    accessor.Current.Should().Be(new CacheScopeContext(innerId, innerRegion));
                }
                finally
                {
                    accessor.Pop(inner);
                }

                accessor.Current.Should().Be(new CacheScopeContext(outerId, outerRegion));
                await Task.Yield();
                accessor.Current.Should().Be(new CacheScopeContext(outerId, outerRegion));
            }
            finally
            {
                accessor.Pop(outer);
            }

            accessor.Current.Should().Be(CacheScopeContext.Empty);
        });

        await Task.WhenAll(tasks);

        accessor.Current.Should().Be(CacheScopeContext.Empty);
    }

    [Fact]
    public async Task Parallel_nested_BeginScope_calls_never_throw_or_leak_across_sibling_tasks()
    {
        var services = new ServiceCollection();
        services.AddKoan();
        await using var provider = services.BuildServiceProvider();

        var accessor = provider.GetRequiredService<ICacheScopeAccessor>();
        var client = provider.GetRequiredService<ICacheClient>();

        var tasks = Enumerable.Range(0, ParallelTasks).Select(async index =>
        {
            await Task.Yield();
            using (client.BeginScope($"tenant-{index}", $"r-{index}"))
            {
                accessor.Current.Should().Be(new CacheScopeContext($"tenant-{index}", $"r-{index}"));
                await Task.Yield();

                using (client.BeginScope($"sub-{index}", $"sr-{index}"))
                {
                    accessor.Current.Should().Be(new CacheScopeContext($"sub-{index}", $"sr-{index}"));
                    await Task.Delay(1, TestContext.Current.CancellationToken);
                    accessor.Current.Should().Be(new CacheScopeContext($"sub-{index}", $"sr-{index}"));
                }

                accessor.Current.Should().Be(new CacheScopeContext($"tenant-{index}", $"r-{index}"));
            }

            accessor.Current.Should().Be(CacheScopeContext.Empty);
        });

        await Task.WhenAll(tasks);

        accessor.Current.Should().Be(CacheScopeContext.Empty);
    }
}
