using System.Net.Sockets;
using Koan.AI.Cli;
using Koan.AI.Testing;
using Koan.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connectors.Testing;

/// <summary>
/// A file named as a vendor's CLI in its own temporary directory, so the executable resolves without a real CLI on the
/// machine; a scripted runner answers for it. The directory is removed on dispose.
/// </summary>
public sealed class CliPlaceholder : IDisposable
{
    private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "koan-cli-" + Guid.NewGuid().ToString("N"));

    /// <summary>A placeholder for the executable <paramref name="name"/> (<c>claude</c>, <c>codex</c>).</summary>
    public CliPlaceholder(string name)
    {
        Directory.CreateDirectory(_directory);
        Path = System.IO.Path.Combine(_directory, OperatingSystem.IsWindows() ? name + ".exe" : name);
        File.WriteAllBytes(Path, "not-a-real-cli"u8.ToArray());
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>The executable's full path, for the adapter's executable setting.</summary>
    public string Path { get; }

    /// <inheritdoc />
    public void Dispose() => CliHome.Remove(_directory);
}

/// <summary>
/// A temporary directory standing in for the user's home for as long as it lives, so a CLI's sign-in is what a spec
/// writes there and never the machine's. The home variable is the process's: specs that use it run one at a time.
/// </summary>
public sealed class CliHome : IDisposable
{
    private static readonly string Variable = OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";

    private readonly string? _saved = Environment.GetEnvironmentVariable(Variable);

    /// <summary>An empty home: no CLI is signed in.</summary>
    public CliHome()
    {
        Directory.CreateDirectory(Path);
        Environment.SetEnvironmentVariable(Variable, Path);
    }

    /// <summary>The home directory.</summary>
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "koan-cli-home-" + Guid.NewGuid().ToString("N"));

    /// <summary>Writes the sign-in file <paramref name="relative"/> (a path under the home, as the adapter's profile
    /// declares it after <c>~/</c>).</summary>
    public void SignIn(string relative)
    {
        var file = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{}");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Variable, _saved);
        Remove(Path);
    }

    internal static void Remove(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// Core's conformance class in the form a CLI adapter derives (Ai§9, register RA23). A CLI's route is an executable,
/// not an address, so the fixture maps the loopback port onto the executable: the adapter's executable setting names a
/// placeholder file, and the runner that starts it connects to the port first. Where nothing listens the start fails
/// as a missing process would, and the probe answers Unreachable; where something accepts, the process answers
/// <c>--version</c> at once. The CLI is signed in by its own sign-in file in a temporary home, so the machine's real
/// sign-in never counts and no real CLI runs.
/// </summary>
/// <param name="executable">The vendor's executable name, such as <c>claude</c>.</param>
/// <param name="signIn">One of the adapter's sign-in files, as a path under the home.</param>
public abstract class AiCliConformance(string executable, string signIn) : AdapterConformance, IDisposable
{
    private readonly CliPlaceholder _executable = new(executable);
    private readonly CliHome _home = SignedIn(signIn);

    /// <summary>
    /// Names <paramref name="executable"/> as the adapter's executable, elects its source, and gives
    /// <paramref name="credential"/> as the vendor's configured key. A cloud source that shares the key is pointed at
    /// <paramref name="port"/>, so it does not reach the vendor.
    /// </summary>
    protected abstract void Configure(KoanIntegrationHost.Builder host, string executable, int port, string credential);

    /// <inheritdoc />
    protected sealed override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
    {
        Configure(host, _executable.Path, port, credential);
        host.ConfigureServices(services => services.AddSingleton<ICliProcessRunner>(new PortRunner(port)));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _home.Dispose();
        _executable.Dispose();
    }

    private static CliHome SignedIn(string signIn)
    {
        var home = new CliHome();
        home.SignIn(signIn);
        return home;
    }

    // The executable "is" the port: a refused connection is a process that cannot start.
    private sealed class PortRunner(int port) : ICliProcessRunner
    {
        private readonly ScriptedCliRunner _answers = new(new CliScript(0, "1.0.0"));

        public async Task<CliProcess> Start(CliProcessRequest request, CancellationToken ct = default)
        {
            using (var client = new TcpClient())
            {
                await client.ConnectAsync("127.0.0.1", port, ct);
            }

            return await _answers.Start(request, ct);
        }
    }
}
