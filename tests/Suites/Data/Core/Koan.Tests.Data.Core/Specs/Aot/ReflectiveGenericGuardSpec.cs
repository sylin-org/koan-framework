namespace Koan.Tests.Data.Core.Specs.Aot;

/// <summary>
/// ARCH-0150 static guard for Koan.Data.Core: no <c>MakeGenericMethod</c> / <c>MakeGenericType</c> may close a generic over
/// an Entity key type or any value type, because NativeAOT has no native code for an instantiation it did not compile.
/// Every remaining site is listed here with why it is safe (a closed generic over reference types alone shares canonical
/// <c>System.__Canon</c> code, or the site is refused without dynamic code). A new site fails this spec until it is routed
/// through the Entity's generated operations (<c>EntityShape.KeyErased</c> / <c>EntityShape.Accept</c>) or justified here.
/// The runtime proof is <c>scripts/aot-verify.ps1</c>; scripts/aot-lint.ps1 enforces the same rule across src/.
/// </summary>
public sealed class ReflectiveGenericGuardSpec
{
    private const string MakeGenericMethodCall = "MakeGenericMethod(";
    private const string MakeGenericTypeCall = "MakeGenericType(";

    private sealed record AllowedSite(string File, string Fragment, string Reason, string? RequiredGuard = null);

    private static readonly AllowedSite[] Allowlist =
    [
        new("Composition/DataApplicationManifest.cs",
            "typeof(DataEntityRootAccessor<>).MakeGenericType(root)",
            "Closed over the Entity root type alone (a reference type), and only for a string key."),
        new("Lexical/LexicalRoutes.cs",
            ".MakeGenericMethod(type)",
            "ResolveProviderOf<TEntity> is closed over the Entity type alone (a reference type)."),
        new("Mapping/Runtime/StructuredValuePlan.cs",
            "typeof(List<>).MakeGenericType(element)",
            "Reached only for a reference-type element; value-type elements take MaterializeValueCollection.",
            RequiredGuard: "if (element.IsValueType) return MaterializeValueCollection(effective, element, converted);"),
        new("Mapping/Runtime/StructuredValuePlan.cs",
            "typeof(IEnumerable<>).MakeGenericType(element)",
            "Reached only for a reference-type element; value-type elements take MaterializeValueCollection.",
            RequiredGuard: "if (element.IsValueType) return MaterializeValueCollection(effective, element, converted);"),
        new("Model/EntityShape.cs",
            "typeof(EntityShape<>).MakeGenericType(entityType)",
            "Closed over the Entity type alone (a reference type)."),
        new("Model/EntityShape.cs",
            "typeof(EntityOperations<,>).MakeGenericType(typeof(TEntity), KeyType)",
            "The reflective fallback for an Entity the registry generator did not see; a value-type key without dynamic " +
            "code is refused first with the missing generator wiring.",
            RequiredGuard: "RefuseReflectiveOperations(typeof(TEntity), KeyType, RuntimeFeature.IsDynamicCodeSupported)"),
        new("Polymorphism/EntityJsonConverter.cs",
            "typeof(EntityPolymorphicConverter<>).MakeGenericType(typeToConvert)",
            "Closed over an Entity family type alone (a reference type)."),
    ];

    [Fact]
    public void Data_Core_closes_no_generic_over_a_key_or_value_type_at_run_time()
    {
        var root = DataCoreSourceRoot();
        var used = new HashSet<AllowedSite>();
        var violations = new List<string>();

        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal))
                continue;

            var lines = File.ReadAllLines(path);
            var source = string.Join('\n', lines);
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

                if (site.RequiredGuard is { } guard && !source.Contains(guard, StringComparison.Ordinal))
                {
                    violations.Add($"{relative}:{index + 1}: allowlisted only behind '{guard}', which is gone.");
                    continue;
                }

                used.Add(site);
            }
        }

        violations.Should().BeEmpty(
            "a closed generic over a key or value type has no native code under NativeAOT; route it through the Entity's " +
            "generated operations (EntityShape.KeyErased / EntityShape.Accept) or justify a reference-type-only site in " +
            "this allowlist (ARCH-0150)");
        Allowlist.Except(used).Select(static site => $"{site.File}: {site.Fragment}").Should().BeEmpty(
            "an allowlist entry whose site is gone must be removed, so the list stays the exact inventory");
    }

    // [CallerFilePath] is baked at compile time, which is the only reliable anchor: on Windows the test output is
    // redirected outside the repository (tests/Directory.Build.props), so walking up from the assembly finds nothing.
    private static string DataCoreSourceRoot([System.Runtime.CompilerServices.CallerFilePath] string sourceFile = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(sourceFile)!, Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            if (string.IsNullOrEmpty(start)) continue;
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Koan.sln")))
                    return Path.Combine(directory.FullName, "src", "Koan.Data.Core");
            }
        }

        throw new InvalidOperationException("The Koan repository root (Koan.sln) was not found from the spec source or test output.");
    }
}
