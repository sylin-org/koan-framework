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

    private const string Wave8Preamble = """
        using System;
        using Koan.AI;
        using Koan.Data.Abstractions;
        using Koan.Data.Abstractions.Annotations;
        using Koan.Data.AI.Attributes;
        using Koan.Mcp;

        namespace Koan.Data.Abstractions
        {
            public interface IEntity { }
        }

        namespace Koan.Data.Abstractions.Annotations
        {
            [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
            public class ClassifiedAttribute : Attribute { }

            public sealed class PiiAttribute : ClassifiedAttribute { }
            public sealed class SecretAttribute : ClassifiedAttribute { }
        }

        namespace Koan.Mcp
        {
            [AttributeUsage(AttributeTargets.Class)]
            public class McpEntityAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
            public sealed class McpAttribute : McpEntityAttribute
            {
                public McpAttribute(string? description = null) { }
            }
        }

        namespace Koan.Data.AI.Attributes
        {
            [AttributeUsage(AttributeTargets.Class)]
            public class EmbeddingAttribute : Attribute
            {
                public string? Template { get; set; }
            }

            [AttributeUsage(AttributeTargets.Class)]
            public sealed class EmbedAttribute : EmbeddingAttribute
            {
                public EmbedAttribute(string? template = null) { Template = template; }
            }
        }

        namespace Koan.AI
        {
            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public sealed class PromptAttribute : Attribute
            {
                public PromptAttribute(string template) { Template = template; }
                public string Template { get; }
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
            public class ToolsAttribute(params Type[] entityTypes) : Attribute { }

            public sealed class ToolsAttribute<T1>() : ToolsAttribute(typeof(T1));

            public abstract class AiImage<TInput> { }
            public abstract class AiJudge<TInput> { }
        }
        """;

    [Fact]
    public async Task KOAN008_fires_when_Tools_target_entity_lacks_Mcp_and_is_silent_when_Mcp_is_present()
    {
        const string source = Wave8Preamble + """
            namespace Sample
            {
                public sealed class UnexposedEntity : IEntity
                {
                    public string Title { get; set; } = "";
                }

                [Mcp("Exposed entity")]
                public sealed class ExposedEntity : IEntity
                {
                    public string Title { get; set; } = "";
                }

                [McpEntity]
                public sealed class ExposedViaMcpEntityAttr : IEntity
                {
                    public string Title { get; set; } = "";
                }

                [Tools<UnexposedEntity>]
                public sealed class BadAgent { }

                [Tools<ExposedEntity>]
                public sealed class GoodAgent { }

                [Tools<ExposedViaMcpEntityAttr>]
                public sealed class GoodAgentViaMcpEntity { }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan008 = diagnostics.Where(static d => d.Id == "KOAN008").ToArray();

        koan008.Should().ContainSingle();
        var msg = koan008[0].GetMessage();
        msg.Should().Contain("BadAgent");
        msg.Should().Contain("UnexposedEntity");
        koan008.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("GoodAgent"));
    }

    [Fact]
    public async Task KOAN009_fires_on_missing_Prompt_or_Embed_property_and_is_silent_on_valid_properties_and_dotted_paths()
    {
        const string source = Wave8Preamble + """
            namespace Sample
            {
                public sealed class Critique
                {
                    public string Caption { get; set; } = "";
                }

                public sealed class PosterInput
                {
                    public string Theme { get; set; } = "";
                    public Critique? Critique { get; set; }
                }

                [Prompt("Poster for {Theme} ({NonExistentProp})")]
                public sealed class BadPromptImage : AiImage<PosterInput> { }

                [Prompt("Poster for {Theme}: {Critique.Caption}")]
                public sealed class GoodPromptImage : AiImage<PosterInput> { }

                [Embed("{Title}. {Bad.Path}")]
                public sealed class BadEmbedEntity : IEntity
                {
                    public string Title { get; set; } = "";
                    public Critique? Critique { get; set; }
                }

                [Embed("{Title}. {Critique.Caption}")]
                public sealed class GoodEmbedEntity : IEntity
                {
                    public string Title { get; set; } = "";
                    public Critique? Critique { get; set; }
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan009 = diagnostics.Where(static d => d.Id == "KOAN009").ToArray();

        koan009.Should().HaveCount(2);
        koan009.Select(static d => d.GetMessage()).Should().Contain(m =>
            m.Contains("BadPromptImage") && m.Contains("NonExistentProp"));
        koan009.Select(static d => d.GetMessage()).Should().Contain(m =>
            m.Contains("BadEmbedEntity") && m.Contains("Bad"));
        koan009.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("GoodPromptImage"));
        koan009.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("GoodEmbedEntity"));
    }

    private const string Wave9Preamble = """
        using System;
        using System.ComponentModel.DataAnnotations;
        using System.ComponentModel.DataAnnotations.Schema;
        using Koan.AI;
        using Koan.Data.Abstractions;
        using Koan.Data.Abstractions.Annotations;
        using Koan.Data.AI.Attributes;
        using Koan.Data.Core.Relationships;

        namespace Koan.Data.Abstractions
        {
            public interface IEntity { }
        }

        namespace Koan.Data.Abstractions.Annotations
        {
            public enum WirePolicy { Authorized = 0, WriteOnly = 1, Redact = 2 }

            [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public class PrivilegedAttribute : Attribute
            {
                public virtual bool EncryptAtRest => false;
                public WirePolicy Wire { get; init; } = WirePolicy.Authorized;
            }

            [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
            public class ClassifiedAttribute : PrivilegedAttribute
            {
                public ClassifiedAttribute(string category = "pii") { }
                public override bool EncryptAtRest => true;
            }

            public sealed class PiiAttribute : ClassifiedAttribute { }
            public sealed class SecretAttribute : ClassifiedAttribute
            {
                public SecretAttribute() : base("secret") { Wire = WirePolicy.WriteOnly; }
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = true)]
            public sealed class IndexAttribute : Attribute
            {
                public string[]? Fields { get; init; }
            }

            [AttributeUsage(AttributeTargets.Property)]
            public sealed class UniqueAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Property)]
            public sealed class TimestampAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Property)]
            public sealed class IgnoreStorageAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Property)]
            public sealed class VersionAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Property)]
            public sealed class ConcurrencyTokenAttribute : Attribute { }
        }

        namespace Koan.Data.Core.Relationships
        {
            [AttributeUsage(AttributeTargets.Property)]
            public sealed class ParentAttribute : Attribute
            {
                public ParentAttribute(Type parentType) { }
            }
        }

        namespace Koan.Data.AI.Attributes
        {
            [AttributeUsage(AttributeTargets.Class)]
            public class EmbeddingAttribute : Attribute
            {
                public string? Template { get; set; }
                public string[]? Properties { get; set; }
            }

            [AttributeUsage(AttributeTargets.Class)]
            public sealed class EmbedAttribute : EmbeddingAttribute
            {
                public EmbedAttribute(string? template = null) { Template = template; }
            }
        }

        namespace Koan.AI
        {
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
    public async Task KOAN001_fires_on_Unique_with_Classified_and_stays_silent_on_non_encrypted_Privileged()
    {
        const string source = Wave9Preamble + """
            namespace Sample
            {
                public sealed class ParentEntity : IEntity { }

                public sealed class BadUniqueEntity : IEntity
                {
                    [Unique]
                    [Pii]
                    public string Email { get; set; } = "";
                }

                public sealed class GoodPrivilegedEntity : IEntity
                {
                    [Unique]
                    [Privileged]
                    public int Score { get; set; }

                    [Index]
                    [Privileged]
                    public string Tag { get; set; } = "";

                    [Koan.Data.Abstractions.Annotations.Timestamp]
                    [Privileged]
                    public DateTimeOffset SeenAt { get; set; }

                    [Parent(typeof(ParentEntity))]
                    [Privileged]
                    public string ParentId { get; set; } = "";
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        diagnostics.Where(static d => d.Id == "KOAN001").Should().ContainSingle()
            .Which.GetMessage().Should().Contain("BadUniqueEntity.Email").And.Contain("Unique");
        diagnostics.Where(static d => d.Id is "KOAN002" or "KOAN004").Should().BeEmpty();
    }

    [Fact]
    public async Task KOAN006_recognizes_Privileged_in_prompts_and_playbooks_unless_AllowClassifiedAi()
    {
        const string source = Wave9Preamble + """
            namespace Sample
            {
                public sealed class RecordInput
                {
                    [Privileged]
                    public string Phone { get; set; } = "";
                }

                [Prompt("Call {Phone}")]
                public sealed class UnsafePrivilegedPrompt
                {
                    [Privileged]
                    public string Phone { get; set; } = "";
                }

                [AllowClassifiedAi]
                [Prompt("Call {Phone}")]
                public sealed class AllowedPrivilegedPrompt
                {
                    [Privileged]
                    public string Phone { get; set; } = "";
                }

                public sealed class PrivilegedPlaybook : AiPlaybook<RecordInput, string>
                {
                    public static string Build(RecordInput input) => $"Call {input.Phone}";
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan006 = diagnostics.Where(static d => d.Id == "KOAN006").ToArray();
        koan006.Should().HaveCount(2);
        koan006.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("UnsafePrivilegedPrompt.Phone"));
        koan006.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("RecordInput.Phone"));
        koan006.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("AllowedPrivilegedPrompt"));
    }

    [Fact]
    public async Task KOAN010_fires_on_duplicate_or_invalid_concurrency_tokens_and_stays_silent_when_valid()
    {
        const string source = Wave9Preamble + """
            namespace Sample
            {
                public sealed class DuplicateTokens : IEntity
                {
                    [Version]
                    public long Ver1 { get; set; }

                    [ConcurrencyCheck]
                    public long Ver2 { get; set; }
                }

                public sealed class InvalidTypeToken : IEntity
                {
                    [ConcurrencyToken]
                    public Guid Version { get; set; }
                }

                public sealed class ReadOnlyToken : IEntity
                {
                    [Version]
                    public long Version { get; }
                }

                public sealed class ValidLongToken : IEntity
                {
                    [Version]
                    public long Version { get; set; }
                }

                public sealed class ValidStringToken : IEntity
                {
                    [ConcurrencyCheck]
                    public string ETag { get; set; } = "";
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan010 = diagnostics.Where(static d => d.Id == "KOAN010").ToArray();
        koan010.Should().HaveCount(3);
        koan010.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("DuplicateTokens"));
        koan010.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("InvalidTypeToken.Version"));
        koan010.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("ReadOnlyToken.Version"));
        koan010.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("ValidLongToken"));
        koan010.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("ValidStringToken"));
    }

    [Fact]
    public async Task KOAN011_fires_on_koan_type_or_case_insensitive_property_collision()
    {
        const string source = Wave9Preamble + """
            namespace Sample
            {
                public sealed class ReservedTypeFieldEntity : IEntity
                {
                    public string Id { get; set; } = "";
                    public string __koan_type { get; set; } = "";
                }

                public sealed class CaseCollisionEntity : IEntity
                {
                    public string Id { get; set; } = "";
                    public string id { get; set; } = "";
                }

                public sealed class CleanEntity : IEntity
                {
                    public string Id { get; set; } = "";
                    public string Name { get; set; } = "";
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan011 = diagnostics.Where(static d => d.Id == "KOAN011").ToArray();
        koan011.Should().HaveCount(2);
        koan011.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("ReservedTypeFieldEntity"));
        koan011.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("CaseCollisionEntity"));
        koan011.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("CleanEntity"));
    }

    [Fact]
    public async Task KOAN012_fires_on_Embedding_referencing_Privileged_or_Classified_unless_AllowClassifiedAi_and_always_on_Secret()
    {
        const string source = Wave9Preamble + """
            namespace Sample
            {
                [Embed("{Title} {Phone}")]
                public sealed class DisallowedTemplateEntity : IEntity
                {
                    public string Title { get; set; } = "";
                    [Privileged]
                    public string Phone { get; set; } = "";
                }

                [Embedding(Properties = new[] { nameof(Title), nameof(Email) })]
                public sealed class DisallowedPropertiesEntity : IEntity
                {
                    public string Title { get; set; } = "";
                    [Pii]
                    public string Email { get; set; } = "";
                }

                [AllowClassifiedAi]
                [Embed("{Title} {Phone} {Email}")]
                public sealed class AllowedEntity : IEntity
                {
                    public string Title { get; set; } = "";
                    [Privileged]
                    public string Phone { get; set; } = "";
                    [Pii]
                    public string Email { get; set; } = "";
                }

                [AllowClassifiedAi]
                [Embedding(Properties = new[] { nameof(Title), nameof(ApiKey) })]
                public sealed class SecretAlwaysForbiddenEntity : IEntity
                {
                    public string Title { get; set; } = "";
                    [Secret]
                    public string ApiKey { get; set; } = "";
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan012 = diagnostics.Where(static d => d.Id == "KOAN012").ToArray();
        koan012.Should().HaveCount(3);
        koan012.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("DisallowedTemplateEntity") && m.Contains("Phone"));
        koan012.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("DisallowedPropertiesEntity") && m.Contains("Email"));
        koan012.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("SecretAlwaysForbiddenEntity") && m.Contains("ApiKey"));
        koan012.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("AllowedEntity"));
    }

    [Fact]
    public async Task KOAN013_fires_on_Privileged_plus_Classified_and_Classified_on_unpersisted_properties()
    {
        const string source = Wave9Preamble + """
            namespace Sample
            {
                public sealed class ConflictingEntity : IEntity
                {
                    [Privileged]
                    [Pii]
                    public string Redundant { get; set; } = "";

                    [Pii]
                    [IgnoreStorage]
                    public string Ignored { get; set; } = "";

                    [Pii]
                    [NotMapped]
                    public string Transient { get; set; } = "";

                    [Privileged]
                    [NotMapped]
                    public string PrivilegedTransient { get; set; } = "";
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan013 = diagnostics.Where(static d => d.Id == "KOAN013").ToArray();
        koan013.Should().HaveCount(3);
        koan013.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("ConflictingEntity.Redundant"));
        koan013.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("ConflictingEntity.Ignored"));
        koan013.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("ConflictingEntity.Transient"));
        koan013.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("PrivilegedTransient"));
    }

    private const string Wave10Preamble = Wave9Preamble + """

        namespace Koan.Data.Abstractions.Annotations
        {
            public enum DeleteBehavior { None = 0, Restrict = 1, Cascade = 2, SetNull = 3 }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public sealed class SearchableAttribute : Attribute
            {
                public double Weight { get; init; } = 1.0;
                public bool CaseSensitive { get; init; } = false;
                public string? Language { get; init; }
            }

            [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public sealed class TtlAttribute : Attribute
            {
                public string? Name { get; init; }
            }
        }

        namespace Koan.Data.Core.Relationships
        {
            [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
            public class ParentAttributeV2 : Attribute
            {
                public Type ParentType { get; }
                public DeleteBehavior OnDelete { get; init; } = DeleteBehavior.None;
                public ParentAttributeV2(Type parentType) { ParentType = parentType; }
            }
        }
        """;

    [Fact]
    public async Task KOAN001_fires_on_Searchable_combined_with_Classified_IgnoreStorage_or_NotMapped()
    {
        const string source = Wave10Preamble + """
            namespace Sample
            {
                public sealed class SearchableConflictEntity : IEntity
                {
                    [Searchable]
                    [Pii]
                    public string SecretNotes { get; set; } = "";

                    [Searchable]
                    [IgnoreStorage]
                    public string IgnoredNotes { get; set; } = "";

                    [Searchable]
                    [NotMapped]
                    public string TransientNotes { get; set; } = "";

                    [Searchable]
                    public string ValidTitle { get; set; } = "";
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan001 = diagnostics.Where(static d => d.Id == "KOAN001").ToArray();
        koan001.Should().HaveCount(3);
        koan001.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("SearchableConflictEntity.SecretNotes") && m.Contains("Searchable"));
        koan001.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("SearchableConflictEntity.IgnoredNotes") && m.Contains("Searchable"));
        koan001.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("SearchableConflictEntity.TransientNotes") && m.Contains("Searchable"));
        koan001.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("ValidTitle"));
    }

    [Fact]
    public async Task KOAN014_fires_on_Ttl_with_non_temporal_type_and_stays_silent_on_DateTime_and_DateTimeOffset()
    {
        const string source = Wave10Preamble + """
            namespace Sample
            {
                public sealed class TtlEntity : IEntity
                {
                    [Ttl]
                    public string InvalidString { get; set; } = "";

                    [Ttl]
                    public int InvalidInt { get; set; }

                    [Ttl]
                    public DateTimeOffset ValidDto { get; set; }

                    [Ttl]
                    public DateTimeOffset? ValidNullableDto { get; set; }

                    [Ttl]
                    public DateTime ValidDt { get; set; }

                    [Ttl]
                    public DateTime? ValidNullableDt { get; set; }
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        var koan014 = diagnostics.Where(static d => d.Id == "KOAN014").ToArray();
        koan014.Should().HaveCount(2);
        koan014.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("TtlEntity.InvalidString"));
        koan014.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("TtlEntity.InvalidInt"));
        koan014.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("Valid"));
    }

    [Fact]
    public async Task KOAN004_and_KOAN015_fire_on_generic_Parent_with_excluded_property_or_non_nullable_value_type_SetNull()
    {
        const string source = """
            using System;
            using System.ComponentModel.DataAnnotations.Schema;
            using Koan.Data.Abstractions;
            using Koan.Data.Abstractions.Annotations;
            using Koan.Data.Core.Relationships;

            namespace Koan.Data.Abstractions
            {
                public interface IEntity { }
            }

            namespace Koan.Data.Abstractions.Annotations
            {
                public enum DeleteBehavior { None = 0, Restrict = 1, Cascade = 2, SetNull = 3 }

                [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
                public class ClassifiedAttribute : Attribute { }

                [AttributeUsage(AttributeTargets.Property)]
                public sealed class IgnoreStorageAttribute : Attribute { }
            }

            namespace Koan.Data.Core.Relationships
            {
                [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
                public class ParentAttribute : Attribute
                {
                    public Type ParentType { get; }
                    public DeleteBehavior OnDelete { get; init; } = DeleteBehavior.None;
                    public ParentAttribute(Type parentType) { ParentType = parentType; }
                }

                [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
                public sealed class ParentAttribute<TParent>() : ParentAttribute(typeof(TParent))
                    where TParent : class, IEntity;
            }

            namespace Sample
            {
                public sealed class TargetParent : IEntity { }

                public sealed class ChildWithBadParents : IEntity
                {
                    [Parent<TargetParent>]
                    [NotMapped]
                    public string TransientParentId { get; set; } = "";

                    [Parent<TargetParent>(OnDelete = DeleteBehavior.SetNull)]
                    public int NonNullableIntFk { get; set; }

                    [Parent<TargetParent>(OnDelete = DeleteBehavior.SetNull)]
                    public int? NullableIntFk { get; set; }

                    [Parent<TargetParent>(OnDelete = DeleteBehavior.SetNull)]
                    public string? NullableStringFk { get; set; }
                }
            }
            """;

        var diagnostics = await AnalyzeAsync(source);
        diagnostics.Where(static d => d.Id == "KOAN004").Should().ContainSingle()
            .Which.GetMessage().Should().Contain("ChildWithBadParents.TransientParentId");
        var koan015 = diagnostics.Where(static d => d.Id == "KOAN015").ToArray();
        koan015.Should().ContainSingle()
            .Which.GetMessage().Should().Contain("ChildWithBadParents.NonNullableIntFk");
        koan015.Select(static d => d.GetMessage())
            .Should().NotContain(m => m.Contains(".NullableIntFk") || m.Contains(".NullableStringFk"));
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
