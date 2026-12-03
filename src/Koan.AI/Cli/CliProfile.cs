namespace Koan.AI.Cli;

/// <summary>
/// What a CLI adapter declares about its vendor's executable (Ai§5 CLI sub-layer): where its installers put it, beyond
/// <c>PATH</c> and the usual user directories, and what shows it is signed in. Data only; the sub-layer's resolver and
/// readiness probe read it and know no vendor.
/// </summary>
public sealed record CliProfile
{
    /// <summary>
    /// Install directories searched after <c>PATH</c> and the usual user directories. A path may start with <c>~</c>
    /// (the user's home), name environment variables (<c>%LOCALAPPDATA%</c>), and use <c>*</c> in a segment to match
    /// directories, newest name first. A directory that does not exist on this machine is skipped.
    /// </summary>
    public IReadOnlyList<string> SearchDirectories { get; init; } = [];

    /// <summary>Files or directories (same path forms) whose presence shows the CLI is signed in.</summary>
    public IReadOnlyList<string> AuthFiles { get; init; } = [];

    /// <summary>Environment variables whose presence signs the CLI in: in this process's environment, or in the
    /// environment the adapter passes the child.</summary>
    public IReadOnlyList<string> AuthVariables { get; init; } = [];
}
