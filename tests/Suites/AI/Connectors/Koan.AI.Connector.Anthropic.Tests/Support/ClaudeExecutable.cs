namespace Koan.AI.Connector.Anthropic.Tests.Support;

/// <summary>
/// A file named <c>claude</c> in its own temporary directory, so the executable resolves without a real CLI on the
/// machine; a scripted runner answers for it. The directory is removed on dispose.
/// </summary>
internal sealed class ClaudeExecutable : IDisposable
{
    private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "koan-claude-" + Guid.NewGuid().ToString("N"));

    public ClaudeExecutable()
    {
        Directory.CreateDirectory(_directory);
        Path = System.IO.Path.Combine(_directory, OperatingSystem.IsWindows() ? "claude.exe" : "claude");
        File.WriteAllBytes(Path, "not-a-real-claude"u8.ToArray());
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>The executable's full path, for <c>Koan:Ai:AnthropicCli:Executable</c>.</summary>
    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
