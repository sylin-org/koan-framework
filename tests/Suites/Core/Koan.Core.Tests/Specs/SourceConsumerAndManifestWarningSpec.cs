using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Bootstrap;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.Core.Tests.Specs;

public sealed class SourceConsumerAndManifestWarningSpec
{
    [Fact]
    public void SourceConsumerPropsAndTargetsDeclareConsumerWiring()
    {
        var root = FindRepoRoot();
        var propsDoc = XDocument.Load(Path.Combine(root, "build", "Koan.SourceConsumer.props"));
        var targetsDoc = XDocument.Load(Path.Combine(root, "build", "Koan.SourceConsumer.targets"));
        var propsText = propsDoc.ToString();
        var targetsText = targetsDoc.ToString();

        propsText.Should().Contain("KoanRoot").And.Contain("UseLocalKoan").And.Contain("KoanPackageVersion")
            .And.Contain("KOAN_LOCAL").And.Contain("KoanModuleIdentity").And.Contain("CompilerVisibleProperty");
        propsDoc.Descendants("ProjectReference").Should().ContainSingle(el =>
            (string?)el.Attribute("OutputItemType") == "Analyzer"
            && (string?)el.Attribute("ReferenceOutputAssembly") == "false"
            && (string?)el.Attribute("PrivateAssets") == "all"
            && ((string?)el.Attribute("Include") ?? string.Empty).Contains("Koan.Core.Registry.Generators.csproj"));

        targetsDoc.Descendants("ProjectReference").Should().ContainSingle(el =>
            ((string?)el.Attribute("Include") ?? string.Empty).Contains("@(KoanReference->'$(KoanRoot)src\\%(Identity).csproj')"));
        targetsDoc.Descendants("PackageReference").Should().Contain(el =>
            ((string?)el.Attribute("Include") ?? string.Empty).Contains("Sylin.%(Filename)")
            && (string?)el.Attribute("Version") == "$(KoanPackageVersion)");
        targetsText.Should().Contain("PackageId").And.Contain("Sylin.Koan.Core.targets").And.Contain("_KoanAddSourceJobsImplicitUsings");
    }

    [Fact]
    public void SourceConsumerPropsAndTargetsEvaluateCleanlyUnderMsBuildInBothModes()
    {
        var root = FindRepoRoot();
        var tempDir = Path.Combine(Path.GetTempPath(), $"koan-sc-eval-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var csproj = Path.Combine(tempDir, "SampleApp.csproj");
            File.WriteAllText(csproj, $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <KoanRoot>{root}{Path.DirectorySeparatorChar}</KoanRoot>
                  </PropertyGroup>
                  <Import Project="$(KoanRoot)build\Koan.SourceConsumer.props" />
                  <ItemGroup>
                    <KoanReference Include="Koan.Data.Core/Koan.Data.Core" />
                    <KoanReference Include="Koan.Jobs/Koan.Jobs" />
                    <KoanReference Include="Connectors/Data/Sqlite/Koan.Data.Connector.Sqlite" />
                    <KoanReference Include="Koan.Mcp/Koan.Mcp" PackageId="Custom.Override.Mcp" />
                  </ItemGroup>
                  <Import Project="$(KoanRoot)build\Koan.SourceConsumer.targets" />
                </Project>
                """);

            var localJson = RunMsBuild(csproj, "-getItem:ProjectReference -p:UseLocalKoan=true");
            localJson.Should().Contain("Koan.Data.Core.csproj").And.Contain("Koan.Jobs.csproj")
                .And.Contain("Koan.Data.Connector.Sqlite.csproj").And.Contain("Koan.Mcp.csproj")
                .And.Contain("Koan.Core.Registry.Generators.csproj");

            var pkgJson = RunMsBuild(csproj, "-getItem:PackageReference -p:UseLocalKoan=false");
            pkgJson.Should().Contain("Sylin.Koan.Data.Core").And.Contain("Sylin.Koan.Jobs")
                .And.Contain("Sylin.Koan.Data.Connector.Sqlite").And.Contain("Custom.Override.Mcp")
                .And.NotContain("Sylin.Koan.Mcp");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string RunMsBuild(string csproj, string args)
    {
        using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet", $"msbuild \"{csproj}\" -nologo {args}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        })!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        proc.ExitCode.Should().Be(0, "MSBuild stderr: {0}\nstdout: {1}", stderr, stdout);
        return stdout;
    }

    [Fact]
    public void PopulateFromAssemblyWarnsOncePerUnmanifestedModuleAssembly()
    {
        var assemblyName = $"Koan.Unmanifested.{Guid.NewGuid():N}";
        var assembly = CompileModuleAssembly(assemblyName, skipRuntimeDiscovery: false);

        var warnings = CaptureWarnings(() =>
        {
            RegistryManifestLoader.PopulateFromAssemblyCore(assembly, registerSemanticModules: false);
            RegistryManifestLoader.PopulateFromAssemblyCore(assembly, registerSemanticModules: false);
        });

        warnings.Should().ContainSingle(msg => msg.Contains(assemblyName));
        warnings[0].Should().Contain("Sylin.Koan.Core").And.Contain("Koan.SourceConsumer.props");
    }

    [Fact]
    public void PopulateFromAssemblyDoesNotWarnWhenRuntimeDiscoveryIsSkipped()
    {
        var assembly = CompileModuleAssembly($"Koan.Skipped.{Guid.NewGuid():N}", skipRuntimeDiscovery: true);

        var warnings = CaptureWarnings(() => RegistryManifestLoader.PopulateFromAssembly(assembly));

        warnings.Should().BeEmpty();
    }

    private static List<string> CaptureWarnings(Action run)
    {
        var sink = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(sink).SetMinimumLevel(LogLevel.Trace));
        using var provider = services.BuildServiceProvider();
        using var _ = AppHost.PushScope(provider);
        run();
        return sink.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToList();
    }

    private static Assembly CompileModuleAssembly(string assemblyName, bool skipRuntimeDiscovery)
    {
        var attr = skipRuntimeDiscovery
            ? "[assembly: System.Reflection.AssemblyMetadata(\"Koan.SkipRuntimeModuleDiscovery\", \"true\")]\n"
            : string.Empty;
        var source = attr + "public sealed class SampleConsumerModule : Koan.Core.KoanModule { }\n";
        Assembly[] refAssemblies = [typeof(object).Assembly, Assembly.Load("System.Runtime"), typeof(KoanModule).Assembly,
            typeof(IServiceCollection).Assembly, typeof(IConfiguration).Assembly, typeof(IHostEnvironment).Assembly];
        var references = refAssemblies.Select(static a => a.Location).Distinct().Select(static p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create(assemblyName, [CSharpSyntaxTree.ParseText(source)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        result.Success.Should().BeTrue("{0}", string.Join(Environment.NewLine, result.Diagnostics));
        return Assembly.Load(stream.ToArray());
    }

    private static string FindRepoRoot([CallerFilePath] string sourcePath = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(sourcePath), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = start; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                if (File.Exists(Path.Combine(dir, "build", "Koan.SourceConsumer.props"))) return dir;
        }
        throw new DirectoryNotFoundException("Could not locate repository root containing build/Koan.SourceConsumer.props.");
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider, ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }
}
