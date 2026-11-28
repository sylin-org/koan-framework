using AwesomeAssertions;
using Koan.Core.Registry.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Koan.Core.Tests.Specs.Generators;

public sealed class EntityShapeSourceGeneratorSpec
{
    private const string Preamble = """
        using System;
        using Koan.Data.Abstractions;
        using Koan.Data.Abstractions.Annotations;
        using Koan.Data.Abstractions.Naming;
        using Koan.Data.SoftDelete;
        using Koan.Web.Authorization;

        namespace Koan.Core.Hosting.Registry
        {
            public static class KoanRegistry { }
        }

        namespace Koan.Data.Abstractions
        {
            public interface IEntity { }
            public interface IEntity<TKey> : IEntity { TKey Id { get; } }

            [AttributeUsage(AttributeTargets.Property)]
            public sealed class IdentifierAttribute : Attribute { }

            [AttributeUsage(AttributeTargets.Class, Inherited = true)]
            public sealed class DataAdapterAttribute : Attribute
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

            public interface IEntityTraitAttribute { EntityTraitKind Traits { get; } }

            [AttributeUsage(AttributeTargets.Class, Inherited = false)]
            public sealed class DataSourceAttribute : Attribute
            {
                public string Name { get; }
                public DataSourceAttribute(string name) => Name = name;
            }

            [AttributeUsage(AttributeTargets.Class, Inherited = true)]
            public sealed class StorageAttribute : Attribute
            {
                public string? Name { get; init; }
                public string? Namespace { get; init; }
            }

            [AttributeUsage(AttributeTargets.Class, Inherited = false)]
            public sealed class StorageNamingAttribute : Attribute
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

        namespace Koan.Data.Core.Model
        {
            public sealed record EntityStorageBinding(string? Name, string? Namespace, Koan.Data.Abstractions.Naming.StorageNamingStyle? NamingStyle);

            public readonly record struct GeneratedEntityShapeSpec<TEntity>(
                Type KeyType,
                Type RootType,
                Type? VariantType,
                string IdPropertyName,
                Func<object, object?> GetIdBoxed,
                Action<object, object?>? SetIdBoxed,
                string? DeclaredDataSource,
                string? DeclaredAdapter,
                EntityStorageBinding? StorageBinding,
                Koan.Data.Abstractions.Annotations.EntityTraitKind Traits,
                Func<string, Func<object, object?>?>? PropertyGetterLookup)
                where TEntity : class, Koan.Data.Abstractions.IEntity;

            public static class EntityShapeRegistry
            {
                public static void Register<TEntity, TKey>(Func<GeneratedEntityShapeSpec<TEntity>> specFactory)
                    where TEntity : class, Koan.Data.Abstractions.IEntity<TKey>
                    where TKey : notnull { }
            }
        }
        """;

    [Fact]
    public void Generates_EntityShapeRegistry_registration_and_GetProp_helper_and_skips_ineligible_entities()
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

                public sealed class InitIdEntity : IEntity<string>
                {
                    public string Id { get; init; } = "";
                }

                public sealed class PrivateSetIdEntity : IEntity<string>
                {
                    public string Id { get; private set; } = "";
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

        generatedText.Should().Contain("EntityShapeRegistry.Register<global::Sample.Order, string>");
        generatedText.Should().Contain("GetProp_0");
        generatedText.Should().Contain("\"Total\" => static e => ((global::Sample.Order)e).Total");
        generatedText.Should().Contain("(global::Koan.Data.Abstractions.Annotations.EntityTraitKind)7");

        generatedText.Should().NotContain("InitIdEntity");
        generatedText.Should().NotContain("PrivateSetIdEntity");
        generatedText.Should().NotContain("CollidingEntity");
        generatedText.Should().NotContain("ReservedFieldEntity");
        generatedText.Should().NotContain("AbstractEntity");
        generatedText.Should().NotContain("GenericEntity");
    }
}
