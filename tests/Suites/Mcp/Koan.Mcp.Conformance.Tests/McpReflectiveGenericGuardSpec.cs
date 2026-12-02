namespace Koan.Mcp.Conformance.Tests;

/// <summary>
/// ARCH-0150 static guard for Koan.Mcp (v2.1 WP-S3): no <c>MakeGenericMethod</c> / <c>MakeGenericType</c> may close a generic
/// over an Entity key type or any value type, because NativeAOT has no native code for an instantiation it did not compile.
/// The domain-verb dispatch (<c>EndpointToolExecutor</c>), the AI-work entity load (<c>McpAiWorkExecutor</c>), and the JSON
/// Patch payload (<c>RequestTranslator</c>) reach <c>(TEntity, TKey)</c> through <c>EntityShape.Accept</c> instead. Every
/// remaining site is listed with why it is safe (closed over the Entity type alone, a reference type, which shares canonical
/// <c>System.__Canon</c> code). Revert proof: restoring any of the three key closes fails this spec.
/// </summary>
public sealed class McpReflectiveGenericGuardSpec
{
    private const string MakeGenericMethodCall = "MakeGenericMethod(";
    private const string MakeGenericTypeCall = "MakeGenericType(";
    private const string EntityOnly = "Closed over the Entity type alone (a reference type: every Entity is a class).";

    private sealed record AllowedSite(string File, string Fragment, string Reason);

    private static readonly AllowedSite[] Allowlist =
    [
        new("Execution/EndpointToolExecutor.cs", "typeof(IEntityEndpointService<>).MakeGenericType(registration.EntityType)", EntityOnly),
        new("Execution/EndpointToolExecutor.cs", ".MakeGenericMethod(registration.EntityType)", EntityOnly),
        new("Execution/RequestTranslator.cs", "typeof(EntityUpsertRequest<>).MakeGenericType(registration.EntityType)", EntityOnly),
        new("Execution/RequestTranslator.cs", "typeof(EntityUpsertManyRequest<>).MakeGenericType(registration.EntityType)", EntityOnly),
        new("Execution/RequestTranslator.cs", "typeof(EntityPatchRequest<>).MakeGenericType(registration.EntityType)", EntityOnly),
        new("Execution/RequestTranslator.cs", "typeof(EntityTransitionRequest<>).MakeGenericType(registration.EntityType)", EntityOnly),
        new("Execution/RequestTranslator.cs", "typeof(List<>).MakeGenericType(entityType)", EntityOnly),
    ];

    [Fact]
    public void Mcp_closes_no_generic_over_a_key_or_value_type_at_run_time()
    {
        var root = SourceRoot("Koan.Mcp");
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
