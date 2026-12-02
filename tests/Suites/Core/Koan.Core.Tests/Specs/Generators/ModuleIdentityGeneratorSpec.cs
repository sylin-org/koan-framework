using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using AwesomeAssertions;
using Koan.Core.Registry.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Koan.Core.Tests.Specs.Generators;

/// <summary>
/// Dogfood #3: the registry generator resolves a module identity as KoanModuleIdentity ?? PackageId ?? AssemblyName,
/// while the runtime manifest loader reads [AssemblyMetadata("KoanModuleIdentity")] and otherwise falls back to the
/// assembly name. The generator stamps the identity it resolved whenever MSBuild did not, so both sides agree.
/// </summary>
public sealed class ModuleIdentityGeneratorSpec
{
    private const string MetadataKey = "KoanModuleIdentity";

    private const string RegistryInfrastructure = """
        namespace Koan.Core.Hosting.Registry
        {
            public static class KoanRegistry { }
        }
        """;

    [Fact]
    public void Stamps_the_resolved_PackageId_when_PackageId_differs_from_AssemblyName_and_nothing_is_stamped()
    {
        var output = Run(
            RegistryInfrastructure,
            assemblyName: "Acme.Billing",
            ("build_property.PackageId", "Sylin.Acme.Billing"));

        ModuleIdentityValues(output).Should().Equal("Sylin.Acme.Billing");
        GeneratedText(output).Should().Contain("[assembly: global::System.Reflection.AssemblyMetadata(\"KoanModuleIdentity\", \"Sylin.Acme.Billing\")]");
    }

    [Fact]
    public void Explicit_KoanModuleIdentity_wins_over_PackageId()
    {
        var output = Run(
            RegistryInfrastructure,
            assemblyName: "Acme.Billing",
            ("build_property.KoanModuleIdentity", "Acme.Billing.Module"),
            ("build_property.PackageId", "Sylin.Acme.Billing"));

        ModuleIdentityValues(output).Should().Equal("Acme.Billing.Module");
    }

    [Fact]
    public void Falls_back_to_AssemblyName_when_no_build_property_is_visible()
    {
        var output = Run(RegistryInfrastructure, assemblyName: "Acme.Billing");

        ModuleIdentityValues(output).Should().Equal("Acme.Billing");
    }

    [Fact]
    public void Does_not_duplicate_metadata_already_stamped_by_MSBuild()
    {
        var output = Run(
            """
            [assembly: System.Reflection.AssemblyMetadata("KoanModuleIdentity", "Stamped.By.MSBuild")]

            """ + RegistryInfrastructure,
            assemblyName: "Acme.Billing",
            ("build_property.PackageId", "Sylin.Acme.Billing"));

        ModuleIdentityValues(output).Should().Equal("Stamped.By.MSBuild");
        GeneratedText(output).Should().NotContain(MetadataKey);
    }

    [Fact]
    public void Emits_nothing_for_a_test_project_which_is_never_a_module()
    {
        var output = Run(
            RegistryInfrastructure,
            assemblyName: "Acme.Billing.Tests",
            ("build_property.PackageId", "Acme.Billing.Tests"),
            ("build_property.IsTestProject", "true"));

        ModuleIdentityValues(output).Should().BeEmpty();
        GeneratedText(output).Should().NotContain(MetadataKey);
    }

    [Fact]
    public void Emits_nothing_for_a_compilation_without_Koan_registry_infrastructure()
    {
        var output = Run(
            "namespace Plain { public sealed class Thing { } }",
            assemblyName: "Plain.Library",
            ("build_property.PackageId", "Sylin.Plain.Library"));

        ModuleIdentityValues(output).Should().BeEmpty();
    }

    private static Compilation Run(string source, string assemblyName, params (string Key, string Value)[] globalOptions)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, "ModuleIdentityGeneratorTest.cs");

        // Framework references only: the compilation under test decides for itself whether it carries Koan's
        // registry infrastructure, so the host's own Koan.* assemblies must not leak into it.
        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(static path => !Path.GetFileName(path).StartsWith("Koan.", StringComparison.OrdinalIgnoreCase))
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            assemblyName,
            [tree],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var optionsProvider = new GlobalOptionsProvider(
            globalOptions.ToImmutableDictionary(static pair => pair.Key, static pair => pair.Value));
        var driver = CSharpGeneratorDriver.Create(
            [new RegistrySourceGenerator().AsSourceGenerator()],
            parseOptions: parseOptions,
            optionsProvider: optionsProvider);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);

        diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        var compileErrors = outputCompilation.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        compileErrors.Should().BeEmpty(string.Join(Environment.NewLine, compileErrors.Select(static e => e.ToString())));
        return outputCompilation;
    }

    private static string[] ModuleIdentityValues(Compilation compilation)
        => compilation.Assembly.GetAttributes()
            .Where(static attribute => attribute.AttributeClass?.ToDisplayString() == "System.Reflection.AssemblyMetadataAttribute"
                                       && attribute.ConstructorArguments.Length == 2
                                       && attribute.ConstructorArguments[0].Value is string key
                                       && key == MetadataKey)
            .Select(static attribute => (string)attribute.ConstructorArguments[1].Value!)
            .ToArray();

    private static string GeneratedText(Compilation compilation)
        => string.Join(
            Environment.NewLine,
            compilation.SyntaxTrees
                .Where(static t => t.FilePath != "ModuleIdentityGeneratorTest.cs")
                .Select(static t => t.ToString()));

    private sealed class GlobalOptionsProvider(ImmutableDictionary<string, string> values) : AnalyzerConfigOptionsProvider
    {
        private readonly DictionaryOptions _global = new(values);
        private static readonly DictionaryOptions Empty = new(ImmutableDictionary<string, string>.Empty);

        public override AnalyzerConfigOptions GlobalOptions => _global;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Empty;
    }

    private sealed class DictionaryOptions(ImmutableDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
            => values.TryGetValue(key, out value);
    }
}
