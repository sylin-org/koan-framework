using Koan.Core.Nodes;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Relational.Tests;

/// <summary>
/// The graph of a host in a named environment, for a spec that builds the schema orchestrator by hand: core's
/// provisioning gate judges DDL by the environment of the host whose graph it is given.
/// </summary>
internal static class Hosts
{
    public static AdapterGraph Development() => Of(Environments.Development);

    public static AdapterGraph Production() => Of(Environments.Production);

    private static AdapterGraph Of(string environment) => new(TimeProvider.System, environment: new Environment(environment));

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = nameof(Hosts);
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
