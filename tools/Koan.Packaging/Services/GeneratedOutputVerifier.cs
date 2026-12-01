namespace Koan.Packaging.Services;

internal sealed class GeneratedOutputVerifier(string repositoryRoot)
{
    public void RequireMatch(string repositoryPath, string generatedContent)
    {
        var fullPath = Path.GetFullPath(Path.Combine(repositoryRoot, repositoryPath));
        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException(
                $"Generated product output '{repositoryPath}' is missing. Run: " +
                "dotnet run --project tools/Koan.Packaging -- product-surface " +
                "--markdown docs/reference/product-surface.md");
        }

        var expected = generatedContent.TrimEnd() + Environment.NewLine;
        var actual = File.ReadAllText(fullPath);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Generated product output '{repositoryPath}' is stale. Run: " +
                "dotnet run --project tools/Koan.Packaging -- product-surface " +
                "--markdown docs/reference/product-surface.md");
        }
    }

    /// <summary>
    /// Verifies an LF-canonical generated output. Line endings are normalized before comparison so a
    /// checkout that converts LF to CRLF (core.autocrlf) is not reported as stale.
    /// </summary>
    public void RequireMatch(string repositoryPath, string generatedContent, string regenerateCommand)
    {
        var fullPath = Path.GetFullPath(Path.Combine(repositoryRoot, repositoryPath));
        if (!File.Exists(fullPath))
        {
            throw new InvalidOperationException(
                $"Generated output '{repositoryPath}' is missing. Run: {regenerateCommand}");
        }

        var expected = NormalizeLineEndings(generatedContent).TrimEnd() + "\n";
        var actual = NormalizeLineEndings(File.ReadAllText(fullPath));
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Generated output '{repositoryPath}' is stale. Run: {regenerateCommand}");
        }
    }

    private static string NormalizeLineEndings(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal);
}
