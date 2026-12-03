using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Koan.Core.Registry.Generators;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EntityAnnotationAnalyzer : DiagnosticAnalyzer
{
    private static readonly char[] PlaceholderSeparators = { ':', ',' };

    private static readonly DiagnosticDescriptor IndexOrSearchableOnExcludedProperty = new(
        id: "KOAN001",
        title: "Index or searchable attribute on non-indexable property",
        messageFormat: "Property '{0}.{1}' cannot combine [{2}] with [{3}]",
        category: "Koan.Data",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Properties marked [Classified], [IgnoreStorage], or [NotMapped] cannot participate in [Index] or [Searchable] declarations.");

    private static readonly DiagnosticDescriptor InvalidClassifiedProperty = new(
        id: "KOAN002",
        title: "Classified attribute requires a string property with a setter",
        messageFormat: "Property '{0}.{1}' carries [Classified] and must be a readable string property with a setter (it may be private or init-only)",
        category: "Koan.Classification",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Classification field encryption operates only on readable string properties with a setter, of any accessibility: the read sets the plaintext back through it.");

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

    private static readonly DiagnosticDescriptor UnderstandTargetMissingProperty = new(
        id: "KOAN005",
        title: "Understand target requires matching writable property",
        messageFormat: "Type '{0}' declares [Understand<{1}>] but has no accessible writable property of type '{1}'",
        category: "Koan.AI",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Types decorated with [Understand<T>] must expose an accessible writable non-init property whose type equals or is assignable from T.");

    private static readonly DiagnosticDescriptor ClassifiedPropertyInPrompt = new(
        id: "KOAN006",
        title: "Privileged or classified property used in AI prompt without [AllowClassifiedAi]",
        messageFormat: "Property '{0}.{1}' carries [Privileged] or [Classified] and cannot be used in an AI prompt without [AllowClassifiedAi]",
        category: "Koan.Classification",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Properties marked [Privileged] or [Classified] (including [Pii], [Phi], [Pci], and [Secret]) cannot flow into [Prompt] templates or prompt interpolations unless [AllowClassifiedAi] is explicitly declared.");

    private static readonly DiagnosticDescriptor UnderstandTargetUsesObjectOrDynamic = new(
        id: "KOAN007",
        title: "Understand target must not use object or dynamic",
        messageFormat: "Type '{0}' uses [Understand<{1}>] with '{2}', which prevents strict JSON Schema generation",
        category: "Koan.AI",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Structured understanding targets in [Understand<T>] cannot be object or dynamic, nor declare public readable properties of type object or dynamic.");

    private static readonly DiagnosticDescriptor ToolsTargetMissingMcp = new(
        id: "KOAN008",
        title: "Tools target entity requires [Mcp] or [McpEntity]",
        messageFormat: "Agent '{0}' declares [Tools<{1}>], but entity '{1}' is not decorated with [Mcp] or [McpEntity]",
        category: "Koan.AI",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Entities referenced in [Tools<...>] must carry [Mcp] or [McpEntity] so governed MCP tools are projected.");

    private static readonly DiagnosticDescriptor InvalidAiTemplatePlaceholder = new(
        id: "KOAN009",
        title: "AI template references unknown property",
        messageFormat: "Template on '{0}' references unknown property '{1}' on type '{2}'",
        category: "Koan.AI",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Placeholders in [Prompt] and [Embed]/[Embedding] templates must match public readable instance properties on the bound input type.");

    private static readonly DiagnosticDescriptor InvalidConcurrencyToken = new(
        id: "KOAN010",
        title: "Invalid or duplicate concurrency token property",
        messageFormat: "Concurrency token on '{0}': {1}",
        category: "Koan.Data",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "At most one [Version], [ConcurrencyToken], or [ConcurrencyCheck] property is allowed per entity, and it must have type long, int, or string with both a getter and a setter.");

    private static readonly DiagnosticDescriptor InvalidEntityPropertyName = new(
        id: "KOAN011",
        title: "Entity property name conflicts with Koan persistence rules",
        messageFormat: "Entity '{0}' has invalid property declaration: {1}",
        category: "Koan.Data",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Entities cannot declare the reserved '__koan_type' field or public properties whose names differ only by case.");

    private static readonly DiagnosticDescriptor SensitivePropertyInEmbedding = new(
        id: "KOAN012",
        title: "Sensitive property referenced in [Embedding] without opt-in",
        messageFormat: "[Embedding] on '{0}' cannot reference sensitive property '{1}': {2}",
        category: "Koan.Classification",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "[Embedding] and [Embed] Template/Properties cannot reference [Privileged] or [Classified] properties without [AllowClassifiedAi], and [Secret] / write-only properties are forbidden unconditionally.");

    private static readonly DiagnosticDescriptor ConflictingSensitivityAttributes = new(
        id: "KOAN013",
        title: "Conflicting sensitivity or storage exclusion attributes on property",
        messageFormat: "Property '{0}.{1}' {2}",
        category: "Koan.Classification",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Properties cannot combine [Privileged] directly with [Classified] (since [Classified] inherits [Privileged]), nor combine [Classified] with [IgnoreStorage] or [NotMapped].");

    private static readonly DiagnosticDescriptor InvalidTtlProperty = new(
        id: "KOAN014",
        title: "Ttl attribute requires a temporal property type",
        messageFormat: "Property '{0}.{1}' carries [Ttl] and must have type DateTimeOffset, DateTimeOffset?, DateTime, or DateTime?",
        category: "Koan.Data",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "[Ttl] retention tracking operates only on DateTimeOffset, DateTimeOffset?, DateTime, or DateTime? properties.");

    private static readonly DiagnosticDescriptor InvalidSetNullParentProperty = new(
        id: "KOAN015",
        title: "Parent SetNull delete behavior requires nullable property",
        messageFormat: "Property '{0}.{1}' declares OnDelete = DeleteBehavior.SetNull on non-nullable value type '{2}'",
        category: "Koan.Data",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "DeleteBehavior.SetNull assigns null to the foreign key property when the parent is deleted and cannot be used on a non-nullable value type.");

    private static readonly DiagnosticDescriptor InvalidRenamedFromAttribute = new(
        id: "KOAN016",
        title: "Invalid or conflicting [RenamedFrom] alias",
        messageFormat: "Property '{0}.{1}' declares invalid [RenamedFrom]: {2}",
        category: "Koan.Data",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "[RenamedFrom(prior)] must specify a non-empty prior name that does not match an existing property on the entity or duplicate a prior name claimed by another property.");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
        IndexOrSearchableOnExcludedProperty,
        InvalidClassifiedProperty,
        InvalidParentTarget,
        TimestampOrParentOnExcludedProperty,
        UnderstandTargetMissingProperty,
        ClassifiedPropertyInPrompt,
        UnderstandTargetUsesObjectOrDynamic,
        ToolsTargetMissingMcp,
        InvalidAiTemplatePlaceholder,
        InvalidConcurrencyToken,
        InvalidEntityPropertyName,
        SensitivePropertyInEmbedding,
        ConflictingSensitivityAttributes,
        InvalidTtlProperty,
        InvalidSetNullParentProperty,
        InvalidRenamedFromAttribute);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static compilationContext =>
        {
            var compilation = compilationContext.Compilation;
            var indexAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.IndexAttribute");
            var uniqueAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.UniqueAttribute");
            var searchableAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.SearchableAttribute");
            var ttlAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.TtlAttribute");
            var privilegedAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.PrivilegedAttribute");
            var classifiedAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.ClassifiedAttribute");
            var secretAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.SecretAttribute");
            var ignoreStorageAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.IgnoreStorageAttribute");
            var notMappedAttribute = compilation.GetTypeByMetadataName("System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute");
            var parentAttribute = compilation.GetTypeByMetadataName("Koan.Data.Core.Relationships.ParentAttribute");
            var genericParentAttribute = compilation.GetTypeByMetadataName("Koan.Data.Core.Relationships.ParentAttribute`1");
            var dateTimeOffsetType = compilation.GetTypeByMetadataName("System.DateTimeOffset");
            var timestampAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.TimestampAttribute");
            var renamedFromAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.RenamedFromAttribute");
            var versionAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.VersionAttribute");
            var concurrencyTokenAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.ConcurrencyTokenAttribute");
            var concurrencyCheckAttribute = compilation.GetTypeByMetadataName("System.ComponentModel.DataAnnotations.ConcurrencyCheckAttribute");
            var entityInterface = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.IEntity");
            var understandAttribute = compilation.GetTypeByMetadataName("Koan.AI.UnderstandAttribute`1");
            var promptAttribute = compilation.GetTypeByMetadataName("Koan.AI.PromptAttribute");
            var allowClassifiedAiAttribute = compilation.GetTypeByMetadataName("Koan.AI.AllowClassifiedAiAttribute");
            var toolsAttribute = compilation.GetTypeByMetadataName("Koan.AI.ToolsAttribute");
            var mcpEntityAttribute = compilation.GetTypeByMetadataName("Koan.Mcp.McpEntityAttribute");
            var mcpAttribute = compilation.GetTypeByMetadataName("Koan.Mcp.McpAttribute");
            var embeddingAttribute = compilation.GetTypeByMetadataName("Koan.Data.AI.Attributes.EmbeddingAttribute");
            var aiImageBase = compilation.GetTypeByMetadataName("Koan.AI.AiImage`1");
            var aiSpeechBase = compilation.GetTypeByMetadataName("Koan.AI.AiSpeech`1");
            var aiJudgeBase = compilation.GetTypeByMetadataName("Koan.AI.AiJudge`1");
            var aiPlaybookBase = compilation.GetTypeByMetadataName("Koan.AI.AiPlaybook`2");
            var jsonElementType = compilation.GetTypeByMetadataName("System.Text.Json.JsonElement");
            var jsonNodeType = compilation.GetTypeByMetadataName("System.Text.Json.Nodes.JsonNode");
            var iDictionaryType = compilation.GetTypeByMetadataName("System.Collections.IDictionary");
            var genericIDictionaryType = compilation.GetTypeByMetadataName("System.Collections.Generic.IDictionary`2");
            var genericIReadOnlyDictionaryType = compilation.GetTypeByMetadataName("System.Collections.Generic.IReadOnlyDictionary`2");

            var hasAnyAttributeSymbol =
                indexAttribute is not null ||
                uniqueAttribute is not null ||
                searchableAttribute is not null ||
                ttlAttribute is not null ||
                privilegedAttribute is not null ||
                classifiedAttribute is not null ||
                parentAttribute is not null ||
                genericParentAttribute is not null ||
                timestampAttribute is not null ||
                renamedFromAttribute is not null ||
                versionAttribute is not null ||
                concurrencyTokenAttribute is not null ||
                concurrencyCheckAttribute is not null ||
                entityInterface is not null ||
                understandAttribute is not null ||
                promptAttribute is not null ||
                toolsAttribute is not null ||
                embeddingAttribute is not null;

            if (!hasAnyAttributeSymbol)
            {
                return;
            }

            compilationContext.RegisterSymbolAction(
                symbolContext => AnalyzeNamedType(
                    symbolContext,
                    indexAttribute,
                    uniqueAttribute,
                    searchableAttribute,
                    ttlAttribute,
                    dateTimeOffsetType,
                    privilegedAttribute,
                    classifiedAttribute,
                    secretAttribute,
                    ignoreStorageAttribute,
                    notMappedAttribute,
                    parentAttribute,
                    genericParentAttribute,
                    timestampAttribute,
                    renamedFromAttribute,
                    versionAttribute,
                    concurrencyTokenAttribute,
                    concurrencyCheckAttribute,
                    entityInterface,
                    understandAttribute,
                    promptAttribute,
                    allowClassifiedAiAttribute,
                    toolsAttribute,
                    mcpEntityAttribute,
                    mcpAttribute,
                    embeddingAttribute,
                    aiImageBase,
                    aiSpeechBase,
                    aiJudgeBase,
                    aiPlaybookBase,
                    jsonElementType,
                    jsonNodeType,
                    iDictionaryType,
                    genericIDictionaryType,
                    genericIReadOnlyDictionaryType),
                SymbolKind.NamedType);

            if ((classifiedAttribute is not null || privilegedAttribute is not null) && (promptAttribute is not null || aiPlaybookBase is not null))
            {
                compilationContext.RegisterOperationAction(
                    operationContext => AnalyzeInterpolatedString(
                        operationContext,
                        privilegedAttribute,
                        classifiedAttribute,
                        promptAttribute,
                        allowClassifiedAiAttribute,
                        aiPlaybookBase),
                    OperationKind.InterpolatedString);
            }
        });
    }

    private static void AnalyzeNamedType(
        SymbolAnalysisContext context,
        INamedTypeSymbol? indexAttribute,
        INamedTypeSymbol? uniqueAttribute,
        INamedTypeSymbol? searchableAttribute,
        INamedTypeSymbol? ttlAttribute,
        INamedTypeSymbol? dateTimeOffsetType,
        INamedTypeSymbol? privilegedAttribute,
        INamedTypeSymbol? classifiedAttribute,
        INamedTypeSymbol? secretAttribute,
        INamedTypeSymbol? ignoreStorageAttribute,
        INamedTypeSymbol? notMappedAttribute,
        INamedTypeSymbol? parentAttribute,
        INamedTypeSymbol? genericParentAttribute,
        INamedTypeSymbol? timestampAttribute,
        INamedTypeSymbol? renamedFromAttribute,
        INamedTypeSymbol? versionAttribute,
        INamedTypeSymbol? concurrencyTokenAttribute,
        INamedTypeSymbol? concurrencyCheckAttribute,
        INamedTypeSymbol? entityInterface,
        INamedTypeSymbol? understandAttribute,
        INamedTypeSymbol? promptAttribute,
        INamedTypeSymbol? allowClassifiedAiAttribute,
        INamedTypeSymbol? toolsAttribute,
        INamedTypeSymbol? mcpEntityAttribute,
        INamedTypeSymbol? mcpAttribute,
        INamedTypeSymbol? embeddingAttribute,
        INamedTypeSymbol? aiImageBase,
        INamedTypeSymbol? aiSpeechBase,
        INamedTypeSymbol? aiJudgeBase,
        INamedTypeSymbol? aiPlaybookBase,
        INamedTypeSymbol? jsonElementType,
        INamedTypeSymbol? jsonNodeType,
        INamedTypeSymbol? iDictionaryType,
        INamedTypeSymbol? genericIDictionaryType,
        INamedTypeSymbol? genericIReadOnlyDictionaryType)
    {
        if (context.Symbol is not INamedTypeSymbol type
            || type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }

        var typeName = type.Name;
        var cancellationToken = context.CancellationToken;

        if (type.TypeKind == TypeKind.Class)
        {
            AnalyzeClassAnnotations(
                context,
                type,
                typeName,
                indexAttribute,
                uniqueAttribute,
                searchableAttribute,
                ttlAttribute,
                dateTimeOffsetType,
                privilegedAttribute,
                classifiedAttribute,
                ignoreStorageAttribute,
                notMappedAttribute,
                parentAttribute,
                genericParentAttribute,
                timestampAttribute,
                renamedFromAttribute,
                versionAttribute,
                concurrencyTokenAttribute,
                concurrencyCheckAttribute,
                entityInterface,
                understandAttribute,
                cancellationToken);
        }

        if (promptAttribute is not null && (classifiedAttribute is not null || privilegedAttribute is not null))
        {
            AnalyzePromptAttributes(
                context,
                type,
                promptAttribute,
                privilegedAttribute,
                classifiedAttribute,
                allowClassifiedAiAttribute,
                aiImageBase,
                aiJudgeBase,
                aiPlaybookBase,
                cancellationToken);
        }

        if (embeddingAttribute is not null && (classifiedAttribute is not null || privilegedAttribute is not null))
        {
            AnalyzeEmbeddingSensitivity(
                context,
                type,
                typeName,
                embeddingAttribute,
                privilegedAttribute,
                classifiedAttribute,
                secretAttribute,
                allowClassifiedAiAttribute,
                cancellationToken);
        }

        if (toolsAttribute is not null && entityInterface is not null)
        {
            AnalyzeToolsAttributes(
                context,
                type,
                typeName,
                toolsAttribute,
                entityInterface,
                mcpEntityAttribute,
                mcpAttribute,
                cancellationToken);
        }

        if (promptAttribute is not null || embeddingAttribute is not null)
        {
            AnalyzeTemplatePlaceholders(
                context,
                type,
                typeName,
                promptAttribute,
                embeddingAttribute,
                entityInterface,
                aiImageBase,
                aiSpeechBase,
                aiJudgeBase,
                aiPlaybookBase,
                jsonElementType,
                jsonNodeType,
                iDictionaryType,
                genericIDictionaryType,
                genericIReadOnlyDictionaryType,
                cancellationToken);
        }
    }

    private static void AnalyzeClassAnnotations(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        string typeName,
        INamedTypeSymbol? indexAttribute,
        INamedTypeSymbol? uniqueAttribute,
        INamedTypeSymbol? searchableAttribute,
        INamedTypeSymbol? ttlAttribute,
        INamedTypeSymbol? dateTimeOffsetType,
        INamedTypeSymbol? privilegedAttribute,
        INamedTypeSymbol? classifiedAttribute,
        INamedTypeSymbol? ignoreStorageAttribute,
        INamedTypeSymbol? notMappedAttribute,
        INamedTypeSymbol? parentAttribute,
        INamedTypeSymbol? genericParentAttribute,
        INamedTypeSymbol? timestampAttribute,
        INamedTypeSymbol? renamedFromAttribute,
        INamedTypeSymbol? versionAttribute,
        INamedTypeSymbol? concurrencyTokenAttribute,
        INamedTypeSymbol? concurrencyCheckAttribute,
        INamedTypeSymbol? entityInterface,
        INamedTypeSymbol? understandAttribute,
        CancellationToken cancellationToken)
    {

        foreach (var member in type.GetMembers())
        {
            if (member is not IPropertySymbol property)
            {
                continue;
            }

            var classifiedAttr = FindAttribute(property, classifiedAttribute);
            var ignoreStorageAttr = FindAttribute(property, ignoreStorageAttribute);
            var notMappedAttr = FindAttribute(property, notMappedAttribute);

            if (classifiedAttr is not null && privilegedAttribute is not null)
            {
                foreach (var propAttr in property.GetAttributes())
                {
                    if (propAttr.AttributeClass is not null
                        && InheritsFrom(propAttr.AttributeClass, privilegedAttribute)
                        && (classifiedAttribute is null || !InheritsFrom(propAttr.AttributeClass, classifiedAttribute)))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            ConflictingSensitivityAttributes,
                            GetAttributeLocation(propAttr, property, cancellationToken),
                            typeName,
                            property.Name,
                            "cannot combine [Privileged] directly with [Classified]; [Classified] already implies [Privileged]"));
                        break;
                    }
                }
            }

            if (classifiedAttr is not null && (ignoreStorageAttr is not null || notMappedAttr is not null))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    ConflictingSensitivityAttributes,
                    GetAttributeLocation(classifiedAttr, property, cancellationToken),
                    typeName,
                    property.Name,
                    "cannot combine [Classified] with [IgnoreStorage] or [NotMapped] because unpersisted properties are not encrypted at rest"));
            }

            var exclusionName = classifiedAttr is not null
                ? "Classified"
                : ignoreStorageAttr is not null
                    ? "IgnoreStorage"
                    : notMappedAttr is not null
                        ? "NotMapped"
                        : null;

            if (exclusionName is not null)
            {
                foreach (var propAttr in property.GetAttributes())
                {
                    if (propAttr.AttributeClass is null)
                    {
                        continue;
                    }

                    if (uniqueAttribute is not null && InheritsFrom(propAttr.AttributeClass, uniqueAttribute))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            IndexOrSearchableOnExcludedProperty,
                            GetAttributeLocation(propAttr, property, cancellationToken),
                            typeName,
                            property.Name,
                            "Unique",
                            exclusionName));
                    }
                    else if (indexAttribute is not null && InheritsFrom(propAttr.AttributeClass, indexAttribute))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            IndexOrSearchableOnExcludedProperty,
                            GetAttributeLocation(propAttr, property, cancellationToken),
                            typeName,
                            property.Name,
                            "Index",
                            exclusionName));
                    }
                    else if (searchableAttribute is not null && InheritsFrom(propAttr.AttributeClass, searchableAttribute))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            IndexOrSearchableOnExcludedProperty,
                            GetAttributeLocation(propAttr, property, cancellationToken),
                            typeName,
                            property.Name,
                            "Searchable",
                            exclusionName));
                    }
                }
            }

            if (classifiedAttr is not null)
            {
                if (property.Type.SpecialType != SpecialType.System_String
                    || property.GetMethod is null
                    || property.SetMethod is null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        InvalidClassifiedProperty,
                        GetAttributeLocation(classifiedAttr, property, cancellationToken),
                        typeName,
                        property.Name));
                }
            }

            var parentAttr = FindAttribute(property, parentAttribute) ?? FindAttribute(property, genericParentAttribute);
            if (parentAttr is not null)
            {
                if (entityInterface is not null)
                {
                    ITypeSymbol? parentTarget = null;
                    if (parentAttr.ConstructorArguments.Length == 1
                        && parentAttr.ConstructorArguments[0].Kind == TypedConstantKind.Type
                        && parentAttr.ConstructorArguments[0].Value is ITypeSymbol ctorTarget)
                    {
                        parentTarget = ctorTarget;
                    }
                    else if (genericParentAttribute is not null && parentAttr.AttributeClass is not null)
                    {
                        var constructed = FindConstructedTypeInHierarchy(parentAttr.AttributeClass, genericParentAttribute);
                        if (constructed is { TypeArguments.Length: 1 })
                        {
                            parentTarget = constructed.TypeArguments[0];
                        }
                    }

                    if (parentTarget is not null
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

                foreach (var namedArg in parentAttr.NamedArguments)
                {
                    if (string.Equals(namedArg.Key, "OnDelete", StringComparison.Ordinal)
                        && namedArg.Value.Value is int deleteBehavior
                        && deleteBehavior == 3
                        && property.Type.IsValueType
                        && !(property.Type is INamedTypeSymbol { IsGenericType: true } nullableType
                            && nullableType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            InvalidSetNullParentProperty,
                            GetAttributeLocation(parentAttr, property, cancellationToken),
                            typeName,
                            property.Name,
                            property.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                        break;
                    }
                }
            }

            var ttlAttr = FindAttribute(property, ttlAttribute);
            if (ttlAttr is not null && !ContainsErrorType(property.Type))
            {
                var unwrappedTtl = UnwrapNullable(property.Type);
                var isValidTtlType = unwrappedTtl.SpecialType == SpecialType.System_DateTime
                    || (dateTimeOffsetType is not null && SymbolEqualityComparer.Default.Equals(unwrappedTtl, dateTimeOffsetType));
                if (!isValidTtlType)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        InvalidTtlProperty,
                        GetAttributeLocation(ttlAttr, property, cancellationToken),
                        typeName,
                        property.Name));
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
                                IndexOrSearchableOnExcludedProperty,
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

        if (understandAttribute is not null)
        {
            AnalyzeUnderstandAttributes(context, type, typeName, understandAttribute, cancellationToken);
        }

        if (versionAttribute is not null || concurrencyTokenAttribute is not null || concurrencyCheckAttribute is not null)
        {
            AnalyzeConcurrencyTokens(
                context,
                type,
                typeName,
                versionAttribute,
                concurrencyTokenAttribute,
                concurrencyCheckAttribute,
                cancellationToken);
        }

        if (entityInterface is not null && ImplementsOrEquals(type, entityInterface))
        {
            AnalyzeEntityPropertyNames(context, type, typeName, cancellationToken);
        }

        if (renamedFromAttribute is not null)
        {
            AnalyzeRenamedFromAttributes(context, type, typeName, renamedFromAttribute, cancellationToken);
        }
    }

    private static void AnalyzeUnderstandAttributes(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        string typeName,
        INamedTypeSymbol understandAttribute,
        CancellationToken cancellationToken)
    {
        foreach (var attr in type.GetAttributes())
        {
            if (attr.AttributeClass is null)
            {
                continue;
            }

            var matchedGeneric = FindConstructedTypeInHierarchy(attr.AttributeClass, understandAttribute);
            if (matchedGeneric is null || matchedGeneric.TypeArguments.Length != 1)
            {
                continue;
            }

            var targetType = matchedGeneric.TypeArguments[0];
            if (ContainsErrorType(targetType))
            {
                continue;
            }

            var targetDisplay = targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var location = GetAttributeLocation(attr, type, cancellationToken);

            if (!HasAccessibleWritableProperty(type, targetType))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    UnderstandTargetMissingProperty,
                    location,
                    typeName,
                    targetDisplay));
            }

            if (IsObjectOrDynamic(targetType))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    UnderstandTargetUsesObjectOrDynamic,
                    location,
                    typeName,
                    targetDisplay,
                    targetDisplay));
            }
            else if (targetType is INamedTypeSymbol namedTarget)
            {
                var offendingProperty = FindPublicReadableObjectOrDynamicProperty(namedTarget);
                if (offendingProperty is not null)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        UnderstandTargetUsesObjectOrDynamic,
                        location,
                        typeName,
                        targetDisplay,
                        $"{offendingProperty.ContainingType.Name}.{offendingProperty.Name}"));
                }
            }
        }
    }

    private static void AnalyzePromptAttributes(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        INamedTypeSymbol promptAttribute,
        INamedTypeSymbol? privilegedAttribute,
        INamedTypeSymbol? classifiedAttribute,
        INamedTypeSymbol? allowClassifiedAiAttribute,
        INamedTypeSymbol? aiImageBase,
        INamedTypeSymbol? aiJudgeBase,
        INamedTypeSymbol? aiPlaybookBase,
        CancellationToken cancellationToken)
    {
        if (FindAttribute(type, allowClassifiedAiAttribute) is not null)
        {
            return;
        }

        var promptInputType = ResolvePromptInputType(type, aiImageBase, aiJudgeBase, aiPlaybookBase);

        foreach (var attr in type.GetAttributes())
        {
            if (attr.AttributeClass is null || !InheritsFrom(attr.AttributeClass, promptAttribute))
            {
                continue;
            }

            var template = ExtractPromptTemplate(attr);
            if (string.IsNullOrWhiteSpace(template))
            {
                continue;
            }

            ReportClassifiedPlaceholders(
                context,
                attr,
                type,
                template!,
                promptInputType,
                type,
                extraLookupTypes: null,
                privilegedAttribute,
                classifiedAttribute,
                allowClassifiedAiAttribute,
                cancellationToken);
        }

        foreach (var member in type.GetMembers())
        {
            if (member is not IMethodSymbol method)
            {
                continue;
            }

            if (FindAttribute(method, allowClassifiedAiAttribute) is not null)
            {
                continue;
            }

            List<INamedTypeSymbol>? parameterTypes = null;
            foreach (var attr in method.GetAttributes())
            {
                if (attr.AttributeClass is null || !InheritsFrom(attr.AttributeClass, promptAttribute))
                {
                    continue;
                }

                var template = ExtractPromptTemplate(attr);
                if (string.IsNullOrWhiteSpace(template))
                {
                    continue;
                }

                parameterTypes ??= method.Parameters
                    .Select(static p => UnwrapNullable(p.Type))
                    .OfType<INamedTypeSymbol>()
                    .ToList();

                ReportClassifiedPlaceholders(
                    context,
                    attr,
                    method,
                    template!,
                    promptInputType,
                    type,
                    parameterTypes,
                    privilegedAttribute,
                    classifiedAttribute,
                    allowClassifiedAiAttribute,
                    cancellationToken);
            }
        }
    }

    private static void ReportClassifiedPlaceholders(
        SymbolAnalysisContext context,
        AttributeData promptAttr,
        ISymbol fallbackSymbol,
        string template,
        INamedTypeSymbol? promptInputType,
        INamedTypeSymbol declaringType,
        List<INamedTypeSymbol>? extraLookupTypes,
        INamedTypeSymbol? privilegedAttribute,
        INamedTypeSymbol? classifiedAttribute,
        INamedTypeSymbol? allowClassifiedAiAttribute,
        CancellationToken cancellationToken)
    {
        var placeholders = ExtractPromptPlaceholders(template);
        if (placeholders.Count == 0)
        {
            return;
        }

        var reported = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
        var location = GetAttributeLocation(promptAttr, fallbackSymbol, cancellationToken);

        foreach (var segments in placeholders)
        {
            IPropertySymbol? classifiedProp = null;
            if (promptInputType is not null)
            {
                classifiedProp = FindClassifiedPropertyAlongPath(promptInputType, segments, privilegedAttribute, classifiedAttribute);
            }

            if (classifiedProp is null)
            {
                classifiedProp = FindClassifiedPropertyAlongPath(declaringType, segments, privilegedAttribute, classifiedAttribute);
            }

            if (classifiedProp is null && extraLookupTypes is not null)
            {
                foreach (var paramType in extraLookupTypes)
                {
                    classifiedProp = FindClassifiedPropertyAlongPath(paramType, segments, privilegedAttribute, classifiedAttribute);
                    if (classifiedProp is not null)
                    {
                        break;
                    }
                }
            }

            if (classifiedProp is null)
            {
                continue;
            }

            if (FindAttribute(classifiedProp, allowClassifiedAiAttribute) is not null)
            {
                continue;
            }

            if (!reported.Add(classifiedProp))
            {
                continue;
            }

            context.ReportDiagnostic(Diagnostic.Create(
                ClassifiedPropertyInPrompt,
                location,
                classifiedProp.ContainingType.Name,
                classifiedProp.Name));
        }
    }

    private static void AnalyzeInterpolatedString(
        OperationAnalysisContext context,
        INamedTypeSymbol? privilegedAttribute,
        INamedTypeSymbol? classifiedAttribute,
        INamedTypeSymbol? promptAttribute,
        INamedTypeSymbol? allowClassifiedAiAttribute,
        INamedTypeSymbol? aiPlaybookBase)
    {
        if (context.Operation is not IInterpolatedStringOperation interpolated)
        {
            return;
        }

        var containingSymbol = context.ContainingSymbol;
        if (containingSymbol is null)
        {
            return;
        }

        var containingType = containingSymbol as INamedTypeSymbol ?? containingSymbol.ContainingType;
        if (containingType is null)
        {
            return;
        }

        if (!IsPromptOrPlaybookContext(containingSymbol, containingType, promptAttribute, aiPlaybookBase))
        {
            return;
        }

        if (HasAllowClassifiedAi(containingSymbol, containingType, allowClassifiedAiAttribute))
        {
            return;
        }

        foreach (var part in interpolated.Parts)
        {
            if (part is not IInterpolationOperation interpolation)
            {
                continue;
            }

            foreach (var propRef in EnumeratePropertyReferences(interpolation.Expression))
            {
                var property = propRef.Property;
                if (FindSensitiveAttribute(property, privilegedAttribute, classifiedAttribute) is null)
                {
                    continue;
                }

                if (FindAttribute(property, allowClassifiedAiAttribute) is not null)
                {
                    continue;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    ClassifiedPropertyInPrompt,
                    propRef.Syntax.GetLocation(),
                    property.ContainingType.Name,
                    property.Name));
            }
        }
    }

    private static bool IsPromptOrPlaybookContext(
        ISymbol containingSymbol,
        INamedTypeSymbol containingType,
        INamedTypeSymbol? promptAttribute,
        INamedTypeSymbol? aiPlaybookBase)
    {
        if (promptAttribute is not null)
        {
            for (var current = containingSymbol; current is IMethodSymbol method; current = method.ContainingSymbol)
            {
                if (FindAttribute(method, promptAttribute) is not null)
                {
                    return true;
                }
            }

            if (FindAttribute(containingType, promptAttribute) is not null)
            {
                return true;
            }
        }

        return aiPlaybookBase is not null && FindConstructedTypeInHierarchy(containingType, aiPlaybookBase) is not null;
    }

    private static bool HasAllowClassifiedAi(
        ISymbol containingSymbol,
        INamedTypeSymbol containingType,
        INamedTypeSymbol? allowClassifiedAiAttribute)
    {
        if (allowClassifiedAiAttribute is null)
        {
            return false;
        }

        for (var current = containingSymbol; current is IMethodSymbol or IPropertySymbol; current = current.ContainingSymbol)
        {
            if (FindAttribute(current, allowClassifiedAiAttribute) is not null)
            {
                return true;
            }
        }

        return FindAttribute(containingType, allowClassifiedAiAttribute) is not null;
    }

    private static IEnumerable<IPropertyReferenceOperation> EnumeratePropertyReferences(IOperation? root)
    {
        if (root is null)
        {
            yield break;
        }

        var stack = new Stack<IOperation>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            if (current is IInterpolatedStringOperation)
            {
                continue;
            }

            if (current is IPropertyReferenceOperation propRef)
            {
                yield return propRef;
            }

            foreach (var child in current.ChildOperations)
            {
                stack.Push(child);
            }
        }
    }

    private static void AnalyzeToolsAttributes(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        string typeName,
        INamedTypeSymbol toolsAttribute,
        INamedTypeSymbol entityInterface,
        INamedTypeSymbol? mcpEntityAttribute,
        INamedTypeSymbol? mcpAttribute,
        CancellationToken cancellationToken)
    {
        CheckSymbolToolsAttributes(context, type, typeName, toolsAttribute, entityInterface, mcpEntityAttribute, mcpAttribute, cancellationToken);

        foreach (var member in type.GetMembers())
        {
            if (member is IMethodSymbol method)
            {
                CheckSymbolToolsAttributes(context, method, typeName, toolsAttribute, entityInterface, mcpEntityAttribute, mcpAttribute, cancellationToken);
            }
        }
    }

    private static void CheckSymbolToolsAttributes(
        SymbolAnalysisContext context,
        ISymbol symbol,
        string agentName,
        INamedTypeSymbol toolsAttribute,
        INamedTypeSymbol entityInterface,
        INamedTypeSymbol? mcpEntityAttribute,
        INamedTypeSymbol? mcpAttribute,
        CancellationToken cancellationToken)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass is null || !InheritsFrom(attr.AttributeClass, toolsAttribute))
            {
                continue;
            }

            var location = GetAttributeLocation(attr, symbol, cancellationToken);
            if (attr.AttributeClass.IsGenericType)
            {
                foreach (var targetType in attr.AttributeClass.TypeArguments)
                {
                    ValidateToolsTarget(context, agentName, targetType, location, entityInterface, mcpEntityAttribute, mcpAttribute);
                }
            }
            else if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Kind == TypedConstantKind.Array)
            {
                foreach (var item in attr.ConstructorArguments[0].Values)
                {
                    if (item.Value is ITypeSymbol targetType)
                    {
                        ValidateToolsTarget(context, agentName, targetType, location, entityInterface, mcpEntityAttribute, mcpAttribute);
                    }
                }
            }
        }
    }

    private static void ValidateToolsTarget(
        SymbolAnalysisContext context,
        string agentName,
        ITypeSymbol targetType,
        Location location,
        INamedTypeSymbol entityInterface,
        INamedTypeSymbol? mcpEntityAttribute,
        INamedTypeSymbol? mcpAttribute)
    {
        if (targetType.TypeKind == TypeKind.TypeParameter || ContainsErrorType(targetType))
        {
            return;
        }

        if (!ImplementsOrEquals(targetType, entityInterface))
        {
            return;
        }

        if (HasMcpEntityExposure(targetType, mcpEntityAttribute, mcpAttribute))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            ToolsTargetMissingMcp,
            location,
            agentName,
            targetType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
    }

    private static bool HasMcpEntityExposure(
        ITypeSymbol targetType,
        INamedTypeSymbol? mcpEntityAttribute,
        INamedTypeSymbol? mcpAttribute)
    {
        if (FindAttribute(targetType, mcpEntityAttribute) is not null || FindAttribute(targetType, mcpAttribute) is not null)
        {
            return true;
        }

        // McpAttribute has Inherited = true, so check base classes as well.
        if (mcpAttribute is not null && targetType is INamedTypeSymbol named)
        {
            for (var current = named.BaseType; current is not null; current = current.BaseType)
            {
                if (FindAttribute(current, mcpAttribute) is not null)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static void AnalyzeTemplatePlaceholders(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        string typeName,
        INamedTypeSymbol? promptAttribute,
        INamedTypeSymbol? embeddingAttribute,
        INamedTypeSymbol? entityInterface,
        INamedTypeSymbol? aiImageBase,
        INamedTypeSymbol? aiSpeechBase,
        INamedTypeSymbol? aiJudgeBase,
        INamedTypeSymbol? aiPlaybookBase,
        INamedTypeSymbol? jsonElementType,
        INamedTypeSymbol? jsonNodeType,
        INamedTypeSymbol? iDictionaryType,
        INamedTypeSymbol? genericIDictionaryType,
        INamedTypeSymbol? genericIReadOnlyDictionaryType,
        CancellationToken cancellationToken)
    {
        var boundInputType = ResolveTemplateBoundInputType(
            type,
            entityInterface,
            aiImageBase,
            aiSpeechBase,
            aiJudgeBase,
            aiPlaybookBase,
            jsonElementType,
            jsonNodeType,
            iDictionaryType,
            genericIDictionaryType,
            genericIReadOnlyDictionaryType);

        if (boundInputType is null)
        {
            return;
        }

        foreach (var attr in type.GetAttributes())
        {
            if (attr.AttributeClass is null)
            {
                continue;
            }

            var isPrompt = promptAttribute is not null && InheritsFrom(attr.AttributeClass, promptAttribute);
            var isEmbedding = embeddingAttribute is not null && InheritsFrom(attr.AttributeClass, embeddingAttribute);
            if (!isPrompt && !isEmbedding)
            {
                continue;
            }

            var template = ExtractPromptTemplate(attr);
            if (string.IsNullOrWhiteSpace(template))
            {
                continue;
            }

            var placeholders = ExtractPromptPlaceholders(template!);
            if (placeholders.Count == 0)
            {
                continue;
            }

            var location = GetAttributeLocation(attr, type, cancellationToken);
            foreach (var segments in placeholders)
            {
                ValidatePlaceholderSegments(
                    context,
                    typeName,
                    boundInputType,
                    segments,
                    location,
                    jsonElementType,
                    jsonNodeType,
                    iDictionaryType,
                    genericIDictionaryType,
                    genericIReadOnlyDictionaryType);
            }
        }
    }

    private static INamedTypeSymbol? ResolveTemplateBoundInputType(
        INamedTypeSymbol type,
        INamedTypeSymbol? entityInterface,
        INamedTypeSymbol? aiImageBase,
        INamedTypeSymbol? aiSpeechBase,
        INamedTypeSymbol? aiJudgeBase,
        INamedTypeSymbol? aiPlaybookBase,
        INamedTypeSymbol? jsonElementType,
        INamedTypeSymbol? jsonNodeType,
        INamedTypeSymbol? iDictionaryType,
        INamedTypeSymbol? genericIDictionaryType,
        INamedTypeSymbol? genericIReadOnlyDictionaryType)
    {
        var constructed =
            FindConstructedTypeInHierarchy(type, aiJudgeBase)
            ?? FindConstructedTypeInHierarchy(type, aiImageBase)
            ?? FindConstructedTypeInHierarchy(type, aiSpeechBase)
            ?? FindConstructedTypeInHierarchy(type, aiPlaybookBase);

        if (constructed is not null && constructed.TypeArguments.Length > 0)
        {
            var rawInput = UnwrapNullable(constructed.TypeArguments[0]);
            if (rawInput is not INamedTypeSymbol namedInput
                || namedInput.TypeKind is not (TypeKind.Class or TypeKind.Struct)
                || namedInput.SpecialType == SpecialType.System_String
                || ContainsErrorType(namedInput)
                || IsOpaqueTemplateTarget(
                    namedInput,
                    jsonElementType,
                    jsonNodeType,
                    iDictionaryType,
                    genericIDictionaryType,
                    genericIReadOnlyDictionaryType))
            {
                return null;
            }

            return namedInput;
        }

        if (entityInterface is not null && type.TypeKind == TypeKind.Class && ImplementsOrEquals(type, entityInterface))
        {
            return type;
        }

        return null;
    }

    private static void ValidatePlaceholderSegments(
        SymbolAnalysisContext context,
        string declaringTypeName,
        INamedTypeSymbol rootType,
        string[] segments,
        Location location,
        INamedTypeSymbol? jsonElementType,
        INamedTypeSymbol? jsonNodeType,
        INamedTypeSymbol? iDictionaryType,
        INamedTypeSymbol? genericIDictionaryType,
        INamedTypeSymbol? genericIReadOnlyDictionaryType)
    {
        var current = rootType;
        for (var i = 0; i < segments.Length; i++)
        {
            if (IsOpaqueTemplateTarget(
                current,
                jsonElementType,
                jsonNodeType,
                iDictionaryType,
                genericIDictionaryType,
                genericIReadOnlyDictionaryType))
            {
                return;
            }

            var segment = segments[i];
            var prop = FindPublicReadablePropertyCaseInsensitive(current, segment);
            if (prop is null)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    InvalidAiTemplatePlaceholder,
                    location,
                    declaringTypeName,
                    segment,
                    current.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                return;
            }

            if (i + 1 < segments.Length)
            {
                var nextType = UnwrapNullable(prop.Type);
                if (IsOpaqueTemplateTarget(
                    nextType,
                    jsonElementType,
                    jsonNodeType,
                    iDictionaryType,
                    genericIDictionaryType,
                    genericIReadOnlyDictionaryType))
                {
                    return;
                }

                if (nextType is INamedTypeSymbol nextNamed)
                {
                    current = nextNamed;
                    continue;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    InvalidAiTemplatePlaceholder,
                    location,
                    declaringTypeName,
                    segments[i + 1],
                    nextType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                return;
            }
        }
    }

    private static IPropertySymbol? FindPublicReadablePropertyCaseInsensitive(INamedTypeSymbol type, string name)
    {
        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol property
                    && !property.IsStatic
                    && !property.IsIndexer
                    && property.DeclaredAccessibility == Accessibility.Public
                    && property.GetMethod is { DeclaredAccessibility: Accessibility.Public }
                    && string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return property;
                }
            }
        }

        if (type.TypeKind == TypeKind.Interface)
        {
            foreach (var iface in type.AllInterfaces)
            {
                foreach (var member in iface.GetMembers())
                {
                    if (member is IPropertySymbol property
                        && !property.IsStatic
                        && !property.IsIndexer
                        && property.DeclaredAccessibility == Accessibility.Public
                        && property.GetMethod is { DeclaredAccessibility: Accessibility.Public }
                        && string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return property;
                    }
                }
            }
        }

        return null;
    }

    private static bool IsOpaqueTemplateTarget(
        ITypeSymbol type,
        INamedTypeSymbol? jsonElementType,
        INamedTypeSymbol? jsonNodeType,
        INamedTypeSymbol? iDictionaryType,
        INamedTypeSymbol? genericIDictionaryType,
        INamedTypeSymbol? genericIReadOnlyDictionaryType)
    {
        if (IsObjectOrDynamic(type))
        {
            return true;
        }

        if (jsonElementType is not null && SymbolEqualityComparer.Default.Equals(type, jsonElementType))
        {
            return true;
        }

        if (jsonNodeType is not null && type is INamedTypeSymbol namedNode && InheritsFrom(namedNode, jsonNodeType))
        {
            return true;
        }

        if (iDictionaryType is not null && ImplementsOrEquals(type, iDictionaryType))
        {
            return true;
        }

        if (type is INamedTypeSymbol named)
        {
            if (IsConstructedDefinitionOrImplements(named, genericIDictionaryType)
                || IsConstructedDefinitionOrImplements(named, genericIReadOnlyDictionaryType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsConstructedDefinitionOrImplements(INamedTypeSymbol type, INamedTypeSymbol? openInterface)
    {
        if (openInterface is null)
        {
            return false;
        }

        if (type.IsGenericType && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, openInterface))
        {
            return true;
        }

        foreach (var iface in type.AllInterfaces)
        {
            if (iface.IsGenericType && SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, openInterface))
            {
                return true;
            }
        }

        return false;
    }

    private static INamedTypeSymbol? ResolvePromptInputType(
        INamedTypeSymbol type,
        INamedTypeSymbol? aiImageBase,
        INamedTypeSymbol? aiJudgeBase,
        INamedTypeSymbol? aiPlaybookBase)
    {
        var constructed =
            FindConstructedTypeInHierarchy(type, aiImageBase)
            ?? FindConstructedTypeInHierarchy(type, aiJudgeBase)
            ?? FindConstructedTypeInHierarchy(type, aiPlaybookBase);

        if (constructed is null || constructed.TypeArguments.Length == 0)
        {
            return null;
        }

        return UnwrapNullable(constructed.TypeArguments[0]) as INamedTypeSymbol;
    }

    private static string? ExtractPromptTemplate(AttributeData attr)
    {
        foreach (var arg in attr.ConstructorArguments)
        {
            if (arg.Value is string text)
            {
                return text;
            }
        }

        foreach (var named in attr.NamedArguments)
        {
            if ((string.Equals(named.Key, "Template", StringComparison.Ordinal)
                || string.Equals(named.Key, "Prompt", StringComparison.Ordinal)
                || string.Equals(named.Key, "Text", StringComparison.Ordinal))
                && named.Value.Value is string text)
            {
                return text;
            }
        }

        return null;
    }

    private static List<string[]> ExtractPromptPlaceholders(string template)
    {
        var results = new List<string[]>();
        var i = 0;
        while (i < template.Length)
        {
            var ch = template[i];
            if (ch == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    i += 2;
                    continue;
                }

                var end = template.IndexOf('}', i + 1);
                if (end < 0)
                {
                    break;
                }

                var raw = template.Substring(i + 1, end - i - 1);
                var sepIndex = raw.IndexOfAny(PlaceholderSeparators);
                var expr = (sepIndex >= 0 ? raw.Substring(0, sepIndex) : raw).Trim();
                if (expr.Length > 0)
                {
                    var segments = expr.Split('.');
                    var valid = true;
                    for (var s = 0; s < segments.Length; s++)
                    {
                        segments[s] = segments[s].Trim();
                        if (segments[s].Length == 0)
                        {
                            valid = false;
                            break;
                        }
                    }

                    if (valid)
                    {
                        results.Add(segments);
                    }
                }

                i = end + 1;
                continue;
            }

            if (ch == '}' && i + 1 < template.Length && template[i + 1] == '}')
            {
                i += 2;
                continue;
            }

            i++;
        }

        return results;
    }

    private static IPropertySymbol? FindClassifiedPropertyAlongPath(
        INamedTypeSymbol rootType,
        string[] segments,
        INamedTypeSymbol? privilegedAttribute,
        INamedTypeSymbol? classifiedAttribute)
    {
        var current = rootType;
        for (var i = 0; i < segments.Length; i++)
        {
            if (current is null)
            {
                return null;
            }

            var prop = FindPropertyInHierarchy(current, segments[i]);
            if (prop is null)
            {
                return null;
            }

            if (FindSensitiveAttribute(prop, privilegedAttribute, classifiedAttribute) is not null)
            {
                return prop;
            }

            current = UnwrapNullable(prop.Type) as INamedTypeSymbol;
        }

        return null;
    }

    private static AttributeData? FindSensitiveAttribute(
        ISymbol symbol,
        INamedTypeSymbol? privilegedAttribute,
        INamedTypeSymbol? classifiedAttribute)
        => FindAttribute(symbol, privilegedAttribute) ?? FindAttribute(symbol, classifiedAttribute);

    private static void AnalyzeConcurrencyTokens(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        string typeName,
        INamedTypeSymbol? versionAttribute,
        INamedTypeSymbol? concurrencyTokenAttribute,
        INamedTypeSymbol? concurrencyCheckAttribute,
        CancellationToken cancellationToken)
    {
        var tokens = new List<(IPropertySymbol Property, AttributeData Attribute)>();
        var overridden = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);

        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol prop
                    || prop.IsStatic
                    || prop.IsIndexer
                    || prop.DeclaredAccessibility != Accessibility.Public)
                {
                    continue;
                }

                if (prop.OverriddenProperty is { } baseProp)
                {
                    overridden.Add(baseProp);
                }

                if (overridden.Contains(prop))
                {
                    continue;
                }

                var tokenAttr = FindAttribute(prop, versionAttribute)
                    ?? FindAttribute(prop, concurrencyTokenAttribute)
                    ?? FindAttribute(prop, concurrencyCheckAttribute);
                if (tokenAttr is not null)
                {
                    tokens.Add((prop, tokenAttr));
                }
            }
        }

        if (tokens.Count == 0)
        {
            return;
        }

        if (tokens.Count > 1 && tokens.Any(pair => SymbolEqualityComparer.Default.Equals(pair.Property.ContainingType, type)))
        {
            var primary = tokens.First(pair => SymbolEqualityComparer.Default.Equals(pair.Property.ContainingType, type));
            var other = tokens.First(pair => !SymbolEqualityComparer.Default.Equals(pair.Property, primary.Property));
            context.ReportDiagnostic(Diagnostic.Create(
                InvalidConcurrencyToken,
                GetAttributeLocation(primary.Attribute, primary.Property, cancellationToken),
                typeName,
                $"multiple [Version]/[ConcurrencyToken]/[ConcurrencyCheck] properties declared ('{other.Property.Name}' and '{primary.Property.Name}'). Only one concurrency token property is supported."));
        }

        foreach (var (prop, attr) in tokens)
        {
            if (!SymbolEqualityComparer.Default.Equals(prop.ContainingType, type))
            {
                continue;
            }

            if (prop.Type.SpecialType is not (SpecialType.System_Int64 or SpecialType.System_Int32 or SpecialType.System_String))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    InvalidConcurrencyToken,
                    GetAttributeLocation(attr, prop, cancellationToken),
                    $"{typeName}.{prop.Name}",
                    $"unsupported type '{prop.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'. Supported types are long, int, and string."));
            }

            if (prop.GetMethod is null || prop.SetMethod is null)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    InvalidConcurrencyToken,
                    GetAttributeLocation(attr, prop, cancellationToken),
                    $"{typeName}.{prop.Name}",
                    "concurrency token property must declare both a getter and a setter."));
            }
        }
    }

    private static void AnalyzeEntityPropertyNames(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        string typeName,
        CancellationToken cancellationToken)
    {
        var seenOrdinal = new HashSet<string>(StringComparer.Ordinal);
        var byIgnoreCase = new Dictionary<string, List<IPropertySymbol>>(StringComparer.OrdinalIgnoreCase);

        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol prop
                    || prop.IsStatic
                    || prop.DeclaredAccessibility != Accessibility.Public)
                {
                    continue;
                }

                if (SymbolEqualityComparer.Default.Equals(prop.ContainingType, type)
                    && string.Equals(prop.Name, "__koan_type", StringComparison.OrdinalIgnoreCase))
                {
                    var loc = prop.Locations.FirstOrDefault(static l => l.IsInSource) ?? Location.None;
                    context.ReportDiagnostic(Diagnostic.Create(
                        InvalidEntityPropertyName,
                        loc,
                        typeName,
                        $"reserved persistence property '{prop.Name}'. Rename it; Koan owns '__koan_type' for Entity-family identity."));
                }

                if (!seenOrdinal.Add(prop.Name))
                {
                    continue;
                }

                if (!byIgnoreCase.TryGetValue(prop.Name, out var list))
                {
                    list = new List<IPropertySymbol>();
                    byIgnoreCase[prop.Name] = list;
                }
                list.Add(prop);
            }
        }

        foreach (var group in byIgnoreCase.Values)
        {
            if (group.Count <= 1)
            {
                continue;
            }

            var declaredHere = group.FirstOrDefault(p => SymbolEqualityComparer.Default.Equals(p.ContainingType, type));
            if (declaredHere is null)
            {
                continue;
            }

            var names = string.Join(", ", group.Select(static p => $"'{p.Name}'").OrderBy(static n => n, StringComparer.Ordinal));
            var loc = declaredHere.Locations.FirstOrDefault(static l => l.IsInSource) ?? Location.None;
            context.ReportDiagnostic(Diagnostic.Create(
                InvalidEntityPropertyName,
                loc,
                typeName,
                $"public properties differ only by case ({names}). Rename one property so every persisted property has a unique case-insensitive name."));
        }
    }

    private static void AnalyzeRenamedFromAttributes(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        string typeName,
        INamedTypeSymbol renamedFromAttribute,
        CancellationToken cancellationToken)
    {
        var existingProperties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var properties = new List<IPropertySymbol>();
        var overridden = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);

        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol prop || prop.IsStatic || prop.IsIndexer)
                {
                    continue;
                }

                if (prop.OverriddenProperty is { } baseProp)
                {
                    overridden.Add(baseProp);
                }

                if (overridden.Contains(prop))
                {
                    continue;
                }

                existingProperties.Add(prop.Name);
                properties.Add(prop);
            }
        }

        var claimedAliases = new Dictionary<string, IPropertySymbol>(StringComparer.OrdinalIgnoreCase);

        foreach (var prop in properties)
        {
            var isDeclaredHere = SymbolEqualityComparer.Default.Equals(prop.ContainingType, type);
            foreach (var attr in prop.GetAttributes())
            {
                if (attr.AttributeClass is null || !InheritsFrom(attr.AttributeClass, renamedFromAttribute))
                {
                    continue;
                }

                var prior = attr.ConstructorArguments.Length >= 1
                    ? attr.ConstructorArguments[0].Value as string
                    : null;

                if (string.IsNullOrWhiteSpace(prior))
                {
                    if (isDeclaredHere)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            InvalidRenamedFromAttribute,
                            GetAttributeLocation(attr, prop, cancellationToken),
                            typeName,
                            prop.Name,
                            "prior name cannot be empty or whitespace."));
                    }
                    continue;
                }

                var trimmed = prior!.Trim();
                if (existingProperties.Contains(trimmed))
                {
                    var conflictingProp = properties.FirstOrDefault(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase));
                    if (isDeclaredHere || (conflictingProp is not null && SymbolEqualityComparer.Default.Equals(conflictingProp.ContainingType, type)))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            InvalidRenamedFromAttribute,
                            GetAttributeLocation(attr, prop, cancellationToken),
                            typeName,
                            prop.Name,
                            $"prior name '{prior}' matches an existing property on '{typeName}'."));
                    }
                    continue;
                }

                if (claimedAliases.TryGetValue(trimmed, out var otherProp))
                {
                    if (!SymbolEqualityComparer.Default.Equals(otherProp, prop)
                        && (isDeclaredHere || SymbolEqualityComparer.Default.Equals(otherProp.ContainingType, type)))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            InvalidRenamedFromAttribute,
                            GetAttributeLocation(attr, prop, cancellationToken),
                            typeName,
                            prop.Name,
                            $"prior name '{prior}' is already claimed by property '{otherProp.Name}'."));
                    }
                }
                else
                {
                    claimedAliases[trimmed] = prop;
                }
            }
        }
    }

    private static void AnalyzeEmbeddingSensitivity(
        SymbolAnalysisContext context,
        INamedTypeSymbol type,
        string typeName,
        INamedTypeSymbol embeddingAttribute,
        INamedTypeSymbol? privilegedAttribute,
        INamedTypeSymbol? classifiedAttribute,
        INamedTypeSymbol? secretAttribute,
        INamedTypeSymbol? allowClassifiedAiAttribute,
        CancellationToken cancellationToken)
    {
        var typeAllowsAi = FindAttribute(type, allowClassifiedAiAttribute) is not null;

        foreach (var attr in type.GetAttributes())
        {
            if (attr.AttributeClass is null || !InheritsFrom(attr.AttributeClass, embeddingAttribute))
            {
                continue;
            }

            var paths = new List<string[]>();
            var template = ExtractPromptTemplate(attr);
            if (!string.IsNullOrWhiteSpace(template))
            {
                paths.AddRange(ExtractPromptPlaceholders(template!));
            }

            foreach (var named in attr.NamedArguments)
            {
                if (!string.Equals(named.Key, "Properties", StringComparison.Ordinal)
                    || named.Value.Kind != TypedConstantKind.Array)
                {
                    continue;
                }

                foreach (var item in named.Value.Values)
                {
                    if (item.Value is string propPath && !string.IsNullOrWhiteSpace(propPath))
                    {
                        var segments = propPath.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries);
                        if (segments.Length > 0)
                        {
                            paths.Add(segments);
                        }
                    }
                }
            }

            if (paths.Count == 0)
            {
                continue;
            }

            var reported = new HashSet<IPropertySymbol>(SymbolEqualityComparer.Default);
            var location = GetAttributeLocation(attr, type, cancellationToken);

            foreach (var segments in paths)
            {
                var current = type;
                for (var i = 0; i < segments.Length && current is not null; i++)
                {
                    var prop = FindPropertyInHierarchyCaseInsensitive(current, segments[i]);
                    if (prop is null)
                    {
                        break;
                    }

                    var sensitiveAttr = FindSensitiveAttribute(prop, privilegedAttribute, classifiedAttribute);
                    if (sensitiveAttr is not null && reported.Add(prop))
                    {
                        var isSecret = (secretAttribute is not null && FindAttribute(prop, secretAttribute) is not null)
                            || HasWriteOnlyWirePolicy(sensitiveAttr);
                        if (isSecret)
                        {
                            context.ReportDiagnostic(Diagnostic.Create(
                                SensitivePropertyInEmbedding,
                                location,
                                typeName,
                                prop.Name,
                                "[Secret] and WirePolicy.WriteOnly properties must never be sent to an embedding model."));
                        }
                        else
                        {
                            var allowed = typeAllowsAi
                                || FindAttribute(prop, allowClassifiedAiAttribute) is not null
                                || FindAttribute(current, allowClassifiedAiAttribute) is not null;
                            if (!allowed)
                            {
                                context.ReportDiagnostic(Diagnostic.Create(
                                    SensitivePropertyInEmbedding,
                                    location,
                                    typeName,
                                    prop.Name,
                                    "declare [AllowClassifiedAi] on the entity or property to permit embedding."));
                            }
                        }
                    }

                    current = UnwrapNullable(prop.Type) as INamedTypeSymbol;
                }
            }
        }
    }

    private static bool HasWriteOnlyWirePolicy(AttributeData attribute)
    {
        foreach (var named in attribute.NamedArguments)
        {
            if (string.Equals(named.Key, "Wire", StringComparison.Ordinal)
                && named.Value.Value is int wireVal
                && wireVal == 1)
            {
                return true;
            }
        }
        return false;
    }

    private static IPropertySymbol? FindPropertyInHierarchyCaseInsensitive(INamedTypeSymbol type, string propertyName)
    {
        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is IPropertySymbol property
                    && !property.IsStatic
                    && !property.IsIndexer
                    && property.DeclaredAccessibility == Accessibility.Public
                    && string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    return property;
                }
            }
        }

        return null;
    }

    private static bool HasAccessibleWritableProperty(INamedTypeSymbol type, ITypeSymbol targetType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var isBase = !SymbolEqualityComparer.Default.Equals(current, type);
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol property || property.IsStatic || property.IsIndexer)
                {
                    continue;
                }

                if (isBase && property.DeclaredAccessibility == Accessibility.Private)
                {
                    continue;
                }

                if (property.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
                {
                    continue;
                }

                if (property.SetMethod is null || property.SetMethod.IsInitOnly)
                {
                    continue;
                }

                if (property.SetMethod.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
                {
                    continue;
                }

                if (IsAssignableFrom(property.Type, targetType))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsAssignableFrom(ITypeSymbol targetPropertyType, ITypeSymbol sourceType)
    {
        var normalizedTarget = targetPropertyType.WithNullableAnnotation(NullableAnnotation.None);
        var normalizedSource = sourceType.WithNullableAnnotation(NullableAnnotation.None);

        if (SymbolEqualityComparer.Default.Equals(normalizedTarget, normalizedSource))
        {
            return true;
        }

        if (normalizedTarget is INamedTypeSymbol { IsGenericType: true } nullableTarget
            && nullableTarget.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && SymbolEqualityComparer.Default.Equals(
                nullableTarget.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None),
                normalizedSource))
        {
            return true;
        }

        if (normalizedTarget.SpecialType == SpecialType.System_Object)
        {
            return true;
        }

        if (normalizedSource is INamedTypeSymbol namedSource)
        {
            for (var current = namedSource.BaseType; current is not null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(
                    current.WithNullableAnnotation(NullableAnnotation.None),
                    normalizedTarget))
                {
                    return true;
                }
            }

            foreach (var iface in namedSource.AllInterfaces)
            {
                if (SymbolEqualityComparer.Default.Equals(
                    iface.WithNullableAnnotation(NullableAnnotation.None),
                    normalizedTarget))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsObjectOrDynamic(ITypeSymbol type)
        => type.SpecialType == SpecialType.System_Object || type.TypeKind == TypeKind.Dynamic;

    private static IPropertySymbol? FindPublicReadableObjectOrDynamicProperty(INamedTypeSymbol type)
    {
        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol property
                    || property.IsStatic
                    || property.IsIndexer
                    || property.DeclaredAccessibility != Accessibility.Public
                    || property.GetMethod is null
                    || property.GetMethod.DeclaredAccessibility != Accessibility.Public)
                {
                    continue;
                }

                if (IsObjectOrDynamic(property.Type))
                {
                    return property;
                }
            }
        }

        return null;
    }

    private static INamedTypeSymbol? FindConstructedTypeInHierarchy(
        INamedTypeSymbol type,
        INamedTypeSymbol? openGenericDefinition)
    {
        if (openGenericDefinition is null)
        {
            return null;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType
                && SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, openGenericDefinition))
            {
                return current;
            }
        }

        return null;
    }

    private static ITypeSymbol UnwrapNullable(ITypeSymbol type)
    {
        var stripped = type.WithNullableAnnotation(NullableAnnotation.None);
        if (stripped is INamedTypeSymbol { IsGenericType: true } named
            && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && named.TypeArguments.Length == 1)
        {
            return named.TypeArguments[0].WithNullableAnnotation(NullableAnnotation.None);
        }

        return stripped;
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
