using Microsoft.Extensions.Configuration;

namespace Koan.Core.Security;

/// <summary>
/// Finds an adapter's credential in a declared order of sources and hands it over as a <see cref="Secret"/>, naming
/// the source that supplied it and never its value (ARCH-0151, core layer 5.6).
/// </summary>
/// <remarks>
/// <para>Sources are tried in the order they were declared; the first that supplies a credential wins:</para>
/// <list type="bullet">
/// <item><see cref="FromOptions"/>: a value the adapter's options already hold, named by its configuration key.</item>
/// <item><see cref="FromEnvironment"/>: an environment variable name, read from the host's configuration through
/// <see cref="Configuration"/>; the standard hosts' environment provider supplies the variable there.</item>
/// <item><see cref="FromFile"/>: the presence of a file whose owner holds the credential (a CLI's sign-in file). It
/// supplies a source without a <see cref="Secret"/>; Koan never reads the file.</item>
/// <item><see cref="FromDiscovery"/>: a value adopted from discovery, such as an emulator's well-known key.</item>
/// </list>
/// <para>A null, empty or white-space value is absent. A value is not trimmed: white space inside a password is part
/// of it. <see cref="Need"/> says what a missing credential means: a failure for <c>new CredentialResolver()</c>, nothing
/// for <see cref="Optional"/> (a password a local store may or may not ask for), and <see cref="NoneExpected"/> declares
/// that the adapter takes no credential at all.</para>
/// <para>The resolver is immutable; each <c>From...</c> returns a new one with the source appended.</para>
/// </remarks>
public sealed class CredentialResolver
{
    private readonly Source[] _sources;

    /// <summary>A resolver that requires a credential and has no source yet.</summary>
    public CredentialResolver()
        : this(CredentialNeed.Required, [])
    {
    }

    private CredentialResolver(CredentialNeed need, Source[] sources)
    {
        Need = need;
        _sources = sources;
    }

    /// <summary>A resolver whose credential may be absent, with no source yet: one is used when a source supplies it,
    /// and none found is not a failure (a server that may or may not ask for a key).</summary>
    public static CredentialResolver Optional { get; } = new(CredentialNeed.Optional, []);

    /// <summary>Declares that no credential is expected (a public client, an unauthenticated local store).</summary>
    public static CredentialResolver NoneExpected { get; } = new(CredentialNeed.None, []);

    /// <summary>What a missing credential means. With <see cref="CredentialNeed.None"/>, <see cref="TryResolve"/> never
    /// finds one and that is not a failure.</summary>
    public CredentialNeed Need { get; }

    /// <summary>The name of each declared source, in order, for a correction that says where to put the
    /// credential. Names only: a configuration key, an environment variable, a path, a discovery name.</summary>
    public IReadOnlyList<string> Sources => Array.ConvertAll(_sources, static source => source.Name);

    /// <summary>A value the adapter's options already hold.</summary>
    /// <param name="key">The configuration key the value was bound from, reported as the source.</param>
    /// <param name="value">The bound value, or null when none was configured.</param>
    public CredentialResolver FromOptions(string key, string? value) => Append(new Source(SourceKind.Value, key, Hold(value)));

    /// <summary>Environment variables, each a source in the order given.</summary>
    /// <param name="variables">The variable names, reported as the source.</param>
    public CredentialResolver FromEnvironment(params string[] variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var resolver = this;
        foreach (var variable in variables)
        {
            resolver = resolver.Append(new Source(SourceKind.Environment, variable, null));
        }

        return resolver;
    }

    /// <summary>The presence of a file whose owner holds the credential.</summary>
    /// <param name="path">The full path, reported as the source.</param>
    public CredentialResolver FromFile(string path) => Append(new Source(SourceKind.File, path, null));

    /// <summary>A value adopted from discovery.</summary>
    /// <param name="name">What discovered it, reported as the source.</param>
    /// <param name="value">The adopted value, or null when discovery offered none.</param>
    public CredentialResolver FromDiscovery(string name, string? value) => Append(new Source(SourceKind.Value, name, Hold(value)));

    /// <summary>
    /// Tries the sources in order and returns the first credential found.
    /// </summary>
    /// <param name="configuration">The host's configuration, where environment variables arrive through its environment
    /// provider; null reads the running host's, and without a host no environment credential is found.</param>
    /// <param name="secret">The credential, or null when none was found or the source is a file's presence.</param>
    /// <param name="source">The name of the source that supplied it, or null when none did.</param>
    /// <returns>True when a source supplied a credential.</returns>
    public bool TryResolve(IConfiguration? configuration, out Secret? secret, out string? source)
    {
        foreach (var candidate in _sources)
        {
            switch (candidate.Kind)
            {
                case SourceKind.Value when candidate.Value is not null:
                    secret = candidate.Value;
                    source = candidate.Name;
                    return true;
                case SourceKind.Environment
                    when Configuration.Read(configuration, candidate.Name, (string?)null) is { } value &&
                         !string.IsNullOrWhiteSpace(value):
                    secret = new Secret(value);
                    source = candidate.Name;
                    return true;
                case SourceKind.File when File.Exists(candidate.Name):
                    secret = null;
                    source = candidate.Name;
                    return true;
            }
        }

        secret = null;
        source = null;
        return false;
    }

    private CredentialResolver Append(Source source)
    {
        if (Need == CredentialNeed.None)
        {
            throw new InvalidOperationException(
                "This resolver declares that no credential is expected; start from new CredentialResolver() to declare sources.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(source.Name);
        return new CredentialResolver(Need, [.. _sources, source]);
    }

    private static Secret? Hold(string? value) => string.IsNullOrWhiteSpace(value) ? null : new Secret(value);

    private enum SourceKind
    {
        Value,
        Environment,
        File
    }

    private readonly record struct Source(SourceKind Kind, string Name, Secret? Value);
}
