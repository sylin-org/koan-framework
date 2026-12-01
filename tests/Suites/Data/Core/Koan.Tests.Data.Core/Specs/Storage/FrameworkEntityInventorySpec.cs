using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Koan.Tests.Data.Core.Specs.StorageOverlays;

/// <summary>
/// DATA-0183 rule 2 (trap 2, risk R8): a source's Layout or ReadOnly setting must never reshape a Koan package's own
/// infrastructure, so every concrete Entity declared under <c>src/</c> carries <c>[FrameworkEntity]</c>. A new framework
/// Entity without the mark fails here instead of being captured silently by a source overlay.
/// </summary>
public sealed class FrameworkEntityInventorySpec
{
    private const string FrameworkEntityMark = "[FrameworkEntity]";

    /// <summary>The application base types a Koan package declares for applications to derive from.</summary>
    private static readonly HashSet<string> ApplicationBases = new(StringComparer.Ordinal)
    {
        "StorageEntity",
        "MediaEntity",
        "CanonEntity"
    };

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin",
        "obj",
        "artifacts",
        "TestResults",
        "node_modules"
    };

    // A type declaration whose base list begins with Entity, Entity<TKey> or StorageEntity. The colon must follow the
    // type name (and its type parameters) directly, so a `where T : Entity` constraint is not a declaration.
    private static readonly Regex EntityDeclaration = new(
        @"^[ \t]*(?<modifiers>(?:(?:public|internal|protected|private|sealed|abstract|static|partial|file)\s+)*)(?:class|record)\s+(?<name>\w+)(?:<[^>\r\n]*>)?\s*:\s*(?:Entity|StorageEntity)\b",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    [Fact]
    public void Every_concrete_framework_entity_under_src_is_marked()
    {
        var src = Path.Combine(RepositoryRoot(), "src");
        var declarations = new List<string>();
        var unmarked = new List<string>();

        foreach (var file in SourceFiles(src))
        {
            var text = File.ReadAllText(file);
            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var index = 0; index < lines.Length; index++)
            {
                var match = EntityDeclaration.Match(lines[index]);
                if (!match.Success) continue;
                if (match.Groups["modifiers"].Value.Contains("abstract", StringComparison.Ordinal)) continue;
                var name = match.Groups["name"].Value;
                if (ApplicationBases.Contains(name)) continue;

                var location = $"{Path.GetRelativePath(src, file)}:{index + 1} {name}";
                declarations.Add(location);
                if (!IsMarked(lines, index)) unmarked.Add(location);
            }
        }

        declarations.Should().NotBeEmpty("the scan must find the framework entities it guards");
        unmarked.Should().BeEmpty(
            "every concrete Entity a Koan package declares is infrastructure a source overlay must not reshape; " +
            "add [FrameworkEntity] (Koan.Data.Abstractions.Annotations) to each");
    }

    /// <summary>True when the declaration's own attribute and documentation block holds the mark.</summary>
    private static bool IsMarked(string[] lines, int declaration)
    {
        for (var index = declaration - 1; index >= 0; index--)
        {
            var line = lines[index].Trim();
            if (line.StartsWith("//", StringComparison.Ordinal)) continue;
            if (line == FrameworkEntityMark) return true;
            if (line.Length == 0 || line.EndsWith('}') || line.EndsWith('{') || line.EndsWith(';'))
                return false;
        }

        return false;
    }

    private static IEnumerable<string> SourceFiles(string directory)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.cs"))
            yield return file;
        foreach (var child in Directory.EnumerateDirectories(directory))
        {
            if (IgnoredDirectories.Contains(Path.GetFileName(child))) continue;
            foreach (var file in SourceFiles(child))
                yield return file;
        }
    }

    // Test output lands under %TEMP% on Windows (tests/Directory.Build.props), so the walk starts from this source file,
    // whose path [CallerFilePath] bakes in at compile time. tests/ carries its own Directory.Build.props, so the root is
    // the one that also holds src/Koan.Data.Core.
    private static string RepositoryRoot([CallerFilePath] string sourceFile = "")
    {
        var start = Path.GetDirectoryName(sourceFile);
        if (!string.IsNullOrEmpty(start))
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")) &&
                    Directory.Exists(Path.Combine(directory.FullName, "src", "Koan.Data.Core")))
                    return directory.FullName;
        throw new InvalidOperationException($"The repository root (Directory.Build.props) was not found above {sourceFile}.");
    }
}
