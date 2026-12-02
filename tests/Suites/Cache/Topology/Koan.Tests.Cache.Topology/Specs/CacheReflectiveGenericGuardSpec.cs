namespace Koan.Tests.Cache.Topology.Specs;

/// <summary>
/// ARCH-0150 static guard for Koan.Cache (v2.1 WP-S3): no <c>MakeGenericMethod</c> / <c>MakeGenericType</c> may close a
/// generic over an Entity key type or any value type, because NativeAOT has no native code for an instantiation it did not
/// compile. <c>CacheRepositoryDecorator</c> builds <c>CachedRepository&lt;TEntity, TKey&gt;</c> and
/// <c>EntityCacheEvictionCoordinator</c> resolves the routed repository through the Entity's generated operations
/// (<c>EntityShape.Accept</c> / <c>GetRepositoryUntyped</c>). Koan.Cache keeps no reflective generic site at all.
/// Revert proof: restoring either key close fails this spec.
/// </summary>
public sealed class CacheReflectiveGenericGuardSpec
{
    private const string MakeGenericMethodCall = "MakeGenericMethod(";
    private const string MakeGenericTypeCall = "MakeGenericType(";

    private sealed record AllowedSite(string File, string Fragment, string Reason);

    private static readonly AllowedSite[] Allowlist = [];

    [Fact]
    public void Cache_closes_no_generic_over_a_key_or_value_type_at_run_time()
    {
        var root = SourceRoot("Koan.Cache");
        var used = new HashSet<AllowedSite>();
        var violations = new List<string>();

        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal))
                continue;

            var lines = File.ReadAllLines(path);
            for (var index = 0; index < lines.Length; index++)
            {
                var line = lines[index];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                if (!line.Contains(MakeGenericMethodCall, StringComparison.Ordinal) &&
                    !line.Contains(MakeGenericTypeCall, StringComparison.Ordinal))
                    continue;

                var site = Allowlist.FirstOrDefault(allowed =>
                    allowed.File == relative && line.Contains(allowed.Fragment, StringComparison.Ordinal));
                if (site is null)
                {
                    violations.Add($"{relative}:{index + 1}: {line.Trim()}");
                    continue;
                }

                used.Add(site);
            }
        }

        violations.Should().BeEmpty(
            "a closed generic over a key or value type has no native code under NativeAOT; route it through the Entity's " +
            "generated operations (EntityShape.Accept / GetRepositoryUntyped) or justify a reference-type-only site in this " +
            "allowlist (ARCH-0150)");
        Allowlist.Except(used).Select(static site => $"{site.File}: {site.Fragment}").Should().BeEmpty(
            "an allowlist entry whose site is gone must be removed, so the list stays the exact inventory");
    }

    // [CallerFilePath] is baked at compile time, the only reliable anchor when test output is redirected outside the repo.
    private static string SourceRoot(string project, [System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(sourceFile)!, Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            if (string.IsNullOrEmpty(start)) continue;
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Koan.sln")))
                    return Path.Combine(directory.FullName, "src", project);
            }
        }

        throw new InvalidOperationException("The Koan repository root (Koan.sln) was not found from the spec source or test output.");
    }
}
