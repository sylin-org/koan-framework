using AwesomeAssertions;
using Koan.Core.Registry.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Koan.Core.Tests.Specs.Generators;

public sealed class EntityDescriptorSourceGeneratorSpec
{
    private const string Preamble = """
        using System;
        using Koan.Data.Abstractions;
        using Koan.Data.Abstractions.Annotations;
        using Koan.Data.Abstractions.Naming;
        using Koan.Data.SoftDelete;
        using Koan.Web.Authorization;

        [assembly: EntityDeclarationBase(typeof(System.ComponentModel.DataAnnotations.ValidationAttribute))]

        namespace Koan.Core.Hosting.Registry
        {
            public static class KoanRegistry { }
        }

        namespace Koan.Data.Abstractions
        {
            public interface IEntity { }
            public interface IEntity<TKey> : IEntity { TKey Id { get; } }

            [AttributeUsage(AttributeTargets.Property)]
            public sealed class IdentifierAttribute : Attribute, Koan.Data.Abstractions.Annotations.IEntityDeclaration { }

            [AttributeUsage(AttributeTargets.Class, Inherited = true)]
            public sealed class DataAdapterAttribute : Attribute, Koan.Data.Abstractions.Annotations.IEntityDeclaration
            {
                public string Provider { get; }
                public DataAdapterAttribute(string provider) => Provider = provider;
            }
        }

        namespace Koan.Data.Abstractions.Naming
        {
            public enum StorageNamingStyle { FullNamespace = 0, EntityType = 1 }
        }

        namespace Koan.Data.Abstractions.Annotations
        {
            [Flags]
            public enum EntityTraitKind { None = 0, SoftDelete = 1 << 0, Audited = 1 << 1, StreamsChanges = 1 << 2 }
            public enum StorageLayout { Document = 0, Columns = 1 }

            public interface IEntityTraitAttribute : IEntityDeclaration { EntityTraitKind Traits { get; } }

            public enum DeleteBehavior { None = 0, Restrict = 1, Cascade = 2, SetNull = 3 }

            public interface IEntityDeclaration { }

            [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
            public sealed class EntityDeclarationBaseAttribute : Attribute
            {
                public EntityDeclarationBaseAttribute(Type attributeType) { }
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = true)]
            public sealed class RankAttribute : Attribute, IEntityDeclaration
            {
                public RankAttribute(int level, params string[] tags) { }
                public DeleteBehavior Kind { get; init; }
            }

            [AttributeUsage(AttributeTargets.Class, Inherited = false)]
            public sealed class DataSourceAttribute : Attribute, IEntityDeclaration
            {
                public string Name { get; }
                public DataSourceAttribute(string name) => Name = name;
            }

            [AttributeUsage(AttributeTargets.Class, Inherited = true)]
            public sealed class StorageAttribute : Attribute, IEntityDeclaration
            {
                public string? Name { get; init; }
                public string? Namespace { get; init; }
            }

            [AttributeUsage(AttributeTargets.Class, Inherited = false)]
            public sealed class StorageNamingAttribute : Attribute, IEntityDeclaration
            {
                public StorageNamingStyle Style { get; }
                public StorageNamingAttribute(StorageNamingStyle style) => Style = style;
            }

            [AttributeUsage(AttributeTargets.Class, Inherited = true)]
            public sealed class StreamChangesAttribute : Attribute, IEntityTraitAttribute
            {
                public EntityTraitKind Traits => EntityTraitKind.StreamsChanges;
            }
        }

        namespace Koan.Data.SoftDelete
        {
            [AttributeUsage(AttributeTargets.Class, Inherited = true)]
            public sealed class SoftDeleteAttribute : Attribute, Koan.Data.Abstractions.Annotations.IEntityTraitAttribute
            {
                public Koan.Data.Abstractions.Annotations.EntityTraitKind Traits => Koan.Data.Abstractions.Annotations.EntityTraitKind.SoftDelete;
            }
        }

        namespace Koan.Web.Authorization
        {
            [AttributeUsage(AttributeTargets.Class, Inherited = true)]
            public sealed class AuditAttribute : Attribute, Koan.Data.Abstractions.Annotations.IEntityTraitAttribute
            {
                public Koan.Data.Abstractions.Annotations.EntityTraitKind Traits => Koan.Data.Abstractions.Annotations.EntityTraitKind.Audited;
            }
        }

        namespace Koan.Data.Core.Optimization
        {
            public enum StorageOptimizationType { None = 0, Guid = 1 }
        }

        namespace Koan.Data.Core.Model
        {
            public sealed record EntityStorageBinding(string? Name, string? Namespace, Koan.Data.Abstractions.Naming.StorageNamingStyle? NamingStyle);
            public sealed record EntityPolicy(Koan.Data.Abstractions.Annotations.StorageLayout Layout, bool ReadOnly,
                bool IgnoreAmbientPartition, bool IsFramework, Koan.Data.Core.Optimization.StorageOptimizationType? Optimization,
                string? OptimizationReason);

            [Flags]
            public enum EntityMemberFlags { None = 0, Identity = 1, NonNullableReference = 1 << 14 }

            public sealed class EntityMember
            {
                public EntityMember(System.Reflection.PropertyInfo property, Func<object, object?> getter,
                    Action<object, object?>? setter, EntityMemberFlags flags,
                    System.Collections.Generic.IReadOnlyList<Attribute>? declarations = null) { }
            }

            public sealed class EntityDescriptor
            {
                public EntityDescriptor(Type entityType, Type keyType, Type rootType, Type? variantType,
                    System.Collections.Generic.IReadOnlyList<EntityMember> members,
                    System.Collections.Generic.IReadOnlyList<Attribute>? declarations,
                    System.Collections.Generic.IReadOnlyList<Attribute>? inheritedDeclarations,
                    Koan.Data.Abstractions.Annotations.EntityTraitKind traits) { }

                public static void Register<TEntity, TKey>(Func<EntityDescriptor> declare)
                    where TEntity : class, Koan.Data.Abstractions.IEntity<TKey>
                    where TKey : notnull { }

                public static void Declare<TEntity, TKey>()
                    where TEntity : class, Koan.Data.Abstractions.IEntity<TKey>
                    where TKey : notnull { }

                public static void Declare(Type entityType) { }
            }
        }
        """;

    [Fact]
    public void Generates_EntityDescriptor_registration_with_the_member_table_and_declares_the_rest()
    {
        const string source = Preamble + """
            namespace Sample
            {
                [DataSource("primary")]
                [DataAdapter("postgres")]
                [Storage(Name = "orders", Namespace = "sales")]
                [StorageNaming(StorageNamingStyle.EntityType)]
                [SoftDelete]
                [Audit]
                [StreamChanges]
                public sealed class Order : IEntity<string>
                {
                    public string Id { get; set; } = "";
                    public decimal Total { get; set; }
                }

                [Storage(Name = "stored_rows")]
                public abstract class StoredBase : IEntity<string>
                {
                    public string Id { get; set; } = "";
                }

                [DataSource("child")]
                public sealed class StoredChild : StoredBase
                {
                }

                public sealed class InitIdEntity : IEntity<string>
                {
                    public string Id { get; init; } = "";
                }

                public sealed class PrivateSetIdEntity : IEntity<string>
                {
                    public string Id { get; private set; } = "";
                    public string Sealed { get; private set; } = "";
                    public string Fixed { get; init; } = "";
                    public string Label => "label";
                }

                public class GenericIdentityBase<T>
                {
                    public string Id { get; private set; } = "";
                }

                public sealed class GenericBaseIdEntity : GenericIdentityBase<int>, IEntity<string>
                {
                }

                public sealed class CollidingEntity : IEntity<string>
                {
                    public string Id { get; set; } = "";
                    public string id { get; set; } = "";
                }

                public sealed class ReservedFieldEntity : IEntity<string>
                {
                    public string Id { get; set; } = "";
                    public string __koan_type { get; set; } = "";
                }

                public abstract class AbstractEntity : IEntity<string>
                {
                    public string Id { get; set; } = "";
                }

                public sealed class GenericEntity<T> : IEntity<string>
                {
                    public string Id { get; set; } = "";
                }

                public sealed class Holder
                {
                    private sealed class Hidden : IEntity<string>
                    {
                        public string Id { get; set; } = "";
                    }
                }

                [Rank(1)]
                public sealed class Ranked : IEntity<string>
                {
                    public string Id { get; set; } = "";

                    [Rank(3, "a", Kind = DeleteBehavior.Cascade)]
                    [System.ComponentModel.DataAnnotations.Required]
                    public string Name { get; set; } = "";
                }

                public sealed class Guarded : IEntity<string>
                {
                    [AttributeUsage(AttributeTargets.Property)]
                    private sealed class SecretAttribute : Attribute, IEntityDeclaration { }

                    public string Id { get; set; } = "";

                    [Secret]
                    public string Name { get; set; } = "";
                }
            }
            """;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, "GeneratorTest.cs");

        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "Koan.GeneratorTest",
            [tree],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var generator = new RegistrySourceGenerator();
        var driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);

        diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        var compileErrors = outputCompilation.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        compileErrors.Should().BeEmpty(string.Join(Environment.NewLine, compileErrors.Select(static e => e.ToString())));

        var generatedText = string.Join(
            Environment.NewLine,
            outputCompilation.SyntaxTrees
                .Where(t => t != tree)
                .Select(static t => t.ToString()));

        generatedText.Should().Contain("EntityDescriptor.Register<global::Sample.Order, string>");
        // Each member's property is resolved once, by name and type, with literals.
        generatedText.Should().Contain("new(typeof(global::Sample.Order).GetProperty(\"Id\", global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.Instance, null, typeof(string), global::System.Type.EmptyTypes, null)!");
        generatedText.Should().Contain("static (e, v) => ((global::Sample.Order)e).Id = (");
        // The flags carry only the structural bits: the identity and its non-nullable reference type.
        generatedText.Should().Contain("(global::Koan.Data.Core.Model.EntityMemberFlags)16385)");
        generatedText.Should().Contain("GetProperty(\"Total\", global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.Instance, null, typeof(decimal)");
        generatedText.Should().Contain("static e => ((global::Sample.Order)e).Total");
        // Type facts are declarations too: the generator constructs them and the descriptor folds data source, adapter,
        // storage and traits; the trait argument carries only what is matched by name (none here).
        generatedText.Should().Contain("new global::System.Attribute[] { new global::Koan.Data.Abstractions.Annotations.DataSourceAttribute((string)(\"primary\")), new global::Koan.Data.Abstractions.DataAdapterAttribute((string)(\"postgres\")), new global::Koan.Data.Abstractions.Annotations.StorageAttribute() { Name = (string?)(\"orders\"), Namespace = (string?)(\"sales\") }");
        generatedText.Should().Contain("new global::Koan.Data.SoftDelete.SoftDeleteAttribute()");
        generatedText.Should().Contain("new global::Koan.Web.Authorization.AuditAttribute()");
        generatedText.Should().Contain("new global::Koan.Data.Abstractions.Annotations.StreamChangesAttribute()");
        generatedText.Should().Contain("(global::Koan.Data.Abstractions.Annotations.EntityTraitKind)0));");
        generatedText.Should().NotContain("EntityTraitKind)7");

        // The type's own declarations and those its base types contribute arrive apart (the policy reads only its own).
        generatedText.Should().Contain(
            "new global::System.Attribute[] { new global::Koan.Data.Abstractions.Annotations.DataSourceAttribute((string)(\"child\")) }," + Environment.NewLine +
            "            new global::System.Attribute[] { new global::Koan.Data.Abstractions.Annotations.StorageAttribute() { Name = (string?)(\"stored_rows\") } },");

        // A non-public or init-only setter, the identity's or any member's, is reached through an UnsafeAccessor on its
        // own type, not by reflection; a get-only member has no setter.
        generatedText.Should().Contain("EntityDescriptor.Register<global::Sample.InitIdEntity, string>");
        generatedText.Should().Contain("EntityDescriptor.Register<global::Sample.PrivateSetIdEntity, string>");
        generatedText.Should().Contain("UnsafeAccessorKind.Method, Name = \"set_Id\")]");
        generatedText.Should().Contain("(global::Sample.InitIdEntity target, string value);");
        generatedText.Should().Contain("(global::Sample.PrivateSetIdEntity target, string value);");
        generatedText.Should().Contain("UnsafeAccessorKind.Method, Name = \"set_Sealed\")]");
        generatedText.Should().Contain("UnsafeAccessorKind.Method, Name = \"set_Fixed\")]");
        generatedText.Should().Contain("static e => ((global::Sample.PrivateSetIdEntity)e).Label, null, ");

        // One declared on a generic type cannot be named by generated code: KOAN0006 says so, and the Entity is declared
        // with the reflective build, so the host's catalog still knows it.
        generatedText.Should().NotContain("EntityDescriptor.Register<global::Sample.GenericBaseIdEntity");
        generatedText.Should().Contain("EntityDescriptor.Declare<global::Sample.GenericBaseIdEntity, string>();");
        diagnostics.Where(static d => d.Id == "KOAN0006").Should().ContainSingle()
            .Which.GetMessage().Should().Contain("GenericBaseIdEntity").And.Contain("GenericIdentityBase<int>");

        // Every other concrete Entity the member table cannot describe is declared the same way; one generated code
        // cannot name is reached from its nearest nameable containing type.
        generatedText.Should().Contain("EntityDescriptor.Declare<global::Sample.CollidingEntity, string>();");
        generatedText.Should().Contain("EntityDescriptor.Declare<global::Sample.ReservedFieldEntity, string>();");
        generatedText.Should().Contain("EntityDescriptor.Declare(typeof(global::Sample.Holder).GetNestedType(\"Hidden\", global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic)!);");
        generatedText.Should().NotContain("AbstractEntity");
        generatedText.Should().NotContain("GenericEntity");

        // Declarations are re-emitted as constructions the descriptor folds; the generator does not interpret them. One
        // generated code cannot construct (a private attribute) sends its Entity to the reflective build.
        generatedText.Should().Contain("EntityDescriptor.Register<global::Sample.Ranked, string>");
        generatedText.Should().Contain("declarations: new global::System.Attribute[] { new global::Koan.Data.Abstractions.Annotations.RankAttribute((int)(3), (string[])(new string[] { (string)(\"a\") })) { Kind = (global::Koan.Data.Abstractions.Annotations.DeleteBehavior)((global::Koan.Data.Abstractions.Annotations.DeleteBehavior)(2)) }, new global::System.ComponentModel.DataAnnotations.RequiredAttribute() }");
        generatedText.Should().Contain("new global::System.Attribute[] { new global::Koan.Data.Abstractions.Annotations.RankAttribute((int)(1), (string[])(new string[] {  })) }");
        generatedText.Should().NotContain("EntityDescriptor.Register<global::Sample.Guarded");
        generatedText.Should().Contain("EntityDescriptor.Declare<global::Sample.Guarded, string>();");
    }

    [Fact]
    public void Generates_prior_names_on_the_member_for_RenamedFrom_properties()
    {
        const string source = Preamble + """
            namespace Koan.Data.Abstractions.Annotations
            {
                [AttributeUsage(AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
                public sealed class RenamedFromAttribute : Attribute, IEntityDeclaration
                {
                    public RenamedFromAttribute(string priorName) => PriorName = priorName;
                    public string PriorName { get; }
                }
            }

            """;

        var specSource = source + """
            namespace Sample
            {
                public sealed class Customer : IEntity<string>
                {
                    public string Id { get; set; } = "";

                    [RenamedFrom("FullName")]
                    [RenamedFrom("CustomerName")]
                    public string Name { get; set; } = "";
                }
            }
            """;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var tree = CSharpSyntaxTree.ParseText(specSource, parseOptions, "RenamedAliasGeneratorTest.cs");

        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "Koan.RenamedAliasGeneratorTest",
            [tree],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var generator = new RegistrySourceGenerator();
        var driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], parseOptions: parseOptions);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);

        diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error).Should().BeEmpty();
        var compileErrors = outputCompilation.GetDiagnostics()
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        compileErrors.Should().BeEmpty(string.Join(Environment.NewLine, compileErrors.Select(static e => e.ToString())));

        var generatedText = string.Join(
            Environment.NewLine,
            outputCompilation.SyntaxTrees
                .Where(t => t != tree)
                .Select(static t => t.ToString()));

        generatedText.Should().Contain("EntityDescriptor.Register<global::Sample.Customer, string>");
        generatedText.Should().Contain("GetProperty(\"Name\", global::System.Reflection.BindingFlags.Public");
        // [RenamedFrom] is a declaration like any other: re-emitted in order, folded by the member.
        generatedText.Should().Contain("new global::Koan.Data.Abstractions.Annotations.RenamedFromAttribute((string)(\"FullName\")), new global::Koan.Data.Abstractions.Annotations.RenamedFromAttribute((string)(\"CustomerName\"))");
    }

    [Fact]
    public async Task KOAN016_fires_on_empty_conflicting_or_duplicate_RenamedFrom_aliases_and_stays_silent_when_valid()
    {
        const string source = """
            using System;
            using Koan.Data.Abstractions;
            using Koan.Data.Abstractions.Annotations;

            namespace Koan.Data.Abstractions
            {
                public interface IEntity { }
            }

            namespace Koan.Data.Abstractions.Annotations
            {
                [AttributeUsage(AttributeTargets.Property, AllowMultiple = true, Inherited = true)]
                public sealed class RenamedFromAttribute : Attribute
                {
                    public RenamedFromAttribute(string priorName) => PriorName = priorName;
                    public string PriorName { get; }
                }
            }

            namespace Sample
            {
                public sealed class BadEmptyAlias : IEntity
                {
                    [RenamedFrom("   ")]
                    public string Name { get; set; } = "";
                }

                public sealed class BadExistingPropertyCollision : IEntity
                {
                    [RenamedFrom("email")]
                    public string Name { get; set; } = "";

                    public string Email { get; set; } = "";
                }

                public sealed class BadDuplicateAlias : IEntity
                {
                    [RenamedFrom("LegacyTitle")]
                    public string Title { get; set; } = "";

                    [RenamedFrom("legacytitle")]
                    public string Headline { get; set; } = "";
                }

                public sealed class ValidAliases : IEntity
                {
                    [RenamedFrom("FullName")]
                    [RenamedFrom("CustomerName")]
                    public string Name { get; set; } = "";

                    [RenamedFrom("EmailAddr")]
                    public string Email { get; set; } = "";
                }
            }
            """;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, "RenamedFromAnalyzerTest.cs");

        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "Koan.RenamedFromAnalyzerTest",
            [tree],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var withAnalyzers = compilation.WithAnalyzers([new EntityAnnotationAnalyzer()]);
        var diagnostics = await withAnalyzers.GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        var koan016 = diagnostics.Where(static d => d.Id == "KOAN016").ToArray();

        koan016.Should().HaveCount(3);
        koan016.Should().OnlyContain(static d => d.Severity == DiagnosticSeverity.Error);
        koan016.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("BadEmptyAlias.Name"));
        koan016.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("BadExistingPropertyCollision.Name"));
        koan016.Select(static d => d.GetMessage()).Should().Contain(m => m.Contains("BadDuplicateAlias"));
        koan016.Select(static d => d.GetMessage()).Should().NotContain(m => m.Contains("ValidAliases"));
    }
}
