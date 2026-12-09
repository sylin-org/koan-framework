using Koan.Packaging.Infrastructure;
using Koan.Packaging.Models;
using Koan.Packaging.Services;
using Xunit;

namespace Koan.Packaging.Policy.Tests;

public sealed class ReleasePlannerTests : IDisposable
{
    private const string HeadSha = "1111111111111111111111111111111111111111";
    private const string ParentSha = "0000000000000000000000000000000000000000";

    private readonly string root = Path.Combine(
        Path.GetTempPath(),
        "koan-release-planner-tests",
        Guid.NewGuid().ToString("N"));

    public ReleasePlannerTests()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, ReleaseTrain.FileName), """
            {
              "version": "2.0"
            }
            """ + Environment.NewLine);
    }

    [Fact]
    public async Task InitialTrainPlansAllPackagesAtPatchZero()
    {
        var projects = SampleProjects();
        var planner = new ReleasePlanner(
            root,
            new FakeNuGetFeedClient(),
            new FakeGitProvenanceReader(HeadSha));

        var plan = await planner.Plan(projects, cancellationToken: CancellationToken.None);

        Assert.Equal("2.0", plan.Train);
        Assert.Equal(HeadSha, plan.HeadCommit);
        Assert.Equal(4, plan.Packages.Count);
        Assert.All(plan.Packages, pkg =>
        {
            Assert.True(pkg.Publish);
            Assert.Equal("2.0.0", pkg.Version);
            Assert.Null(pkg.PublishedVersion);
            Assert.Equal("initial-train", pkg.Reason);
        });
        Assert.False(plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.Templates").Referenceable);
        Assert.True(plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.Core").Referenceable);
    }

    [Fact]
    public async Task LeafOnlyChangePlansOnlyTheChangedLeafPackage()
    {
        var projects = SampleProjects();
        var feed = new FakeNuGetFeedClient
        {
            ["Sylin.Koan.Core"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.Web"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.AI.Connector.ComfyUi"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.Templates"] = new("2.0.0", 0, ParentSha)
        };
        var git = new FakeGitProvenanceReader(HeadSha)
        {
            Diffs = { [ParentSha] = GitDiffResult.Changed(["src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs"]) }
        };

        var plan = await new ReleasePlanner(root, feed, git).Plan(projects, cancellationToken: CancellationToken.None);

        var comfy = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.AI.Connector.ComfyUi");
        Assert.True(comfy.Publish);
        Assert.Equal("2.0.1", comfy.Version);
        Assert.Equal("2.0.0", comfy.PublishedVersion);
        Assert.Equal("source-changed", comfy.Reason);

        foreach (var otherId in new[] { "Sylin.Koan.Core", "Sylin.Koan.Web", "Sylin.Koan.Templates" })
        {
            var other = plan.Packages.Single(pkg => pkg.PackageId == otherId);
            Assert.False(other.Publish);
            Assert.Equal("2.0.0", other.Version);
            Assert.Equal("unchanged", other.Reason);
        }
    }

    [Fact]
    public async Task CoreChangePropagatesThroughDagAndEmitsPropsWithPublishedBaselines()
    {
        var projects = SampleProjects();
        var feed = new FakeNuGetFeedClient
        {
            ["Sylin.Koan.Core"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.Web"] = new("2.0.2", 2, ParentSha),
            ["Sylin.Koan.AI.Connector.ComfyUi"] = new("2.0.1", 1, ParentSha),
            ["Sylin.Koan.Templates"] = new("2.0.0", 0, ParentSha)
        };
        var git = new FakeGitProvenanceReader(HeadSha)
        {
            Diffs = { [ParentSha] = GitDiffResult.Changed(["src/Koan.Core/KoanEnv.cs"]) }
        };

        var plan = await new ReleasePlanner(root, feed, git).Plan(projects, cancellationToken: CancellationToken.None);

        var core = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.Core");
        var web = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.Web");
        var comfy = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.AI.Connector.ComfyUi");
        var templates = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.Templates");

        Assert.True(core.Publish);
        Assert.Equal("2.0.1", core.Version);
        Assert.Equal("source-changed", core.Reason);

        Assert.True(web.Publish);
        Assert.Equal("2.0.3", web.Version);
        Assert.Equal("dependency-changed:Sylin.Koan.Core", web.Reason);

        Assert.True(comfy.Publish);
        Assert.Equal("2.0.2", comfy.Version);
        Assert.Equal("dependency-changed:Sylin.Koan.Web", comfy.Reason);

        Assert.False(templates.Publish);
        Assert.Equal("2.0.0", templates.Version);

        var props = ReleasePlanner.ToProps(plan);
        Assert.Contains("<Version>2.0.3</Version>", props, StringComparison.Ordinal);
        Assert.Contains("<PackageVersion>2.0.3</PackageVersion>", props, StringComparison.Ordinal);
        Assert.Contains("<KoanPublishedBaselineVersion>2.0.2</KoanPublishedBaselineVersion>", props, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PartialReleaseSelfHealsLaggingDependent()
    {
        var projects = SampleProjects();
        var feed = new FakeNuGetFeedClient
        {
            // Core already published 2.0.1 at HEAD; Web is still stuck on 2.0.0 from ParentSha.
            ["Sylin.Koan.Core"] = new("2.0.1", 1, HeadSha),
            ["Sylin.Koan.Web"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.AI.Connector.ComfyUi"] = new("2.0.0", 0, HeadSha),
            ["Sylin.Koan.Templates"] = new("2.0.0", 0, HeadSha)
        };
        var git = new FakeGitProvenanceReader(HeadSha)
        {
            Diffs =
            {
                [HeadSha] = GitDiffResult.Changed([]),
                [ParentSha] = GitDiffResult.Changed([]) // Even if diff is empty, Core's commit is strictly ahead of Web's.
            },
            StrictAncestors = { (ParentSha, HeadSha) }
        };

        var plan = await new ReleasePlanner(root, feed, git).Plan(projects, cancellationToken: CancellationToken.None);

        var core = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.Core");
        var web = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.Web");
        var comfy = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.AI.Connector.ComfyUi");

        Assert.False(core.Publish);
        Assert.Equal("2.0.1", core.Version);

        Assert.True(web.Publish);
        Assert.Equal("2.0.1", web.Version);
        Assert.Equal("dependency-changed:Sylin.Koan.Core", web.Reason);

        // Dependent of a self-healing Web must also advance cleanly in the same topological pass.
        Assert.True(comfy.Publish);
        Assert.Equal("2.0.1", comfy.Version);
        Assert.Equal("dependency-changed:Sylin.Koan.Web", comfy.Reason);
    }

    [Fact]
    public async Task OutcomesManifestChangeReleasesOnlyTheEmbeddingAdminPackage()
    {
        var adminCsproj = Path.Combine(root, "src", "Koan.Web.Admin", "Koan.Web.Admin.csproj");
        var webCsproj = Path.Combine(root, "src", "Koan.Web", "Koan.Web.csproj");
        var projects = SampleProjects()
            .Append(MakeProject(PackagingConstants.Outcomes.EmbeddingPackageId, adminCsproj, [webCsproj]))
            .ToArray();
        var feed = new FakeNuGetFeedClient
        {
            ["Sylin.Koan.Core"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.Web"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.AI.Connector.ComfyUi"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.Templates"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.Web.Admin"] = new("2.0.0", 0, ParentSha)
        };
        var git = new FakeGitProvenanceReader(HeadSha)
        {
            Diffs = { [ParentSha] = GitDiffResult.Changed(["docs/reference/outcomes.json"]) }
        };

        var plan = await new ReleasePlanner(root, feed, git).Plan(projects, cancellationToken: CancellationToken.None);

        var admin = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.Web.Admin");
        Assert.True(admin.Publish);
        Assert.Equal("2.0.1", admin.Version);
        Assert.Equal("source-changed", admin.Reason);

        foreach (var otherId in new[] { "Sylin.Koan.Core", "Sylin.Koan.Web", "Sylin.Koan.AI.Connector.ComfyUi", "Sylin.Koan.Templates" })
        {
            var other = plan.Packages.Single(pkg => pkg.PackageId == otherId);
            Assert.False(other.Publish);
            Assert.Equal("unchanged", other.Reason);
        }
    }

    [Fact]
    public async Task BackslashSeparatedChangedPathIsNormalizedBeforePrefixMatching()
    {
        var projects = SampleProjects();
        var feed = new FakeNuGetFeedClient
        {
            ["Sylin.Koan.Core"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.Web"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.AI.Connector.ComfyUi"] = new("2.0.0", 0, ParentSha),
            ["Sylin.Koan.Templates"] = new("2.0.0", 0, ParentSha)
        };
        var git = new FakeGitProvenanceReader(HeadSha)
        {
            Diffs = { [ParentSha] = GitDiffResult.Changed(["src\\Koan.Core\\KoanEnv.cs"]) }
        };

        var plan = await new ReleasePlanner(root, feed, git).Plan(projects, cancellationToken: CancellationToken.None);

        var core = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.Core");
        Assert.True(core.Publish);
        Assert.Equal("2.0.1", core.Version);
        Assert.Equal("source-changed", core.Reason);

        var templates = plan.Packages.Single(pkg => pkg.PackageId == "Sylin.Koan.Templates");
        Assert.False(templates.Publish);
        Assert.Equal("unchanged", templates.Reason);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch { }
    }

    private IReadOnlyList<PackageProject> SampleProjects()
    {
        var coreCsproj = Path.Combine(root, "src", "Koan.Core", "Koan.Core.csproj");
        var webCsproj = Path.Combine(root, "src", "Koan.Web", "Koan.Web.csproj");
        var comfyCsproj = Path.Combine(root, "src", "Connectors", "AI", "ComfyUi", "Koan.AI.Connector.ComfyUi.csproj");
        var templatesCsproj = Path.Combine(root, "templates", "Sylin.Koan.Templates.csproj");

        return
        [
            MakeProject("Sylin.Koan.Core", coreCsproj, []),
            MakeProject("Sylin.Koan.Web", webCsproj, [coreCsproj]),
            MakeProject("Sylin.Koan.AI.Connector.ComfyUi", comfyCsproj, [webCsproj]),
            MakeProject("Sylin.Koan.Templates", templatesCsproj, [], packageType: "Template", includeBuildOutput: false)
        ];
    }

    private PackageProject MakeProject(
        string id,
        string fullProjectPath,
        IReadOnlyList<string> references,
        string packageType = "Dependency",
        bool includeBuildOutput = true) =>
        new(
            Path.GetRelativePath(root, fullProjectPath).Replace('\\', '/'),
            Path.GetDirectoryName(fullProjectPath)!,
            id,
            packageType,
            ["net10.0"],
            false,
            false,
            includeBuildOutput,
            !includeBuildOutput,
            includeBuildOutput,
            "README.md",
            true,
            null,
            $"{id} description",
            "koan",
            references,
            "icon.png",
            "https://github.com/sylin-org/Koan-framework",
            "https://github.com/sylin-org/Koan-framework.git",
            "Apache-2.0",
            string.Empty);

    private sealed class FakeNuGetFeedClient : Dictionary<string, PublishedPackageInfo>, INuGetFeedClient
    {
        public FakeNuGetFeedClient() : base(StringComparer.OrdinalIgnoreCase) { }

        public Task<PublishedPackageInfo?> GetLatestOnTrain(
            string packageId,
            ReleaseTrain train,
            CancellationToken cancellationToken) =>
            Task.FromResult(TryGetValue(packageId, out var info) ? info : null);
    }

    private sealed class FakeGitProvenanceReader(string headSha) : IGitProvenanceReader
    {
        public Dictionary<string, GitDiffResult> Diffs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<(string Ancestor, string Descendant)> StrictAncestors { get; } = [];

        public Task<string> ResolveHead(CancellationToken cancellationToken) => Task.FromResult(headSha);

        public Task<GitDiffResult> GetChangedFilesSince(
            string publishedCommit,
            string headCommit,
            CancellationToken cancellationToken) =>
            Task.FromResult(Diffs.TryGetValue(publishedCommit, out var diff) ? diff : GitDiffResult.Changed([]));

        public Task<bool> IsStrictAncestor(
            string candidateAncestor,
            string descendant,
            CancellationToken cancellationToken) =>
            Task.FromResult(StrictAncestors.Contains((candidateAncestor, descendant)));
    }
}
