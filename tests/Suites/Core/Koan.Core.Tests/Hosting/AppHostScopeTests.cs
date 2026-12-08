using System;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Hosting.App;
using Xunit;

namespace Koan.Core.Tests.Hosting;

/// <summary>
/// The flow primitives behind <see cref="AppHost.Current"/> (T4): there is no process-wide host, a scope belongs to the
/// flow that opened it, a binding joins the flow an entry opened even from an async helper, and a released binding is
/// transparent wherever the release runs.
/// </summary>
public class AppHostScopeTests
{
    [Fact]
    public void A_flow_without_a_host_has_none()
    {
        AppHost.Current.Should().BeNull();
    }

    [Fact]
    public void PushScope_selects_a_provider_until_disposed()
    {
        var sp = new FakeSp("A");

        using (AppHost.PushScope(sp))
        {
            AppHost.Current.Should().BeSameAs(sp);
        }

        AppHost.Current.Should().BeNull();
    }

    [Fact]
    public void Nested_scopes_pop_in_lifo_order()
    {
        var outer = new FakeSp("outer");
        var inner = new FakeSp("inner");

        using (AppHost.PushScope(outer))
        {
            using (AppHost.PushScope(inner))
            {
                AppHost.Current.Should().BeSameAs(inner);
            }

            AppHost.Current.Should().BeSameAs(outer);
        }

        AppHost.Current.Should().BeNull();
    }

    [Fact]
    public void Releasing_an_older_scope_out_of_order_keeps_the_newer_one()
    {
        var older = new FakeSp("older");
        var newer = new FakeSp("newer");
        var olderScope = AppHost.PushScope(older);
        var newerScope = AppHost.PushScope(newer);

        olderScope.Dispose();
        AppHost.Current.Should().BeSameAs(newer);

        newerScope.Dispose();
        AppHost.Current.Should().BeNull("the older scope was already released; it must not come back");
    }

    [Fact]
    public async Task A_binding_made_by_an_async_helper_joins_the_flow_its_caller_opened()
    {
        var sp = new FakeSp("helper");
        using var flow = AppHost.OpenFlow();

        var binding = await BindInHelper(sp);
        AppHost.Current.Should().BeSameAs(sp);

        binding.Dispose();
        AppHost.Current.Should().BeNull();

        static async Task<IDisposable> BindInHelper(IServiceProvider provider)
        {
            await Task.Yield();
            return AppHost.Bind(provider);
        }
    }

    [Fact]
    public async Task A_release_from_another_flow_is_seen_by_the_flow_that_holds_the_binding()
    {
        var failed = new FakeSp("failed-start");
        var binding = AppHost.Bind(failed);
        AppHost.Current.Should().BeSameAs(failed);

        await Task.Run(binding.Dispose);

        AppHost.Current.Should().BeNull("a failed start releases its host wherever the release runs");
    }

    [Fact]
    public async Task Scope_flows_through_await()
    {
        var sp = new FakeSp("over-await");

        using (AppHost.PushScope(sp))
        {
            await Task.Yield();
            AppHost.Current.Should().BeSameAs(sp);

            await Task.Delay(10, TestContext.Current.CancellationToken);
            AppHost.Current.Should().BeSameAs(sp);
        }
    }

    [Fact]
    public async Task Concurrent_flows_see_their_own_scopes()
    {
        async Task<string> Run(string id)
        {
            using (AppHost.PushScope(new FakeSp(id)))
            {
                await Task.Delay(20);
                return ((FakeSp)AppHost.Current!).Tag;
            }
        }

        var resolved = await Task.WhenAll(Run("A"), Run("B"));

        resolved.Should().Equal("A", "B");
        AppHost.Current.Should().BeNull();
    }

    [Fact]
    public void Dispose_is_idempotent()
    {
        var scope = AppHost.PushScope(new FakeSp("idem"));

        scope.Dispose();
        var again = () => scope.Dispose();

        again.Should().NotThrow();
        AppHost.Current.Should().BeNull();
    }

    [Fact]
    public async Task A_sibling_flow_does_not_see_a_later_push()
    {
        var sibling = Task.Run(async () =>
        {
            await Task.Delay(30);
            return AppHost.Current;
        });

        using (AppHost.PushScope(new FakeSp("local-to-main")))
        {
            AppHost.Current.Should().NotBeNull();
        }

        (await sibling).Should().BeNull();
    }

    [Fact]
    public void Work_that_does_not_flow_execution_context_has_no_host()
    {
        IServiceProvider? seen = new FakeSp("unset");
        using var done = new ManualResetEventSlim();

        using (AppHost.PushScope(new FakeSp("caller")))
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                seen = AppHost.Current;
                done.Set();
            }, null);
            done.Wait(TestContext.Current.CancellationToken);
        }

        seen.Should().BeNull("callbacks that drop ExecutionContext enter their host with AppHost.PushScope");
    }

    private sealed class FakeSp(string tag) : IServiceProvider
    {
        public string Tag { get; } = tag;
        public object? GetService(Type serviceType) => null;
        public override string ToString() => $"FakeSp({Tag})";
    }
}
