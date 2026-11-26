using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Koan.Core.Registry.Generators;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EntityAnnotationAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor IndexOrLexicalOnExcludedProperty = new(
        id: "KOAN001",
        title: "Index or lexical attribute on non-indexable property",
        messageFormat: "Property '{0}.{1}' cannot combine [{2}] with [{3}]",
        category: "Koan.Data",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Properties marked [Classified], [IgnoreStorage], or [NotMapped] cannot participate in [Index] or [Lexical] declarations.");

    private static readonly DiagnosticDescriptor InvalidClassifiedProperty = new(
        id: "KOAN002",
        title: "Classified attribute requires writable string property",
        messageFormat: "Property '{0}.{1}' carries [Classified] and must be a readable and writable non-init string property",
        category: "Koan.Classification",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Classification field encryption operates only on readable and writable non-init string properties.");

    private static readonly DiagnosticDescriptor InvalidParentTarget = new(
        id: "KOAN003",
        title: "Parent attribute target must implement IEntity",
        messageFormat: "Property '{0}.{1}' declares [Parent(typeof({2}))], which does not implement Koan.Data.Abstractions.IEntity",
        category: "Koan.Data",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Parent relationships must target a type implementing Koan.Data.Abstractions.IEntity.");

    private static readonly DiagnosticDescriptor TimestampOrParentOnExcludedProperty = new(
        id: "KOAN004",
        title: "Timestamp or parent attribute on excluded or classified property",
        messageFormat: "Property '{0}.{1}' cannot combine [{2}] with [{3}]",
        category: "Koan.Data",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Properties marked [Timestamp] or [Parent] must be persisted plaintext and cannot combine with [IgnoreStorage], [NotMapped], or [Classified].");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
        IndexOrLexicalOnExcludedProperty,
        InvalidClassifiedProperty,
        InvalidParentTarget,
        TimestampOrParentOnExcludedProperty);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            var compilation = compilationContext.Compilation;
            var indexAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.IndexAttribute");
            var lexicalAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.LexicalAttribute");
            var classifiedAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.ClassifiedAttribute");
            var ignoreStorageAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.IgnoreStorageAttribute");
            var notMappedAttribute = compilation.GetTypeByMetadataName("System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute");
            var parentAttribute = compilation.GetTypeByMetadataName("Koan.Data.Core.Relationships.ParentAttribute");
            var timestampAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.TimestampAttribute");
            var entityInterface = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.IEntity");

            var hasAnyAttributeSymbol =
                indexAttribute is not null ||
                lexicalAttribute is not null ||
                classifiedAttribute is not null ||
                parentAttribute is not null ||
                timestampAttribute is not null;

            if (!hasAnyAttributeSymbol)
            {
                return;
            }

            compilationContext.RegisterSymbolAction(
                symbolContext => AnalyzeNamedType(
                    symbolContext,
                    indexAttribute,
                    lexicalAttribute,
                    classifiedAttribute,
                    ignoreStorageAttribute,
                    notMappedAttribute,
                    parentAttribute,
                    timestampAttribute,
                    entityInterface),
                SymbolKind.NamedType);
        });
    }

    private static void AnalyzeNamedType(
        SymbolAnalysisContext context,
        INamedTypeSymbol? indexAttribute,
        INamedTypeSymbol? lexicalAttribute,
        INamedTypeSymbol? classifiedAttribute,
        INamedTypeSymbol? ignoreStorageAttribute,
        INamedTypeSymbol? notMappedAttribute,
        INamedTypeSymbol? parentAttribute,
        INamedTypeSymbol? timestampAttribute,
        INamedTypeSymbol? entityInterface)
    {
        if (context.Symbol is not INamedTypeSymbol type || type.TypeKind != TypeKind.Class)
        {
            return;
        }

        var typeName = type.Name;
        var cancellationToken = context.CancellationToken;

        foreach (var member in type.GetMembers())
        {
            if (member is not IPropertySymbol property)
            {
                continue;
            }

            var classifiedAttr = FindAttribute(property, classifiedAttribute);
            var ignoreStorageAttr = FindAttribute(property, ignoreStorageAttribute);
            var notMappedAttr = FindAttribute(property, notMappedAttribute);

            var exclusionName = classifiedAttr is not null
                ? "Classified"
                : ignoreStorageAttr is not null
                    ? "IgnoreStorage"
                    : notMappedAttr is not null
                        ? "NotMapped"
                        : null;

            if (exclusionName is not null)
            {
                if (FindAttribute(property, indexAttribute) is { } propIndexAttr)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        IndexOrLexicalOnExcludedProperty,
                        GetAttributeLocation(propIndexAttr, property, cancellationToken),
                        typeName,
                        property.Name,
                        "Index",
                        exclusionName));
                }

                if (FindAttribute(property, lexicalAttribute) is { } propLexicalAttr)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        IndexOrLexicalOnExcludedProperty,
                        GetAttributeLocation(propLexicalAttr, property, cancellationToken),
                        typeName,
                        property.Name,
                        "Lexical",
                        exclusionName));
                }
            }

            if (classifiedAttr is not null)
            {
                if (property.Type.SpecialType != SpecialType.System_String
                    || property.GetMethod is null
                    || property.SetMethod is null
                    || property.SetMethod.IsInitOnly)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        InvalidClassifiedProperty,
                        GetAttributeLocation(classifiedAttr, property, cancellationToken),
                        typeName,
                        property.Name));
                }
            }

            var parentAttr = FindAttribute(property, parentAttribute);
            if (parentAttr is not null && entityInterface is not null)
            {
                if (parentAttr.ConstructorArguments.Length == 1
                    && parentAttr.ConstructorArguments[0].Kind == TypedConstantKind.Type
                    && parentAttr.ConstructorArguments[0].Value is ITypeSymbol parentTarget
                    && !ContainsErrorType(parentTarget)
                    && !ImplementsOrEquals(parentTarget, entityInterface))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        InvalidParentTarget,
                        GetAttributeLocation(parentAttr, property, cancellationToken),
                        typeName,
                        property.Name,
                        parentTarget.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                }
            }

            if (exclusionName is not null)
            {
                if (FindAttribute(property, timestampAttribute) is { } timestampAttr)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        TimestampOrParentOnExcludedProperty,
                        GetAttributeLocation(timestampAttr, property, cancellationToken),
                        typeName,
                        property.Name,
                        "Timestamp",
                        exclusionName));
                }

                if (parentAttr is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        TimestampOrParentOnExcludedProperty,
                        GetAttributeLocation(parentAttr, property, cancellationToken),
                        typeName,
                        property.Name,
                        "Parent",
                        exclusionName));
                }
            }
        }

        if (indexAttribute is not null && (classifiedAttribute is not null || ignoreStorageAttribute is not null || notMappedAttribute is not null))
        {
            foreach (var attr in type.GetAttributes())
            {
                if (attr.AttributeClass is null || !InheritsFrom(attr.AttributeClass, indexAttribute))
                {
                    continue;
                }

                foreach (var namedArg in attr.NamedArguments)
                {
                    if (!string.Equals(namedArg.Key, "Fields", StringComparison.Ordinal)
                        || namedArg.Value.Kind != TypedConstantKind.Array)
                    {
                        continue;
                    }

                    foreach (var item in namedArg.Value.Values)
                    {
                        if (item.Value is not string fieldName || string.IsNullOrWhiteSpace(fieldName))
                        {
                            continue;
                        }

                        var targetProperty = FindPropertyInHierarchy(type, fieldName);
                        if (targetProperty is null)
                        {
                            continue;
                        }

                        var targetExclusion = FindAttribute(targetProperty, classifiedAttribute) is not null
                            ? "Classified"
                            : FindAttribute(targetProperty, ignoreStorageAttribute) is not null
                                ? "IgnoreStorage"
                                : FindAttribute(targetProperty, notMappedAttribute) is not null
                                    ? "NotMapped"
                                    : null;

                        if (targetExclusion is not null)
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                IndexOrLexicalOnExcludedProperty,
                                GetAttributeLocation(attr, type, cancellationToken),
                                typeName,
                                targetProperty.Name,
                                "Index",
                                targetExclusion));
                        }
                    }
                }
            }
        }
    }

    private static AttributeData? FindAttribute(ISymbol symbol, INamedTypeSymbol? attributeSymbol)
    {
        if (attributeSymbol is null)
        {
            return null;
        }

        foreach (var attributeData in symbol.GetAttributes())
        {
            if (attributeData.AttributeClass is null)
            {
                continue;
            }

            if (InheritsFrom(attributeData.AttributeClass, attributeSymbol))
            {
                return attributeData;
            }
        }

        return null;
    }

    private static Location GetAttributeLocation(
        AttributeData attribute,
        ISymbol fallbackSymbol,
        CancellationToken cancellationToken)
    {
        var syntaxLocation = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation();
        if (syntaxLocation is not null && syntaxLocation.IsInSource)
        {
            return syntaxLocation;
        }

        return fallbackSymbol.Locations.FirstOrDefault(static loc => loc.IsInSource) ?? Location.None;
    }

    private static IPropertySymbol? FindPropertyInHierarchy(INamedTypeSymbol type, string propertyName)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers(propertyName))
            {
                if (member is IPropertySymbol property)
                {
                    return property;
                }
            }
        }

        return null;
    }

    private static bool ContainsErrorType(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Error)
        {
            return true;
        }

        if (type is INamedTypeSymbol named && named.IsGenericType)
        {
            foreach (var arg in named.TypeArguments)
            {
                if (ContainsErrorType(arg))
                {
                    return true;
                }
            }
        }
        else if (type is IArrayTypeSymbol array)
        {
            return ContainsErrorType(array.ElementType);
        }

        return false;
    }

    private static bool ImplementsOrEquals(ITypeSymbol type, INamedTypeSymbol interfaceSymbol)
    {
        if (SymbolEqualityComparer.Default.Equals(type, interfaceSymbol))
        {
            return true;
        }

        foreach (var iface in type.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(iface, interfaceSymbol))
            {
                return true;
            }
        }

        return false;
    }

    private static bool InheritsFrom(INamedTypeSymbol candidate, INamedTypeSymbol baseType)
    {
        var current = candidate;
        while (current is not null)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }

            current = current.BaseType;
        }

        return false;
    }
}
