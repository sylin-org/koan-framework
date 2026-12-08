namespace Koan.Core.Hosting.Workers;

/// <summary>
/// The host's one switch for its periodic workers (<c>Koan:BackgroundServices</c>). On by default for applications; a
/// test host turns it off. A worker registered with <see cref="KoanWorkerServiceCollectionExtensions.AddKoanWorker{TWorker}(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/>
/// runs only while it is on. Each host binds its own value from its own configuration.
/// </summary>
public sealed class KoanWorkersOptions
{
    /// <summary>The configuration section the switch binds from.</summary>
    public const string Section = "Koan:BackgroundServices";

    /// <summary>The configuration key of <see cref="Enabled"/>.</summary>
    public const string EnabledKey = Section + ":Enabled";

    /// <summary>Whether the host runs its periodic workers. Default: true.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>One periodic worker a host declared through <c>AddKoanWorker</c>; the facts list them.</summary>
public sealed record KoanWorkerDeclaration(string Name);
