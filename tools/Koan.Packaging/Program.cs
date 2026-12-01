using System.Text.Json;
using Koan.Packaging.Infrastructure;
using Koan.Packaging.Models;
using Koan.Packaging.Services;

return await PackagingProgram.RunAsync(args);

internal static class PackagingProgram
{
    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            var cancellationToken = CancellationToken.None;
            var root = FindRepositoryRoot(Environment.CurrentDirectory);
            var processRunner = new ProcessRunner();
            var repository = new RepositoryInspector(root, processRunner);
            var productSurfaceCompiler = new ProductSurfaceCompiler(root);
            var generatedOutputVerifier = new GeneratedOutputVerifier(root);
            var packageQualityCompiler = new PackageQualityCompiler(root);
            var outcomeManifestCompiler = new OutcomeManifestCompiler(root);
            var command = args.FirstOrDefault()?.ToLowerInvariant() ?? "help";
            var options = CommandOptions.Parse(args.Skip(1));

            switch (command)
            {
                case "quality":
                {
                    var packages = await repository.DiscoverPackagesAsync(cancellationToken);
                    var report = packageQualityCompiler.Compile(packages);
                    await WriteOutputAsync(
                        options.Value("output"),
                        PackageQualityCompiler.ToJson(report).TrimEnd(),
                        cancellationToken);
                    var markdown = options.Value("markdown");
                    if (markdown is not null)
                    {
                        await WriteOutputAsync(
                            markdown,
                            PackageQualityCompiler.ToMarkdown(report).TrimEnd(),
                            cancellationToken);
                    }

                    Console.WriteLine(
                        $"quality    {report.Summary.Packages} package(s), " +
                        $"{report.Summary.RepairRequired} repair, " +
                        $"{report.Summary.ReviewRequired} review, " +
                        $"{report.Summary.StructurallyReady} structurally ready");
                    return 0;
                }
                case "product-surface":
                {
                    var packages = await repository.DiscoverPackagesAsync(cancellationToken);
                    var surface = await productSurfaceCompiler.CompileAsync(packages, cancellationToken);
                    var markdownContent = ProductSurfaceCompiler.ToMarkdown(surface).TrimEnd();
                    if (options.Has("check"))
                    {
                        if (options.Has("output") || options.Has("markdown"))
                        {
                            throw new InvalidOperationException(
                                "product-surface --check uses the canonical generated paths and cannot write outputs.");
                        }
                        generatedOutputVerifier.RequireMatch(
                            PackagingConstants.ProductSurface.GeneratedMarkdownPath,
                            markdownContent);
                    }
                    else
                    {
                        var output = options.Value("output");
                        var markdown = options.Value("markdown");
                        if (output is not null || markdown is null)
                        {
                            await WriteOutputAsync(
                                output,
                                ProductSurfaceCompiler.ToJson(surface).TrimEnd(),
                                cancellationToken);
                        }
                        if (markdown is not null)
                        {
                            await WriteOutputAsync(markdown, markdownContent, cancellationToken);
                        }
                    }

                    Console.WriteLine(
                        $"surface    {surface.Claims.Count} claim(s), {surface.Packages.Count} package(s)" +
                        (options.Has("check") ? ", generated outputs current" : string.Empty));
                    return 0;
                }
                case PackagingConstants.Outcomes.Command:
                {
                    var packages = await repository.DiscoverPackagesAsync(cancellationToken);
                    var manifest = outcomeManifestCompiler.Compile(
                        packages.Select(package => package.PackageId).ToArray());
                    var json = OutcomeManifestCompiler.ToJson(manifest);
                    if (options.Has("check"))
                    {
                        if (options.Has("output"))
                        {
                            throw new InvalidOperationException(
                                "outcomes --check uses the canonical generated path and cannot write outputs.");
                        }
                        generatedOutputVerifier.RequireMatch(
                            PackagingConstants.Outcomes.GeneratedPath,
                            json,
                            PackagingConstants.Outcomes.RegenerateCommand);
                    }
                    else
                    {
                        var output = options.Value("output");
                        if (output is null)
                        {
                            Console.Write(json);
                        }
                        else
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                            await File.WriteAllTextAsync(output, json, cancellationToken);
                        }
                    }

                    Console.WriteLine(
                        $"outcomes   {manifest.Intents.Count} intent(s), {manifest.Recipes.Count} recipe(s)" +
                        (options.Has("check") ? ", generated outputs current" : string.Empty));
                    return 0;
                }
                case "inventory":
                {
                    var packages = await repository.DiscoverPackagesAsync(cancellationToken);
                    var json = JsonSerializer.Serialize(
                        packages,
                        new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
                    await WriteOutputAsync(options.Value("output"), json, cancellationToken);
                    Console.WriteLine($"inventory  {packages.Count} package project(s)");
                    return 0;
                }
                case "plan-release":
                {
                    var inventoryPath = options.Value("inventory");
                    var outputPath = options.Value("output");
                    var propsPath = options.Value("props");
                    var markdownPath = options.Value("markdown");
                    var headSha = options.Value("head-sha");
                    var offline = options.Has("offline");

                    IReadOnlyCollection<PackageProject> packages;
                    if (!string.IsNullOrWhiteSpace(inventoryPath))
                    {
                        var resolvedInventory = Path.GetFullPath(inventoryPath);
                        if (!File.Exists(resolvedInventory))
                            throw new InvalidOperationException($"Package inventory '{resolvedInventory}' does not exist.");
                        packages = JsonSerializer.Deserialize<PackageProject[]>(
                            await File.ReadAllTextAsync(resolvedInventory, cancellationToken),
                            new JsonSerializerOptions(JsonSerializerDefaults.Web))
                            ?? throw new InvalidOperationException($"Package inventory '{resolvedInventory}' is empty.");
                    }
                    else
                    {
                        packages = await repository.DiscoverPackagesAsync(cancellationToken);
                    }

                    using var feedClient = new HttpNuGetFeedClient();
                    var gitReader = new GitProvenanceReader(root, processRunner);
                    var planner = new ReleasePlanner(root, feedClient, gitReader);
                    var plan = await planner.PlanAsync(packages, offline: offline, headShaOverride: headSha, cancellationToken: cancellationToken);

                    foreach (var pkg in plan.Packages)
                    {
                        var marker = pkg.Publish ? "new" : "published";
                        Console.WriteLine($"PLAN|{pkg.PackageId}|{pkg.Version}|{marker}|{pkg.Reason}");
                    }

                    await WriteOutputAsync(outputPath, ReleasePlanner.ToJson(plan), cancellationToken);
                    if (!string.IsNullOrWhiteSpace(propsPath))
                    {
                        await WriteOutputAsync(propsPath, ReleasePlanner.ToProps(plan), cancellationToken);
                    }
                    if (!string.IsNullOrWhiteSpace(markdownPath))
                    {
                        await WriteOutputAsync(markdownPath, ReleasePlanner.ToMarkdown(plan), cancellationToken);
                    }

                    var publishing = plan.Packages.Where(pkg => pkg.Publish).ToArray();
                    Console.WriteLine($"RELEASE-PLAN|train={plan.Train}|inventory={plan.Packages.Count}|publish={publishing.Length}");
                    foreach (var pkg in publishing)
                    {
                        Console.WriteLine($"RELEASE-PLAN|PUBLISH|{pkg.PackageId}|{pkg.Version}|{pkg.Reason}");
                    }
                    return 0;
                }
                case "help":
                case "--help":
                case "-h":
                    PrintHelp();
                    return 0;
                default:
                    throw new InvalidOperationException($"Unknown command '{command}'. Run with 'help' for supported commands.");
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"error  {exception.Message}");
            return 1;
        }
    }

    private static void PrintHelp() => Console.WriteLine("""
        Koan package inventory

          inventory       [--output PATH]
          plan-release    [--inventory PATH] [--output PATH] [--props PATH] [--markdown PATH] [--head-sha SHA] [--offline]
          quality         [--output PATH] [--markdown PATH]
          product-surface [--output PATH] [--markdown PATH] [--check]
          outcomes        [--output PATH] [--check]
        """);

    private static async Task WriteOutputAsync(string? path, string content, CancellationToken cancellationToken)
    {
        if (path is null)
        {
            Console.WriteLine(content);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllTextAsync(path, content + Environment.NewLine, cancellationToken);
    }

    internal static string FindRepositoryRoot(string start)
    {
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            var gitPath = Path.Combine(directory.FullName, ".git");
            if (Directory.Exists(gitPath) || File.Exists(gitPath)) return directory.FullName;
        }

        throw new InvalidOperationException("Run Koan.Packaging from inside the Koan repository.");
    }
}

internal sealed class CommandOptions
{
    private readonly Dictionary<string, string?> values = new(StringComparer.OrdinalIgnoreCase);

    public static CommandOptions Parse(IEnumerable<string> arguments)
    {
        var result = new CommandOptions();
        var input = arguments.ToArray();
        for (var index = 0; index < input.Length; index++)
        {
            var argument = input[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal))
                throw new InvalidOperationException($"Unexpected argument '{argument}'.");

            var name = argument[2..];
            string? value = null;
            if (index + 1 < input.Length && !input[index + 1].StartsWith("--", StringComparison.Ordinal))
                value = input[++index];
            result.values[name] = value;
        }

        return result;
    }

    public string? Value(string name) => values.GetValueOrDefault(name);
    public bool Has(string name) => values.ContainsKey(name);

}
