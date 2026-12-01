using System.Collections.Concurrent;
using System.Net;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Koan.Packaging.Infrastructure;
using Koan.Packaging.Models;

namespace Koan.Packaging.Services;

internal interface INuGetFeedClient
{
    Task<PublishedPackageInfo?> GetLatestOnTrainAsync(
        string packageId,
        ReleaseTrain train,
        CancellationToken cancellationToken);
}

internal interface IGitProvenanceReader
{
    Task<string> ResolveHeadAsync(CancellationToken cancellationToken);

    Task<GitDiffResult> GetChangedFilesSinceAsync(
        string publishedCommit,
        string headCommit,
        CancellationToken cancellationToken);

    Task<bool> IsStrictAncestorAsync(
        string candidateAncestor,
        string descendant,
        CancellationToken cancellationToken);
}

internal sealed record PublishedPackageInfo(string Version, int Patch, string? CommitSha);

internal sealed record GitDiffResult(bool LineageValid, IReadOnlyList<string> ChangedFiles)
{
    public static GitDiffResult InvalidLineage() => new(false, []);
    public static GitDiffResult Changed(IReadOnlyList<string> files) => new(true, files);
}

internal sealed partial class HttpNuGetFeedClient : INuGetFeedClient, IDisposable
{
    private readonly HttpClient httpClient;
    private readonly bool ownsClient;

    public HttpNuGetFeedClient(HttpClient? httpClient = null)
    {
        ownsClient = httpClient is null;
        this.httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
    }

    public async Task<PublishedPackageInfo?> GetLatestOnTrainAsync(
        string packageId,
        ReleaseTrain train,
        CancellationToken cancellationToken)
    {
        var id = packageId.ToLowerInvariant();
        var indexUri = $"https://api.nuget.org/v3-flatcontainer/{id}/index.json";
        using var indexResponse = await httpClient.GetAsync(indexUri, cancellationToken);
        if (indexResponse.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        if (!indexResponse.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"NuGet index lookup for '{packageId}' returned HTTP {(int)indexResponse.StatusCode}.");
        }

        await using var indexStream = await indexResponse.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(indexStream, cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty("versions", out var versionsElement) ||
            versionsElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? maxVersion = null;
        var maxPatch = -1;
        var prefix = $"{train.Major}.{train.Minor}.";
        foreach (var item in versionsElement.EnumerateArray())
        {
            var raw = item.GetString();
            if (raw is null || !raw.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var tail = raw[prefix.Length..];
            if (tail.Length == 0 || !tail.All(char.IsAsciiDigit)) continue;
            if (int.TryParse(tail, out var patch) && patch > maxPatch)
            {
                maxPatch = patch;
                maxVersion = raw;
            }
        }

        if (maxVersion is null)
        {
            return null;
        }

        var nuspecUri = $"https://api.nuget.org/v3-flatcontainer/{id}/{maxVersion}/{id}.nuspec";
        using var nuspecResponse = await httpClient.GetAsync(nuspecUri, cancellationToken);
        if (nuspecResponse.StatusCode == HttpStatusCode.NotFound)
        {
            return new PublishedPackageInfo(maxVersion, maxPatch, CommitSha: null);
        }
        if (!nuspecResponse.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"NuGet nuspec lookup for '{packageId} {maxVersion}' returned HTTP {(int)nuspecResponse.StatusCode}.");
        }

        var nuspecXml = await nuspecResponse.Content.ReadAsStringAsync(cancellationToken);
        var commit = ExtractCommitFromNuspec(nuspecXml);
        return new PublishedPackageInfo(maxVersion, maxPatch, commit);
    }

    internal static string? ExtractCommitFromNuspec(string nuspecXml)
    {
        var document = XDocument.Parse(nuspecXml);
        var commit = document.Descendants()
            .FirstOrDefault(element => string.Equals(element.Name.LocalName, "repository", StringComparison.OrdinalIgnoreCase))
            ?.Attribute("commit")
            ?.Value
            ?.Trim();
        return !string.IsNullOrWhiteSpace(commit) && CommitRegex().IsMatch(commit) ? commit : null;
    }

    public void Dispose()
    {
        if (ownsClient) httpClient.Dispose();
    }

    [GeneratedRegex("^[0-9a-fA-F]{7,40}$")]
    private static partial Regex CommitRegex();
}

internal sealed class GitProvenanceReader(string repositoryRoot, ProcessRunner processRunner) : IGitProvenanceReader
{
    public Task<string> ResolveHeadAsync(CancellationToken cancellationToken) =>
        processRunner.RequireAsync("git", ["rev-parse", "HEAD"], repositoryRoot, cancellationToken);

    public async Task<GitDiffResult> GetChangedFilesSinceAsync(
        string publishedCommit,
        string headCommit,
        CancellationToken cancellationToken)
    {
        if (string.Equals(publishedCommit, headCommit, StringComparison.OrdinalIgnoreCase))
        {
            return GitDiffResult.Changed([]);
        }

        var ancestorCheck = await processRunner.RunAsync(
            "git",
            ["merge-base", "--is-ancestor", publishedCommit, headCommit],
            repositoryRoot,
            cancellationToken);
        if (ancestorCheck.ExitCode != 0)
        {
            return GitDiffResult.InvalidLineage();
        }

        var output = await processRunner.RequireAsync(
            "git",
            ["diff", "--name-only", $"{publishedCommit}..{headCommit}"],
            repositoryRoot,
            cancellationToken);
        var files = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(path => path.Replace('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return GitDiffResult.Changed(files);
    }

    public async Task<bool> IsStrictAncestorAsync(
        string candidateAncestor,
        string descendant,
        CancellationToken cancellationToken)
    {
        if (string.Equals(candidateAncestor, descendant, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var result = await processRunner.RunAsync(
            "git",
            ["merge-base", "--is-ancestor", candidateAncestor, descendant],
            repositoryRoot,
            cancellationToken);
        return result.ExitCode == 0;
    }
}

internal sealed class ReleasePlanner(
    string repositoryRoot,
    INuGetFeedClient nugetClient,
    IGitProvenanceReader gitReader)
{
    private const int NuGetConcurrency = 16;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly HashSet<string> SharedBuildFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Directory.Build.props",
        "Directory.Build.targets",
        "Directory.Packages.props",
        "global.json",
        "version.json"
    };

    public async Task<ReleasePlan> PlanAsync(
        IReadOnlyCollection<PackageProject> projects,
        bool offline = false,
        string? headShaOverride = null,
        CancellationToken cancellationToken = default)
    {
        var train = ReadRootTrain();
        var graph = new PackageGraph(projects);
        var order = graph.TopologicalOrder(graph.Projects.Select(project => project.PackageId));
        var headCommit = string.IsNullOrWhiteSpace(headShaOverride)
            ? await gitReader.ResolveHeadAsync(cancellationToken)
            : headShaOverride.Trim();

        var published = new ConcurrentDictionary<string, PublishedPackageInfo?>(StringComparer.OrdinalIgnoreCase);
        if (offline)
        {
            foreach (var project in graph.Projects) published[project.PackageId] = null;
        }
        else
        {
            using var gate = new SemaphoreSlim(NuGetConcurrency, NuGetConcurrency);
            await Parallel.ForEachAsync(
                graph.Projects,
                new ParallelOptions { MaxDegreeOfParallelism = NuGetConcurrency, CancellationToken = cancellationToken },
                async (project, ct) =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        published[project.PackageId] = await nugetClient.GetLatestOnTrainAsync(project.PackageId, train, ct);
                    }
                    finally
                    {
                        gate.Release();
                    }
                });
        }

        var diffCache = new ConcurrentDictionary<string, GitDiffResult>(StringComparer.OrdinalIgnoreCase);
        var uniqueCommits = published.Values
            .Where(info => info?.CommitSha is not null)
            .Select(info => info!.CommitSha!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var commit in uniqueCommits)
        {
            diffCache[commit] = await gitReader.GetChangedFilesSinceAsync(commit, headCommit, cancellationToken);
        }

        var ancestorCache = new Dictionary<(string Ancestor, string Descendant), bool>();
        var planned = new Dictionary<string, ReleasePlanPackage>(StringComparer.OrdinalIgnoreCase);
        var orderedResults = new List<ReleasePlanPackage>(order.Count);

        foreach (var packageId in order)
        {
            var project = graph.Project(packageId);
            var publishedInfo = published[packageId];
            var referenceable = !project.PackAsTool &&
                !string.Equals(project.PackageType, "Template", StringComparison.OrdinalIgnoreCase);

            bool publish;
            string version;
            string reason;

            if (publishedInfo is null)
            {
                publish = true;
                version = $"{train.Major}.{train.Minor}.0";
                reason = "initial-train";
            }
            else
            {
                var nextVersion = $"{train.Major}.{train.Minor}.{publishedInfo.Patch + 1}";
                var directReason = EvaluateDirectChange(project, publishedInfo, diffCache);
                if (directReason is not null)
                {
                    publish = true;
                    version = nextVersion;
                    reason = directReason;
                }
                else
                {
                    string? triggerDep = null;
                    foreach (var depId in graph.DependenciesOf(packageId))
                    {
                        var depPlan = planned[depId];
                        if (depPlan.Publish)
                        {
                            triggerDep = depId;
                            break;
                        }

                        if (!string.IsNullOrWhiteSpace(depPlan.PublishedCommit) &&
                            !string.IsNullOrWhiteSpace(publishedInfo.CommitSha) &&
                            !string.Equals(depPlan.PublishedCommit, publishedInfo.CommitSha, StringComparison.OrdinalIgnoreCase))
                        {
                            var pair = (publishedInfo.CommitSha, depPlan.PublishedCommit);
                            if (!ancestorCache.TryGetValue(pair, out var isAhead))
                            {
                                isAhead = await gitReader.IsStrictAncestorAsync(
                                    publishedInfo.CommitSha,
                                    depPlan.PublishedCommit,
                                    cancellationToken);
                                ancestorCache[pair] = isAhead;
                            }

                            if (isAhead)
                            {
                                triggerDep = depId;
                                break;
                            }
                        }
                    }

                    if (triggerDep is not null)
                    {
                        publish = true;
                        version = nextVersion;
                        reason = $"dependency-changed:{triggerDep}";
                    }
                    else
                    {
                        publish = false;
                        version = publishedInfo.Version;
                        reason = "unchanged";
                    }
                }
            }

            var entry = new ReleasePlanPackage(
                project.PackageId,
                project.ProjectPath,
                version,
                publishedInfo?.Version,
                publishedInfo?.CommitSha,
                publish,
                referenceable,
                reason);
            planned[packageId] = entry;
            orderedResults.Add(entry);
        }

        return new ReleasePlan(train.ToString(), headCommit, orderedResults);
    }

    public static string ToJson(ReleasePlan plan) =>
        JsonSerializer.Serialize(plan, JsonOptions);

    public static string ToProps(ReleasePlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<Project>");
        sb.AppendLine("  <!-- Generated by Koan.Packaging plan-release (BUILD-0075). -->");
        foreach (var package in plan.Packages)
        {
            var id = SecurityElement.Escape(package.PackageId);
            var version = SecurityElement.Escape(package.Version);
            sb.Append("  <PropertyGroup Condition=\"'$(PackageId)' == '").Append(id).AppendLine("'\">");
            sb.Append("    <Version>").Append(version).AppendLine("</Version>");
            sb.Append("    <VersionPrefix>").Append(version).AppendLine("</VersionPrefix>");
            sb.Append("    <PackageVersion>").Append(version).AppendLine("</PackageVersion>");
            if (!string.IsNullOrWhiteSpace(package.PublishedVersion))
            {
                var baseline = SecurityElement.Escape(package.PublishedVersion);
                sb.Append("    <KoanPublishedBaselineVersion>").Append(baseline).AppendLine("</KoanPublishedBaselineVersion>");
            }
            sb.AppendLine("  </PropertyGroup>");
        }
        sb.AppendLine("</Project>");
        return sb.ToString().TrimEnd();
    }

    public static string ToMarkdown(ReleasePlan plan)
    {
        var publishing = plan.Packages.Where(package => package.Publish).ToArray();
        var unchanged = plan.Packages.Count - publishing.Length;
        var sb = new StringBuilder();
        sb.AppendLine($"## Koan Release `{plan.Train}`");
        sb.AppendLine();
        sb.AppendLine($"- **Head commit:** `{plan.HeadCommit}`");
        sb.AppendLine($"- **Inventory:** {plan.Packages.Count} package(s) ({publishing.Length} publishing, {unchanged} unchanged)");
        sb.AppendLine();

        if (publishing.Length == 0)
        {
            sb.AppendLine("No packages changed since the published train.");
            return sb.ToString().TrimEnd();
        }

        sb.AppendLine("| Package | Current on NuGet | Planned Version | Reason |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var package in publishing)
        {
            var current = string.IsNullOrWhiteSpace(package.PublishedVersion) ? "_none_" : $"`{package.PublishedVersion}`";
            sb.AppendLine($"| `{package.PackageId}` | {current} | `{package.Version}` | `{package.Reason}` |");
        }

        return sb.ToString().TrimEnd();
    }

    private string? EvaluateDirectChange(
        PackageProject project,
        PublishedPackageInfo publishedInfo,
        ConcurrentDictionary<string, GitDiffResult> diffCache)
    {
        if (string.IsNullOrWhiteSpace(publishedInfo.CommitSha))
        {
            return "commit-lineage-changed";
        }

        var diff = diffCache[publishedInfo.CommitSha];
        if (!diff.LineageValid)
        {
            return "commit-lineage-changed";
        }

        var projectPrefix = Path.GetRelativePath(repositoryRoot, project.ProjectDirectory)
            .Replace('\\', '/')
            .TrimEnd('/') + "/";
        var extraGenerators = string.Equals(project.PackageId, PackagingConstants.CorePackageId, StringComparison.OrdinalIgnoreCase);
        var embedsOutcomes = string.Equals(project.PackageId, PackagingConstants.Outcomes.EmbeddingPackageId, StringComparison.OrdinalIgnoreCase);

        // Git reports '/'-separated paths; a provider that hands back '\'-separated ones must not slip past the prefix checks.
        var changedFiles = diff.ChangedFiles.Select(static changed => changed.Replace('\\', '/')).ToArray();

        foreach (var file in changedFiles)
        {
            if (SharedBuildFiles.Contains(file) || file.StartsWith("build/", StringComparison.OrdinalIgnoreCase))
            {
                return "shared-build-changed";
            }
        }

        foreach (var file in changedFiles)
        {
            if (file.StartsWith(projectPrefix, StringComparison.OrdinalIgnoreCase) ||
                (extraGenerators && file.StartsWith("src/Koan.Core.Registry.Generators/", StringComparison.OrdinalIgnoreCase)) ||
                (embedsOutcomes && string.Equals(file, PackagingConstants.Outcomes.GeneratedPath, StringComparison.OrdinalIgnoreCase)))
            {
                return "source-changed";
            }
        }

        return null;
    }

    private ReleaseTrain ReadRootTrain()
    {
        var path = Path.Combine(repositoryRoot, ReleaseTrain.FileName);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"The repository root has no '{ReleaseTrain.FileName}' release-train authority.");
        }

        return ReleaseTrain.ParseJson(File.ReadAllText(path));
    }
}
