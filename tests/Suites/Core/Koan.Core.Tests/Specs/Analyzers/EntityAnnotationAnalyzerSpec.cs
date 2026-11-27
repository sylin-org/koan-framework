using System.Collections.Immutable;
using AwesomeAssertions;
using Koan.Core.Registry.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Koan.Core.Tests.Specs.Analyzers;

public sealed class EntityAnnotationAnalyzerSpec
{
    private const string Preamble = """
        using System;
        using Koan.AI;
        using Koan.Data.Abstractions.Annotations;

        namespace Koan.Data.Abstractions.Annotations
        {
            [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
            public class ClassifiedAttribute : Attribute { }

            public sealed class PiiAttribute : ClassifiedAttribute { }
            public sealed class SecretAttribute : ClassifiedAttribute { }
        }

        namespace Koan.AI
        {
            [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
            public sealed class UnderstandAttribute<T> : Attribute { }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public sealed class PromptAttribute : Attribute
            {
                public PromptAttribute(string template) { Template = template; }
                public string Template { get; }
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method | AttributeTargets.Property)]
            public sealed class AllowClassifiedAiAttribute : Attribute { }

            public abstract class AiPlaybook<TIn, TOut> { }
        }
        """;

    [Fact]
    public async Task KOAN005_fires_when_Understand_target_lacks_writable_non_init_property_and_stays_silent_when_valid()
    {
        const string source = Preamble + """
            namespace Sample
            {
                public sealed record Critique(string Caption);

                [Understand<Critique>]
                public sealed class MissingPropertyEntity
                {
                    public string Title { get; set; } = "";
                }

                [Understand<Critique>]
                public sealed class InitOnlyPropertyEntity
                {
                    public Critique? Analysis { get; init; }
                }

                [Understand<Critique>]
                public sealed class ValidEntity
                {
                    public Critique? Analysis { get; set; }
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan005 = diagnostics.Where(static d => d.Id == "KOAN005").ToArray();

        koan005.Should().HaveCount(2);
        koan005.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("MissingPropertyEntity"));
        koan005.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("InitOnlyPropertyEntity"));
        koan005.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("ValidEntity"));
    }

    [Fact]
    public async Task KOAN006_fires_on_Classified_property_in_Prompt_or_Playbook_interpolation_unless_AllowClassifiedAi()
    {
        const string source = Preamble + """
            namespace Sample
            {
                public sealed class PatientRecord
                {
                    public string Name { get; set; } = "";

                    [Pii]
                    public string Email { get; set; } = "";

                    [Secret]
                    public string ApiKey { get; set; } = "";
                }

                [Prompt("Summarize patient {Name} with email {Email}")]
                public sealed class UnsafePromptWork
                {
                    public string Name { get; set; } = "";
                    [Pii]
                    public string Email { get; set; } = "";
                }

                [AllowClassifiedAi]
                [Prompt("Summarize patient {Name} with email {Email}")]
                public sealed class AllowedPromptWork
                {
                    public string Name { get; set; } = "";
                    [Pii]
                    public string Email { get; set; } = "";
                }

                public sealed class UnsafePlaybook : AiPlaybook<PatientRecord, string>
                {
                    public static string BuildPrompt(PatientRecord patient)
                        => $"Contact {patient.Name} at {patient.Email} ({patient.ApiKey})";

                    [AllowClassifiedAi]
                    public static string AllowedBuildPrompt(PatientRecord patient)
                        => $"Contact {patient.Name} at {patient.Email}";

                    public static string SafeBuildPrompt(PatientRecord patient)
                        => $"Patient {patient.Name}";
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan006 = diagnostics.Where(static d => d.Id == "KOAN006").ToArray();

        koan006.Should().HaveCount(3);
        koan006.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("UnsafePromptWork.Email"));
        koan006.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("PatientRecord.Email"));
        koan006.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("PatientRecord.ApiKey"));
        koan006.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("AllowedPromptWork"));
    }

    [Fact]
    public async Task KOAN007_fires_when_Understand_targets_object_dynamic_or_dto_with_object_property()
    {
        const string source = Preamble + """
            namespace Sample
            {
                public sealed class BadShape
                {
                    public object Payload { get; set; } = new();
                }

                public sealed class DynamicShape
                {
                    public dynamic Extra { get; set; } = "";
                }

                public sealed class GoodShape
                {
                    public string Caption { get; set; } = "";
                    public int Score { get; set; }
                }

                [Understand<object>]
                public sealed class DirectObjectEntity
                {
                    public object? Result { get; set; }
                }

                [Understand<BadShape>]
                public sealed class BadShapeEntity
                {
                    public BadShape? Result { get; set; }
                }

                [Understand<DynamicShape>]
                public sealed class DynamicShapeEntity
                {
                    public DynamicShape? Result { get; set; }
                }

                [Understand<GoodShape>]
                public sealed class GoodShapeEntity
                {
                    public GoodShape? Result { get; set; }
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan007 = diagnostics.Where(static d => d.Id == "KOAN007").ToArray();

        koan007.Should().HaveCount(3);
        koan007.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("DirectObjectEntity"));
        koan007.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("BadShapeEntity"));
        koan007.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("DynamicShapeEntity"));
        koan007.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("GoodShapeEntity"));
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string source)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, "AnalyzerTest.cs");

        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "Koan.AnalyzerTest",
            [tree],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var compileErrors = compilation.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        compileErrors.Should().BeEmpty(string.Join(Environment.NewLine, compileErrors.Select(static e => e.ToString())));

        var withAnalyzers = compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new EntityAnnotationAnalyzer()));
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }
}
