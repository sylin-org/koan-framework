using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Provenance;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System.Reflection;

namespace Koan.Core;

/// <summary>
/// The posture of the host in flow. Each host owns its <see cref="KoanEnvironment"/>, computed once from that host's
/// configuration and environment; these statics read the flow's host (<see cref="AppHost.Current"/>) and, without one,
/// the hostless posture: immutable process facts and no deployment input.
/// </summary>
public static partial class KoanEnv
{
    private static readonly IConfiguration NoConfiguration = new ConfigurationBuilder().Build();
    private static readonly Lazy<ProcessFacts> Process = new(ReadProcessFacts, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Lazy<SnapshotData> Hostless = new(static () => ComputeSnapshot(null, null), LazyThreadSafetyMode.ExecutionAndPublication);

    private static SnapshotData Current => KoanEnvironment.From(AppHost.Current)?.Data ?? Hostless.Value;

    internal static KoanEnvironmentSnapshot GetSnapshot(IServiceProvider? sp)
        => ToSnapshot(KoanEnvironment.From(sp)?.Data ?? Current);

    /// <summary>Whether the process runs in a container. Containment is a fact about the process, not a host.</summary>
    internal static bool ProcessInContainer => Process.Value.Evidence.Container;

    internal static SnapshotData ComputeSnapshot(IConfiguration? cfg, IHostEnvironment? env)
    {
        // A host reads its own sources only; without one there is no deployment input (O12). Never the ambient host.
        var configuration = cfg ?? NoConfiguration;
        var process = Process.Value;

        // Two keys, read one by one: ReadFirst(cfg, a, b) binds to the overload whose first string is the default.
        var envName = env?.EnvironmentName
            ?? Configuration.Read<string?>(configuration, Infrastructure.Constants.Configuration.Env.DotnetEnvironment, null)
            ?? Configuration.Read<string?>(configuration, Infrastructure.Constants.Configuration.Env.AspNetCoreEnvironment, null)
            ?? "";
        bool isDev = string.Equals(envName, Environments.Development, StringComparison.OrdinalIgnoreCase);
        bool isStg = string.Equals(envName, Environments.Staging, StringComparison.OrdinalIgnoreCase);
        var (isProd, posture) = ResolvePosture(envName, DeclaredLowerEnvironments(configuration));

        // Deployment evidence is a process fact; a host's configuration may add evidence of its own, never remove it.
        var evidence = process.Evidence | ReadEvidence(key => Configuration.Read<string?>(configuration, key, null));

        bool magic = Configuration.Read(configuration, Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction, false);
        var orchestrationMode = ForcedOrchestrationMode(configuration) ?? evidence.OrchestrationMode;
        var sessionId = Configuration.Read<string?>(configuration, Infrastructure.Constants.Configuration.Env.KoanSessionId, null)
            ?? process.SessionId;
        var identity = ApplicationIdentityDefaults.Resolve(configuration, env);

        return new SnapshotData(envName, isDev, isProd, isStg, evidence.Container, evidence.Ci, magic, process.Start,
            orchestrationMode, sessionId, identity, posture);
    }

    private static readonly string[] RecognisedLowerEnvironments = [Environments.Development, "Test", "CI", Environments.Staging];

    /// <summary>
    /// Posture is a closed vocabulary (ARCH-0154): only the recognised lower environments and the names an application
    /// declares are lower. Production, an unrecognised name, and an absent name are all Production.
    /// </summary>
    internal static (bool IsProduction, string Posture) ResolvePosture(string? name, IReadOnlyCollection<string>? declaredLower = null)
    {
        if (string.IsNullOrWhiteSpace(name)) return (true, PostureAbsent);
        if (string.Equals(name, Environments.Production, StringComparison.OrdinalIgnoreCase)) return (true, PostureRecognised);
        if (RecognisedLowerEnvironments.Contains(name, StringComparer.OrdinalIgnoreCase)) return (false, PostureRecognised);
        if (declaredLower is not null && declaredLower.Contains(name, StringComparer.OrdinalIgnoreCase)) return (false, PostureDeclaredLower);
        return (true, PostureUnrecognised);
    }

    /// <summary>
    /// Posture of an injected host environment, which carries a name but no configuration. The declaration belongs to the
    /// host in flow, so it applies only to the name that host runs under; any other name keeps the closed vocabulary.
    /// </summary>
    internal static (bool IsProduction, string Posture) ResolveInjectedPosture(string? name)
    {
        var resolved = ResolvePosture(name);
        var host = Current;
        return resolved.IsProduction
            && host.Posture == PostureDeclaredLower
            && string.Equals(host.EnvironmentName, name, StringComparison.OrdinalIgnoreCase)
            ? (false, PostureDeclaredLower)
            : resolved;
    }

    internal const string PostureRecognised = "recognised";
    internal const string PostureDeclaredLower = "declared lower";
    internal const string PostureUnrecognised = "unrecognised, treated as Production";
    internal const string PostureAbsent = "absent, treated as Production";

    // A list binds from indexed children (appsettings) or from one comma-separated value (an environment variable).
    private static string[] DeclaredLowerEnvironments(IConfiguration configuration)
    {
        var section = configuration.GetSection(Infrastructure.Constants.Configuration.Koan.EnvironmentLower);
        return section.GetChildren().Select(child => child.Value).Append(section.Value)
            .SelectMany(value => (value ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .ToArray();
    }

    private static OrchestrationMode? ForcedOrchestrationMode(IConfiguration configuration)
    {
        var forced = Configuration.Read<string?>(configuration, Infrastructure.Constants.Configuration.Orchestration.ForceOrchestrationMode, null);
        return !string.IsNullOrEmpty(forced) && Enum.TryParse<OrchestrationMode>(forced, true, out var mode) ? mode : null;
    }

    private static ProcessFacts ReadProcessFacts()
    {
        var evidence = ReadEvidence(ReadProcessVariable);
        if (Directory.Exists("/var/run/secrets/kubernetes.io/serviceaccount"))
        {
            evidence = evidence with { Kubernetes = true };
        }

        DateTimeOffset start;
        try
        {
            start = new DateTimeOffset(System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime(), TimeSpan.Zero);
        }
        catch
        {
            start = DateTimeOffset.UtcNow;
        }

        var sessionId = ReadProcessVariable(Infrastructure.Constants.Configuration.Env.KoanSessionId);
        return new ProcessFacts(evidence, start, string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N")[..8] : sessionId);
    }

    // The process environment is read here, and only for immutable facts about the process (container, CI, the
    // orchestrator that launched it, its session id). Deployment settings come from a host's configuration.
    private static string? ReadProcessVariable(string key)
    {
        var underscore = key.Replace(":", "_");
        return Environment.GetEnvironmentVariable(underscore)
            ?? Environment.GetEnvironmentVariable(underscore.ToUpperInvariant())
            ?? Environment.GetEnvironmentVariable(key.Replace(":", "__"))
            ?? Environment.GetEnvironmentVariable(key.Replace(":", "__").ToUpperInvariant());
    }

    private static DeploymentEvidence ReadEvidence(Func<string, string?> read)
    {
        static bool Present(string? value) => !string.IsNullOrEmpty(value);
        static bool Flag(string? value) => value?.Trim().ToLowerInvariant() is "1" or "true" or "yes" or "y" or "on";

        var compose = Present(read(Infrastructure.Constants.Configuration.Env.ComposeProjectName))
            || Present(read(Infrastructure.Constants.Configuration.Env.ComposeService))
            || Present(read(Infrastructure.Constants.Configuration.Env.ComposeContainerName));
        var kubernetesHost = Present(read(Infrastructure.Constants.Configuration.Env.KubernetesServiceHost));

        return new DeploymentEvidence(
            Container: Flag(read(Infrastructure.Constants.Configuration.Env.DotnetRunningInContainer)) || kubernetesHost || compose,
            Ci: Flag(read(Infrastructure.Constants.Configuration.Env.Ci)) || Present(read(Infrastructure.Constants.Configuration.Env.TfBuild)),
            Aspire: Present(read(Infrastructure.Constants.Configuration.Env.AspireResourceName))
                || Present(read(Infrastructure.Constants.Configuration.Env.AspireUrls))
                || Present(read(Infrastructure.Constants.Configuration.Otel.Exporter.Otlp.Endpoint)),
            Compose: compose,
            Kubernetes: kubernetesHost || Present(read(Infrastructure.Constants.Configuration.Env.KubernetesServicePort)));
    }

    internal static KoanEnvironmentSnapshot ToSnapshot(SnapshotData data) => new(
        data.EnvironmentName,
        data.IsDevelopment,
        data.IsProduction,
        data.IsStaging,
        data.InContainer,
        data.IsCi,
        data.AllowMagicInProduction,
        data.ProcessStart,
        data.OrchestrationMode,
        data.SessionId,
        AssemblyCache.Instance.GetKoanAssemblies().Length,
        data.Identity)
    { Posture = data.Posture };

    public static KoanEnvironmentSnapshot CurrentSnapshot => ToSnapshot(Current);

    public static string EnvironmentName => Current.EnvironmentName;
    public static bool IsDevelopment => Current.IsDevelopment;
    public static bool IsProduction => Current.IsProduction;
    public static bool IsStaging => Current.IsStaging;
    public static bool InContainer => Current.InContainer;
    public static bool IsCi => Current.IsCi;
    public static bool AllowMagicInProduction => Current.AllowMagicInProduction;
    public static DateTimeOffset ProcessStart => Current.ProcessStart;
    public static OrchestrationMode OrchestrationMode => Current.OrchestrationMode;
    public static string SessionId => Current.SessionId;
    public static Assembly[] KoanAssemblies => AssemblyCache.Instance.GetKoanAssemblies();

    internal sealed record SnapshotData(
        string EnvironmentName,
        bool IsDevelopment,
        bool IsProduction,
        bool IsStaging,
        bool InContainer,
        bool IsCi,
        bool AllowMagicInProduction,
        DateTimeOffset ProcessStart,
        OrchestrationMode OrchestrationMode,
        string SessionId,
        ApplicationIdentitySnapshot Identity,
        string Posture);

    private sealed record ProcessFacts(DeploymentEvidence Evidence, DateTimeOffset Start, string SessionId);

    private readonly record struct DeploymentEvidence(bool Container, bool Ci, bool Aspire, bool Compose, bool Kubernetes)
    {
        // Aspire takes precedence (external orchestration), then Compose, then Kubernetes on strong evidence only.
        public OrchestrationMode OrchestrationMode =>
            Aspire ? OrchestrationMode.AspireAppHost
            : Compose ? OrchestrationMode.DockerCompose
            : Kubernetes ? OrchestrationMode.Kubernetes
            : OrchestrationMode.Standalone;

        public static DeploymentEvidence operator |(DeploymentEvidence left, DeploymentEvidence right) => new(
            left.Container || right.Container,
            left.Ci || right.Ci,
            left.Aspire || right.Aspire,
            left.Compose || right.Compose,
            left.Kubernetes || right.Kubernetes);
    }
}

/// <summary>
/// One host's posture: its environment, its consent to production conveniences, and the process facts it runs on.
/// Registered once per host by <c>AddKoan()</c> and computed when the host first resolves it, from that host's own
/// <see cref="IConfiguration"/> and <see cref="IHostEnvironment"/>; two hosts in one process never share it.
/// Pass <see cref="Snapshot"/> to <see cref="KoanEnv.Gate"/> so environment and consent come from the same host.
/// </summary>
public sealed class KoanEnvironment
{
    /// <summary>Computes the posture of a host with this configuration and environment.</summary>
    public KoanEnvironment(IConfiguration? configuration = null, IHostEnvironment? environment = null)
    {
        Data = KoanEnv.ComputeSnapshot(configuration, environment);
    }

    internal KoanEnv.SnapshotData Data { get; }

    /// <summary>This host's posture.</summary>
    public KoanEnvironmentSnapshot Snapshot => KoanEnv.ToSnapshot(Data);

    internal static KoanEnvironment? From(IServiceProvider? services)
    {
        if (services is null) return null;
        try
        {
            return services.GetService(typeof(KoanEnvironment)) as KoanEnvironment;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }
}

public readonly record struct KoanEnvironmentSnapshot(
    string EnvironmentName,
    bool IsDevelopment,
    bool IsProduction,
    bool IsStaging,
    bool InContainer,
    bool IsCi,
    bool AllowMagicInProduction,
    DateTimeOffset ProcessStart,
    OrchestrationMode OrchestrationMode,
    string SessionId,
    int AssemblyCount,
    ApplicationIdentitySnapshot Application)
{
    /// <summary>How <see cref="IsProduction"/> was reached: recognised, declared lower, unrecognised, or absent (ARCH-0154).</summary>
    public string Posture { get; init; } = "";

    public TimeSpan Uptime => DateTimeOffset.UtcNow - ProcessStart;
}
