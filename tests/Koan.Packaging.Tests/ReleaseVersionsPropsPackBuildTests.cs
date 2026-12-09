using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Koan.Packaging.Infrastructure;
using Koan.Packaging.Models;
using Koan.Packaging.Services;
using Xunit;

namespace Koan.Packaging.Tests;

// Delivery: a real nested `dotnet build` and `dotnet pack` prove the release props stamp the exact version and compat
// range. The planner's own policy is Koan.Packaging.Policy.Tests.
public sealed class ReleaseVersionsPropsPackBuildTests
{
    private const string HeadSha = "1111111111111111111111111111111111111111";

    [Fact]
    public async Task RealMsBuildNoBuildPackWithReleasePropsStampsExactVersionAndCompatRange()
    {
        var koanRoot = FindKoanRoot();
        var scratchDir = Path.Combine(koanRoot, "tmp", "release-props-pack-tests", Guid.NewGuid().ToString("N"));
        var alphaDir = Path.Combine(scratchDir, "Alpha");
        var betaDir = Path.Combine(scratchDir, "Beta");
        var feedDir = Path.Combine(scratchDir, "feed");
        Directory.CreateDirectory(alphaDir);
        Directory.CreateDirectory(betaDir);
        Directory.CreateDirectory(feedDir);

        try
        {
            File.WriteAllText(Path.Combine(alphaDir, "Alpha.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <IsPackable>true</IsPackable>
                    <PackageId>Sylin.Koan.Test.Alpha</PackageId>
                    <Description>Alpha test package for KoanReleaseVersionsProps pack proof.</Description>
                  </PropertyGroup>
                </Project>
                """ + Environment.NewLine);
            File.WriteAllText(Path.Combine(alphaDir, "AlphaMarker.cs"), "namespace Koan.Test.Alpha; public class AlphaMarker {}" + Environment.NewLine);

            var betaProject = Path.Combine(betaDir, "Beta.csproj");
            File.WriteAllText(betaProject, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <IsPackable>true</IsPackable>
                    <PackageId>Sylin.Koan.Test.Beta</PackageId>
                    <Description>Beta test package depending on Alpha for KoanReleaseVersionsProps pack proof.</Description>
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="..\Alpha\Alpha.csproj" />
                  </ItemGroup>
                </Project>
                """ + Environment.NewLine);
            File.WriteAllText(Path.Combine(betaDir, "BetaMarker.cs"), "namespace Koan.Test.Beta; public class BetaMarker {}" + Environment.NewLine);

            var syntheticPlan = new ReleasePlan(
                "2.0",
                HeadSha,
                [
                    new ReleasePlanPackage("Sylin.Koan.Test.Alpha", "tmp/Alpha/Alpha.csproj", "2.0.3", null, null, true, true, "initial-train"),
                    new ReleasePlanPackage("Sylin.Koan.Test.Beta", "tmp/Beta/Beta.csproj", "2.0.5", null, null, true, true, "initial-train")
                ]);
            var propsPath = Path.Combine(scratchDir, "package-versions.g.props");
            File.WriteAllText(propsPath, ReleasePlanner.ToProps(syntheticPlan) + Environment.NewLine);

            var runner = new ProcessRunner();
            await runner.Require(
                "dotnet",
                [
                    "build", betaProject,
                    "-c", "Release",
                    "-p:PublicRelease=true",
                    $"-p:KoanReleaseVersionsProps={propsPath}",
                    "-p:NuGetAudit=false",
                    "--nologo"
                ],
                koanRoot,
                CancellationToken.None);

            await runner.Require(
                "dotnet",
                [
                    "pack", betaProject,
                    "--no-build",
                    "-c", "Release",
                    "-o", feedDir,
                    "-p:PublicRelease=true",
                    $"-p:KoanReleaseVersionsProps={propsPath}",
                    "-p:NuGetAudit=false",
                    "--nologo"
                ],
                koanRoot,
                CancellationToken.None);

            var nupkgPath = Path.Combine(feedDir, "Sylin.Koan.Test.Beta.2.0.5.nupkg");
            Assert.True(File.Exists(nupkgPath), $"Expected packed artifact at '{nupkgPath}'.");

            using var archive = ZipFile.OpenRead(nupkgPath);
            var nuspecEntry = archive.Entries.Single(entry => entry.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
            using var reader = new StreamReader(nuspecEntry.Open());
            var nuspec = XDocument.Parse(await reader.ReadToEndAsync());

            var version = nuspec.Descendants().First(e => e.Name.LocalName == "version").Value;
            Assert.Equal("2.0.5", version);

            var alphaDep = nuspec.Descendants()
                .Where(e => e.Name.LocalName == "dependency")
                .FirstOrDefault(e => string.Equals((string?)e.Attribute("id"), "Sylin.Koan.Test.Alpha", StringComparison.Ordinal));
            Assert.NotNull(alphaDep);
            Assert.Equal("[2.0.3, 3.0.0)", (string?)alphaDep.Attribute("version"));

            var repoCommit = nuspec.Descendants()
                .FirstOrDefault(e => e.Name.LocalName == "repository")
                ?.Attribute("commit")
                ?.Value;
            Assert.False(string.IsNullOrWhiteSpace(repoCommit));
        }
        finally
        {
            try { Directory.Delete(scratchDir, recursive: true); } catch { }
        }
    }

    private static string FindKoanRoot([CallerFilePath] string sourceFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourceFile)!, "..", ".."));
}
