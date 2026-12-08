using System.Reflection;
using Koan.Core.Hosting.App;
using Xunit;

[assembly: Koan.Testing.Shared.KoanTestFlow]

namespace Koan.Testing.Shared;

/// <summary>
/// Each test is an entry point: it opens its own host flow (T4). A Koan host built during the test, by the test body or
/// any helper it awaits, binds to that flow, so tests run in parallel without seeing each other's hosts. A collection or
/// class fixture that owns a host (<c>Koan.Testing.Integration.IKoanHostFixture</c>) is bound first, so the test runs
/// inside it. The hook needs only Koan.Core: a suite that never references the testing kit still compiles it. The hook
/// runs after the test class's constructor and <c>InitializeAsync</c>; a host the test class starts there is bound to
/// that earlier flow, which the test still sees.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
internal sealed class KoanTestFlowAttribute : Xunit.v3.BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest, Xunit.v3.IXunitTest test)
    {
        AppHost.OpenFlow();

        var context = TestContext.Current;
        foreach (var fixtureType in FixtureTypes(test))
        {
            var hostFixture = fixtureType.GetInterface(HostFixture);
            if (hostFixture is null) continue;
            var fixture = context.GetFixture(fixtureType).AsTask().GetAwaiter().GetResult();
            if (fixture is not null && hostFixture.GetProperty("Services")!.GetValue(fixture) is IServiceProvider services)
            {
                AppHost.Bind(services);
            }
        }
    }

    private const string HostFixture = "Koan.Testing.Integration.IKoanHostFixture";

    // Collection fixtures first, class fixtures over them: the nearer fixture wins.
    private static IEnumerable<Type> FixtureTypes(Xunit.v3.IXunitTest test)
    {
        var definition = test.TestCase.TestCollection.CollectionDefinition;
        var testClass = test.TestCase.TestClass?.Class;
        return Fixtures(definition, typeof(ICollectionFixture<>)).Concat(Fixtures(testClass, typeof(IClassFixture<>)));
    }

    private static IEnumerable<Type> Fixtures(Type? owner, Type open) =>
        owner is null
            ? []
            : owner.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == open)
                .Select(i => i.GetGenericArguments()[0]);
}
