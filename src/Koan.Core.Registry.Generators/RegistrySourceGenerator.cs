using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Koan.Core.Registry.Generators;

[Generator(LanguageNames.CSharp)]
public sealed class RegistrySourceGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor InvalidContributionOwner = new(
        id: "KOAN0002",
        title: "Semantic contributions require a KoanModule",
        messageFormat: "Type '{0}' implements IContributeTo<TTarget> but is not a concrete KoanModule",
        category: "Koan.Semantics",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Only retained modules in the compiled host constitution may contribute to semantic targets.");

    private static readonly DiagnosticDescriptor MultipleModules = new(
        id: "KOAN0003",
        title: "A Koan assembly has one activation module",
        messageFormat: "Assembly '{0}' declares {1} concrete KoanModule types ({2}). Keep one module as the assembly's activation and lifecycle owner.",
        category: "Koan.Semantics",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The assembly/package is Koan's activation and identity boundary, so it must have one concrete lifecycle owner.");

    private static readonly DiagnosticDescriptor UnreachableIdentitySetter = new(
        id: "KOAN0006",
        title: "Generated code cannot reach the Entity's identity setter",
        messageFormat: "Entity '{0}' sets its identity '{1}' through a setter declared on '{2}', which generated code cannot name (a generic or inaccessible type). The Entity is described by reflection, which NativeAOT cannot run; declare the identity on an accessible, non-generic type, or give it a setter the assembly can reach.",
        category: "Koan.Data",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The generated member table reaches a non-public or init-only identity setter through an UnsafeAccessor declared on the setter's own type; a type it cannot name leaves the Entity to the reflective build.");

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var candidates = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is ClassDeclarationSyntax
                    || (node is RecordDeclarationSyntax && !node.IsKind(SyntaxKind.RecordStructDeclaration)),
                ResolveCandidate)
            .Where(static candidate => candidate.HasValue)
            .Select(static (candidate, _) => candidate!.Value);

        var compilationInfo = context.CompilationProvider
            .Select(static (compilation, _) => new CompilationMetadata(
                compilation.AssemblyName,
                compilation.GetTypeByMetadataName("Koan.Core.Hosting.Registry.KoanRegistry") is not null,
                compilation.GetTypeByMetadataName("Koan.Data.AI.EmbeddingRegistry") is not null,
                compilation.GetTypeByMetadataName("Koan.Data.Core.Model.EntityDescriptor") is not null,
                ResolveAiWorkRegistryBinding(compilation)));

        var projectSettings = context.AnalyzerConfigOptionsProvider
            .Select(static (provider, _) => new ProjectSettings(
                TryGetGlobalOption(provider.GlobalOptions, "build_property.KoanModuleIdentity")
                    ?? TryGetGlobalOption(provider.GlobalOptions, "build_property.PackageId"),
                provider.GlobalOptions.TryGetValue("build_property.IsTestProject", out var isTestProject)
                    && string.Equals(isTestProject, "true", StringComparison.OrdinalIgnoreCase)));

        var inputs = candidates.Collect()
            .Combine(compilationInfo)
            .Combine(projectSettings);

        context.RegisterSourceOutput(inputs, static (spc, tuple) =>
        {
            var ((rawCandidates, compilation), settings) = tuple;
            if (rawCandidates.IsDefaultOrEmpty)
            {
                return;
            }

            var identity = settings.Identity ?? compilation.AssemblyName ?? "Koan.Generated";
            var model = RegistryModel.Create(
                identity,
                emitSemanticModules: !settings.IsTestProject,
                compilation.HasEmbeddingRegistry,
                compilation.HasEntityDescriptor,
                compilation.AiWorkRegistry,
                rawCandidates);

            foreach (var invalidOwner in model.InvalidContributionOwners)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    InvalidContributionOwner,
                    invalidOwner.Location.ToLocation(),
                    invalidOwner.TypeName));
            }

            foreach (var candidate in rawCandidates)
            {
                if (candidate.UnreachableIdentitySetter is not { } unreachable) continue;
                spc.ReportDiagnostic(Diagnostic.Create(
                    UnreachableIdentitySetter,
                    candidate.Location.ToLocation(),
                    candidate.DisplayName,
                    unreachable.Property,
                    unreachable.DeclaringType));
            }

            if (model.SemanticModules.Length > 1)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    MultipleModules,
                    model.SemanticModules[1].Location.ToLocation(),
                    compilation.AssemblyName ?? identity,
                    model.SemanticModules.Length,
                    string.Join(", ", model.SemanticModules.Select(static module => module.TypeName))));
            }

            if (!compilation.HasRegistryInfrastructure || !model.HasEntries) return;

            var assemblyName = compilation.AssemblyName ?? "Koan.Generated";
            var hintName = $"KoanRegistry_{RegistryEmitter.Sanitize(assemblyName)}.g.cs";
            var source = RegistryEmitter.Emit(assemblyName, model);
            spc.AddSource(hintName, source);
        });

        // Dogfood #3: the runtime manifest loader reads [AssemblyMetadata("KoanModuleIdentity")] and falls back to
        // the assembly name, while this generator resolves KoanModuleIdentity ?? PackageId ?? AssemblyName. Stamp
        // the identity the generator resolved so both sides agree whenever MSBuild (Directory.Build.props or
        // Sylin.Koan.Core.targets) has not already stamped it; a second same-key attribute would be ambiguous.
        var identityInputs = context.CompilationProvider
            .Select(static (compilation, _) => new IdentityMetadata(
                compilation.AssemblyName,
                compilation.GetTypeByMetadataName("Koan.Core.Hosting.Registry.KoanRegistry") is not null,
                HasModuleIdentityMetadata(compilation)))
            .Combine(projectSettings);

        context.RegisterSourceOutput(identityInputs, static (spc, tuple) =>
        {
            var (compilation, settings) = tuple;
            // A test project is never a module: it never receives the MSBuild stamp either, and a stamped test
            // assembly would read as a Koan module to RouteAccess and manifest discovery.
            if (!compilation.HasRegistryInfrastructure || compilation.HasModuleIdentityMetadata || settings.IsTestProject) return;

            var identity = settings.Identity ?? compilation.AssemblyName ?? "Koan.Generated";
            var assemblyName = compilation.AssemblyName ?? "Koan.Generated";
            var hintName = $"KoanModuleIdentity_{RegistryEmitter.Sanitize(assemblyName)}.g.cs";
            spc.AddSource(hintName, RegistryEmitter.EmitModuleIdentity(identity));
        });
    }

    private const string ModuleIdentityMetadataName = "KoanModuleIdentity";

    private static bool HasModuleIdentityMetadata(Compilation compilation)
    {
        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != "System.Reflection.AssemblyMetadataAttribute") continue;
            if (attribute.ConstructorArguments.Length > 0
                && attribute.ConstructorArguments[0].Value is string key
                && string.Equals(key, ModuleIdentityMetadataName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? TryGetGlobalOption(AnalyzerConfigOptions options, string key)
        => options.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    private static CandidateInfo? ResolveCandidate(
        GeneratorSyntaxContext context,
        CancellationToken cancellationToken)
    {
        if (context.SemanticModel.GetDeclaredSymbol(context.Node, cancellationToken) is not INamedTypeSymbol symbol)
        {
            return null;
        }

        var compilation = context.SemanticModel.Compilation;
        var koanModuleType = compilation.GetTypeByMetadataName("Koan.Core.KoanModule");
        var contributionInterface = compilation.GetTypeByMetadataName("Koan.Core.Semantics.Contributions.IContributeTo`1");
        var serviceDiscoveryInterface = compilation.GetTypeByMetadataName("Koan.Core.Orchestration.Abstractions.IServiceDiscoveryAdapter");
        var configuredEntityInterface = compilation.GetTypeByMetadataName("Koan.Core.IConfiguredEntity");
        var configuredAiInterface = compilation.GetTypeByMetadataName("Koan.AI.IConfiguredAi");
        var aiPlaybookBase = compilation.GetTypeByMetadataName("Koan.AI.AiPlaybook`2");
        var aiAgentBase = compilation.GetTypeByMetadataName("Koan.AI.AiAgent");
        var aiJudgeBase = compilation.GetTypeByMetadataName("Koan.AI.AiJudge");
        var iAiWork = compilation.GetTypeByMetadataName("Koan.AI.IAiWork");
        var promptAttribute = compilation.GetTypeByMetadataName("Koan.AI.PromptAttribute");
        var toolsAttribute = compilation.GetTypeByMetadataName("Koan.AI.ToolsAttribute");
        var aiEvaluatorAttribute = compilation.GetTypeByMetadataName("Koan.AI.AiEvaluatorAttribute");
        var discoverableAttribute = compilation.GetTypeByMetadataName("Koan.Core.KoanDiscoverableAttribute");
        var embeddingAttribute = compilation.GetTypeByMetadataName("Koan.Data.AI.Attributes.EmbeddingAttribute");
        var providesAttribute = compilation.GetTypeByMetadataName("Koan.Core.ProvidesCapabilityAttribute");
        var requiresAttribute = compilation.GetTypeByMetadataName("Koan.Core.RequiresCapabilityAttribute");
        var activatesWhenAttribute = compilation.GetTypeByMetadataName("Koan.Core.ActivatesWhenAttribute");
        var iEntity = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.IEntity");
        var iEntityOfT = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.IEntity`1");
        var identifierAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.IdentifierAttribute");
        var dataSourceAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.DataSourceAttribute");
        var dataAdapterAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.DataAdapterAttribute");
        var sourceAdapterAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.SourceAdapterAttribute");
        var storageAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.StorageAttribute");
        var storageNamingAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.StorageNamingAttribute");
        var entityTraitAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.IEntityTraitAttribute");
        var softDeleteAttribute = compilation.GetTypeByMetadataName("Koan.Data.SoftDelete.SoftDeleteAttribute");
        var auditAttribute = compilation.GetTypeByMetadataName("Koan.Web.Authorization.AuditAttribute");
        var streamChangesAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.StreamChangesAttribute");
        var renamedFromAttribute = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.RenamedFromAttribute");
        var declarationMarker = compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.IEntityDeclaration");
        var memberAttributes = new MemberAttributes(
            compilation.GetTypeByMetadataName("System.ComponentModel.DataAnnotations.Schema.NotMappedAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.IgnoreStorageAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.ClassifiedAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.AI.Attributes.EmbeddingIgnoreAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.VersionAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.ConcurrencyTokenAttribute"),
            compilation.GetTypeByMetadataName("System.ComponentModel.DataAnnotations.ConcurrencyCheckAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.PrivilegedAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.TrimAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.LowercaseAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.UppercaseAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.TimestampAttribute"),
            compilation.GetTypeByMetadataName("Koan.Data.Core.Relationships.ParentAttribute"),
            compilation.GetTypeByMetadataName("System.Text.Json.Serialization.JsonPropertyNameAttribute"),
            renamedFromAttribute,
            new DeclarationMarker(declarationMarker, DeclarationBases(declarationMarker)));

        var displayName = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var contributionTargets = GetContributionTargets(symbol, contributionInterface);
        var accessibleFromGeneratedCode = IsAccessibleFromGeneratedCode(symbol);
        var isConcreteModule = symbol.TypeKind == TypeKind.Class
            && !symbol.IsAbstract
            && !symbol.IsGenericType
            && !HasOpenGenericContainingType(symbol)
            && accessibleFromGeneratedCode
            && koanModuleType is not null
            && InheritsFrom(symbol, koanModuleType);
        var isInvalidContributionOwner = !contributionTargets.IsEmpty && !isConcreteModule;

        var location = ToLocationInfo(
            symbol.Locations.FirstOrDefault(static loc => loc.IsInSource) ?? context.Node.GetLocation());

        // Every concrete Entity in the compilation is declared at module initialization, so a host's catalog knows it;
        // one the member table cannot describe is declared with the reflective build (see DeclaredEntityInfo).
        var declaredEntity = ResolveDeclaredEntity(symbol, iEntity, iEntityOfT);

        if (symbol.IsAbstract
            || symbol.IsGenericType
            || HasOpenGenericContainingType(symbol)
            || symbol.TypeKind != TypeKind.Class
            || !accessibleFromGeneratedCode)
        {
            return isInvalidContributionOwner || declaredEntity is not null
                ? new CandidateInfo(
                    displayName,
                    IsConcreteModule: false,
                    IsInvalidContributionOwner: isInvalidContributionOwner,
                    EquatableArray<string>.Empty,
                    EquatableArray<string>.Empty,
                    EquatableArray<string>.Empty,
                    EquatableArray<string>.Empty,
                    IsServiceDiscoveryAdapter: false,
                    IsEmbeddingEntity: false,
                    IsConfiguredEntity: false,
                    IsConfiguredAi: false,
                    Playbook: null,
                    AiWork: null,
                    EntityDescriptor: null,
                    EquatableArray<string>.Empty,
                    location,
                    DeclaredEntity: declaredEntity)
                : null;
        }

        var provides = isConcreteModule
            ? GetSingleStringCapabilities(symbol, providesAttribute)
            : EquatableArray<string>.Empty;
        var requires = isConcreteModule
            ? GetSingleStringCapabilities(symbol, requiresAttribute)
            : EquatableArray<string>.Empty;
        var activatesWhen = isConcreteModule
            ? GetActivatesWhenCapabilities(symbol, activatesWhenAttribute)
            : EquatableArray<string>.Empty;

        var isServiceDiscoveryAdapter = serviceDiscoveryInterface is not null
            && Implements(symbol, serviceDiscoveryInterface);
        var isEmbeddingEntity = embeddingAttribute is not null
            && FindAttribute(symbol, embeddingAttribute) is not null;
        var isConfiguredEntity = configuredEntityInterface is not null
            && Implements(symbol, configuredEntityInterface);
        var isConfiguredAi = configuredAiInterface is not null
            && Implements(symbol, configuredAiInterface);
        var playbookInfo = ResolvePlaybookInfo(context, symbol, displayName, aiPlaybookBase, iAiWork, cancellationToken);
        var aiWorkInfo = ResolveAiWorkInfo(symbol, displayName, aiAgentBase, aiJudgeBase, promptAttribute, toolsAttribute, aiEvaluatorAttribute);
        var entityDescriptorInfo = ResolveEntityDescriptorInfo(
            out var unreachableIdentitySetter,
            compilation,
            symbol,
            displayName,
            iEntity,
            iEntityOfT,
            identifierAttribute,
            dataSourceAttribute,
            dataAdapterAttribute,
            sourceAdapterAttribute,
            storageAttribute,
            storageNamingAttribute,
            entityTraitAttribute,
            softDeleteAttribute,
            auditAttribute,
            streamChangesAttribute,
            embeddingAttribute,
            memberAttributes);

        EquatableArray<string> discoveredContracts;
        if (discoverableAttribute is not null)
        {
            var contracts = ImmutableArray.CreateBuilder<string>();
            foreach (var iface in symbol.AllInterfaces)
            {
                if (FindAttribute(iface, discoverableAttribute) is null) continue;
                contracts.Add(iface.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
            }
            discoveredContracts = contracts.Count == 0
                ? EquatableArray<string>.Empty
                : new EquatableArray<string>(contracts
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(static c => c, StringComparer.Ordinal)
                    .ToImmutableArray());
        }
        else
        {
            discoveredContracts = EquatableArray<string>.Empty;
        }

        if (!isConcreteModule
            && !isInvalidContributionOwner
            && !isServiceDiscoveryAdapter
            && !isEmbeddingEntity
            && !isConfiguredEntity
            && !isConfiguredAi
            && !playbookInfo.HasValue
            && !aiWorkInfo.HasValue
            && !entityDescriptorInfo.HasValue
            && unreachableIdentitySetter is null
            && declaredEntity is null
            && discoveredContracts.IsEmpty)
        {
            return null;
        }

        return new CandidateInfo(
            displayName,
            isConcreteModule,
            isInvalidContributionOwner,
            isInvalidContributionOwner ? EquatableArray<string>.Empty : contributionTargets,
            provides,
            requires,
            activatesWhen,
            isServiceDiscoveryAdapter,
            isEmbeddingEntity,
            isConfiguredEntity,
            isConfiguredAi,
            playbookInfo,
            aiWorkInfo,
            entityDescriptorInfo,
            discoveredContracts,
            location,
            unreachableIdentitySetter,
            entityDescriptorInfo.HasValue ? null : declaredEntity);
    }

    // A concrete Entity class the member table may not describe. Named by typeof where generated code can name it, else
    // by its nearest nameable containing type and the nested names below it; its key is named when it is one nameable
    // IEntity<TKey>, so the Entity's key-typed operations are registered as well.
    private static DeclaredEntityInfo? ResolveDeclaredEntity(
        INamedTypeSymbol symbol,
        INamedTypeSymbol? iEntity,
        INamedTypeSymbol? iEntityOfT)
    {
        if (iEntity is null
            || symbol.TypeKind != TypeKind.Class
            || symbol.IsAbstract
            || symbol.IsStatic
            || symbol.IsGenericType
            || HasOpenGenericContainingType(symbol)
            || !Implements(symbol, iEntity))
        {
            return null;
        }

        if (IsAccessibleFromGeneratedCode(symbol))
        {
            string? key = null;
            foreach (var iface in symbol.AllInterfaces)
            {
                if (iEntityOfT is null
                    || !SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, iEntityOfT)
                    || iface.TypeArguments.Length != 1)
                {
                    continue;
                }

                var candidate = iface.TypeArguments[0];
                var named = ContainsErrorType(candidate) || ContainsTypeParameter(candidate) || !IsTypeAccessibleFromGeneratedCode(candidate)
                    || (candidate.IsReferenceType && candidate.NullableAnnotation == NullableAnnotation.Annotated)
                    || (candidate is INamedTypeSymbol { IsGenericType: true } nullable
                        && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
                    ? null
                    : ToTypeOfName(candidate);
                if (named is null || (key is not null && key != named))
                {
                    key = null;
                    break;
                }

                key = named;
            }

            return new DeclaredEntityInfo(ToTypeOfName(symbol), key, EquatableArray<string>.Empty);
        }

        var nested = ImmutableArray.CreateBuilder<string>();
        var current = symbol;
        while (current is not null && !IsAccessibleFromGeneratedCode(current))
        {
            if (current.IsFileLocal || current.ContainingType is null) return null;
            nested.Insert(0, current.MetadataName);
            current = current.ContainingType;
        }

        return current is null ? null : new DeclaredEntityInfo(ToTypeOfName(current), null, new EquatableArray<string>(nested.ToImmutable()));
    }

    private static AiWorkInfo? ResolveAiWorkInfo(
        INamedTypeSymbol symbol,
        string displayName,
        INamedTypeSymbol? aiAgentBase,
        INamedTypeSymbol? aiJudgeBase,
        INamedTypeSymbol? promptAttribute,
        INamedTypeSymbol? toolsAttribute,
        INamedTypeSymbol? aiEvaluatorAttribute)
    {
        var isAgent = aiAgentBase is not null && InheritsFrom(symbol, aiAgentBase);
        var isJudge = aiJudgeBase is not null && InheritsFrom(symbol, aiJudgeBase);
        if (!isAgent && !isJudge)
        {
            return null;
        }

        string? prompt = null;
        if (promptAttribute is not null)
        {
            for (var current = symbol; current is not null; current = current.BaseType)
            {
                var attr = FindAttribute(current, promptAttribute);
                if (attr is not null)
                {
                    foreach (var arg in attr.ConstructorArguments)
                    {
                        if (arg.Value is string text && !string.IsNullOrWhiteSpace(text))
                        {
                            prompt = text;
                            break;
                        }
                    }

                    if (prompt is not null)
                    {
                        break;
                    }
                }
            }
        }

        var toolTypesBuilder = ImmutableArray.CreateBuilder<string>();
        if (toolsAttribute is not null)
        {
            var seenToolTypes = new HashSet<string>(StringComparer.Ordinal);
            for (var current = symbol; current is not null; current = current.BaseType)
            {
                foreach (var attr in current.GetAttributes())
                {
                    if (attr.AttributeClass is null || !InheritsFrom(attr.AttributeClass, toolsAttribute))
                    {
                        continue;
                    }

                    if (attr.AttributeClass.IsGenericType)
                    {
                        foreach (var targ in attr.AttributeClass.TypeArguments)
                        {
                            AddToolTargetType(targ, toolTypesBuilder, seenToolTypes);
                        }
                    }
                    else if (attr.ConstructorArguments.Length == 1 && attr.ConstructorArguments[0].Kind == TypedConstantKind.Array)
                    {
                        foreach (var item in attr.ConstructorArguments[0].Values)
                        {
                            if (item.Value is ITypeSymbol targ)
                            {
                                AddToolTargetType(targ, toolTypesBuilder, seenToolTypes);
                            }
                        }
                    }
                }
            }
        }

        var hasEvaluator = false;
        var passAbove = 0.80;
        var rejectBelow = 0.35;
        string? evaluatorSource = null;
        string? evaluatorModel = null;

        if (aiEvaluatorAttribute is not null)
        {
            for (var current = symbol; current is not null; current = current.BaseType)
            {
                var evalAttr = FindAttribute(current, aiEvaluatorAttribute);
                if (evalAttr is null)
                {
                    continue;
                }

                hasEvaluator = true;
                if (evalAttr.ConstructorArguments.Length >= 1 && TryGetDouble(evalAttr.ConstructorArguments[0], out var pa))
                {
                    passAbove = pa;
                }
                if (evalAttr.ConstructorArguments.Length >= 2 && TryGetDouble(evalAttr.ConstructorArguments[1], out var rb))
                {
                    rejectBelow = rb;
                }

                foreach (var named in evalAttr.NamedArguments)
                {
                    if (string.Equals(named.Key, "PassAbove", StringComparison.Ordinal) && TryGetDouble(named.Value, out var npa))
                    {
                        passAbove = npa;
                    }
                    else if (string.Equals(named.Key, "RejectBelow", StringComparison.Ordinal) && TryGetDouble(named.Value, out var nrb))
                    {
                        rejectBelow = nrb;
                    }
                    else if (string.Equals(named.Key, "Source", StringComparison.Ordinal) && named.Value.Value is string src)
                    {
                        evaluatorSource = src;
                    }
                    else if (string.Equals(named.Key, "Model", StringComparison.Ordinal) && named.Value.Value is string mdl)
                    {
                        evaluatorModel = mdl;
                    }
                }

                break;
            }
        }

        var toolEntityTypes = toolTypesBuilder.Count == 0
            ? EquatableArray<string>.Empty
            : new EquatableArray<string>(toolTypesBuilder.ToImmutable());

        return new AiWorkInfo(
            displayName,
            isAgent,
            prompt,
            toolEntityTypes,
            hasEvaluator,
            passAbove,
            rejectBelow,
            evaluatorSource,
            evaluatorModel);
    }

    private static void AddToolTargetType(ITypeSymbol targ, ImmutableArray<string>.Builder builder, HashSet<string> seen)
    {
        if (ContainsErrorType(targ) || ContainsTypeParameter(targ) || !IsTypeAccessibleFromGeneratedCode(targ))
        {
            return;
        }

        var name = ToTypeOfName(targ);
        if (seen.Add(name))
        {
            builder.Add(name);
        }
    }

    private static bool TryGetDouble(TypedConstant constant, out double value)
    {
        switch (constant.Value)
        {
            case double d:
                value = d;
                return true;
            case float f:
                value = f;
                return true;
            case int i:
                value = i;
                return true;
            case long l:
                value = l;
                return true;
            default:
                value = 0;
                return false;
        }
    }

    private static AiWorkRegistryBinding? ResolveAiWorkRegistryBinding(Compilation compilation)
    {
        var registryType = compilation.GetTypeByMetadataName("Koan.AI.AiWorkRegistry");
        if (registryType is null)
        {
            return null;
        }

        var typeSymbol = compilation.GetTypeByMetadataName("System.Type");
        AiWorkRegistryBinding? best = null;
        var bestScore = -1;

        foreach (var member in registryType.GetMembers("Register"))
        {
            if (member is not IMethodSymbol method
                || !method.IsStatic
                || method.DeclaredAccessibility != Accessibility.Public
                || method.IsGenericMethod)
            {
                continue;
            }

            if (method.Parameters.Length == 1
                && method.Parameters[0].Type is INamedTypeSymbol descriptorType
                && descriptorType.TypeKind is TypeKind.Class or TypeKind.Struct
                && typeSymbol is not null
                && !SymbolEqualityComparer.Default.Equals(descriptorType, typeSymbol))
            {
                foreach (var ctor in descriptorType.InstanceConstructors)
                {
                    if (ctor.DeclaredAccessibility != Accessibility.Public) continue;
                    if (TryMapParameters(ctor.Parameters, out var ctorKinds, out var ctorScore) && ctorScore > bestScore)
                    {
                        bestScore = ctorScore;
                        best = new AiWorkRegistryBinding(
                            descriptorType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                            ctorKinds);
                    }
                }

                continue;
            }

            if (TryMapParameters(method.Parameters, out var paramKinds, out var score) && score > bestScore)
            {
                bestScore = score;
                best = new AiWorkRegistryBinding(null, paramKinds);
            }
        }

        return best;
    }

    private static bool TryMapParameters(
        ImmutableArray<IParameterSymbol> parameters,
        out EquatableArray<AiWorkParamMapping> mappings,
        out int score)
    {
        score = 0;
        if (parameters.IsDefaultOrEmpty)
        {
            mappings = EquatableArray<AiWorkParamMapping>.Empty;
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<AiWorkParamMapping>(parameters.Length);
        var hasWorkType = false;

        foreach (var param in parameters)
        {
            var paramType = param.Type;
            var isNullableValue = paramType is INamedTypeSymbol { IsGenericType: true } n
                && n.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T;
            var underlying = isNullableValue && paramType is INamedTypeSymbol nullableNamed
                ? nullableNamed.TypeArguments[0]
                : paramType;
            var name = param.Name ?? string.Empty;

            if (string.Equals(underlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), "global::System.Type", StringComparison.Ordinal))
            {
                builder.Add(new AiWorkParamMapping(AiWorkParamKind.WorkType, isNullableValue));
                hasWorkType = true;
                score += 10;
            }
            else if (underlying.SpecialType == SpecialType.System_String)
            {
                if (name.IndexOf("prompt", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    builder.Add(new AiWorkParamMapping(AiWorkParamKind.Prompt, false));
                    score += 5;
                }
                else if (name.IndexOf("source", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    builder.Add(new AiWorkParamMapping(AiWorkParamKind.EvaluatorSource, false));
                    score += 3;
                }
                else if (name.IndexOf("model", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    builder.Add(new AiWorkParamMapping(AiWorkParamKind.EvaluatorModel, false));
                    score += 3;
                }
                else if (name.IndexOf("kind", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    builder.Add(new AiWorkParamMapping(AiWorkParamKind.KindString, false));
                    score += 3;
                }
                else if (param.HasExplicitDefaultValue)
                {
                    builder.Add(new AiWorkParamMapping(AiWorkParamKind.NullLiteral, false));
                }
                else
                {
                    mappings = EquatableArray<AiWorkParamMapping>.Empty;
                    return false;
                }
            }
            else if (underlying is IArrayTypeSymbol arr
                && string.Equals(arr.ElementType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), "global::System.Type", StringComparison.Ordinal))
            {
                builder.Add(new AiWorkParamMapping(AiWorkParamKind.ToolEntityTypes, false));
                score += 5;
            }
            else if (underlying is INamedTypeSymbol namedCollection
                && namedCollection.IsGenericType
                && namedCollection.TypeArguments.Length == 1
                && string.Equals(namedCollection.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), "global::System.Type", StringComparison.Ordinal)
                && (namedCollection.Name is "IReadOnlyList" or "IReadOnlyCollection" or "IEnumerable"))
            {
                builder.Add(new AiWorkParamMapping(AiWorkParamKind.ToolEntityTypes, false));
                score += 5;
            }
            else if (underlying.SpecialType == SpecialType.System_Double)
            {
                if (name.IndexOf("pass", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    builder.Add(new AiWorkParamMapping(AiWorkParamKind.PassAbove, isNullableValue));
                    score += 4;
                }
                else if (name.IndexOf("reject", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    builder.Add(new AiWorkParamMapping(AiWorkParamKind.RejectBelow, isNullableValue));
                    score += 4;
                }
                else if (param.HasExplicitDefaultValue)
                {
                    builder.Add(new AiWorkParamMapping(isNullableValue ? AiWorkParamKind.NullLiteral : AiWorkParamKind.ZeroDouble, isNullableValue));
                }
                else
                {
                    mappings = EquatableArray<AiWorkParamMapping>.Empty;
                    return false;
                }
            }
            else if (underlying.SpecialType == SpecialType.System_Boolean)
            {
                if (name.IndexOf("agent", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    builder.Add(new AiWorkParamMapping(AiWorkParamKind.IsAgent, isNullableValue));
                    score += 2;
                }
                else if (name.IndexOf("eval", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    builder.Add(new AiWorkParamMapping(AiWorkParamKind.HasEvaluator, isNullableValue));
                    score += 2;
                }
                else if (param.HasExplicitDefaultValue)
                {
                    builder.Add(new AiWorkParamMapping(AiWorkParamKind.FalseLiteral, isNullableValue));
                }
                else
                {
                    mappings = EquatableArray<AiWorkParamMapping>.Empty;
                    return false;
                }
            }
            else if (param.HasExplicitDefaultValue)
            {
                builder.Add(new AiWorkParamMapping(AiWorkParamKind.NullLiteral, isNullableValue));
            }
            else
            {
                mappings = EquatableArray<AiWorkParamMapping>.Empty;
                return false;
            }
        }

        if (!hasWorkType)
        {
            mappings = EquatableArray<AiWorkParamMapping>.Empty;
            return false;
        }

        mappings = new EquatableArray<AiWorkParamMapping>(builder.ToImmutable());
        return true;
    }

    private static PlaybookInfo? ResolvePlaybookInfo(
        GeneratorSyntaxContext context,
        INamedTypeSymbol symbol,
        string displayName,
        INamedTypeSymbol? aiPlaybookBase,
        INamedTypeSymbol? iAiWork,
        CancellationToken cancellationToken)
    {
        var constructedBase = FindConstructedBaseType(symbol, aiPlaybookBase);
        if (constructedBase is null || constructedBase.TypeArguments.Length != 2)
        {
            return null;
        }

        var tIn = constructedBase.TypeArguments[0];
        var tOut = constructedBase.TypeArguments[1];
        if (ContainsErrorType(tIn)
            || ContainsErrorType(tOut)
            || ContainsTypeParameter(tIn)
            || ContainsTypeParameter(tOut)
            || !IsTypeAccessibleFromGeneratedCode(tIn)
            || !IsTypeAccessibleFromGeneratedCode(tOut))
        {
            return null;
        }

        var workTypes = ImmutableArray.CreateBuilder<string>();
        var understandTypes = ImmutableArray.CreateBuilder<string>();

        foreach (var node in context.Node.DescendantNodes(
            n => n == context.Node || n is not TypeDeclarationSyntax))
        {
            if (node is InvocationExpressionSyntax invocation)
            {
                if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
                {
                    var targetType = context.SemanticModel.GetSymbolInfo(memberAccess.Expression, cancellationToken).Symbol as ITypeSymbol
                        ?? context.SemanticModel.GetTypeInfo(memberAccess.Expression, cancellationToken).Type;
                    if (targetType is not null && IsConcreteAiWorkType(targetType, iAiWork, symbol))
                    {
                        workTypes.Add(ToTypeOfName(targetType));
                    }
                }

                var symbolInfo = context.SemanticModel.GetSymbolInfo(invocation, cancellationToken);
                if (symbolInfo.Symbol is IMethodSymbol method)
                {
                    if (method.ContainingType is not null
                        && IsConcreteAiWorkType(method.ContainingType, iAiWork, symbol))
                    {
                        workTypes.Add(ToTypeOfName(method.ContainingType));
                    }

                    if (method.ReceiverType is INamedTypeSymbol receiverType
                        && IsConcreteAiWorkType(receiverType, iAiWork, symbol))
                    {
                        workTypes.Add(ToTypeOfName(receiverType));
                    }

                    var isUnderstand = string.Equals(method.Name, "Understand", StringComparison.Ordinal);
                    foreach (var targ in method.TypeArguments)
                    {
                        if (IsConcreteAiWorkType(targ, iAiWork, symbol))
                        {
                            workTypes.Add(ToTypeOfName(targ));
                        }

                        if (isUnderstand && IsConcreteUnderstandType(targ))
                        {
                            understandTypes.Add(ToTypeOfName(targ));
                        }
                    }
                }
            }
            else if (node is BaseObjectCreationExpressionSyntax creation)
            {
                var createdType = context.SemanticModel.GetTypeInfo(creation, cancellationToken).Type;
                if (createdType is not null && IsConcreteAiWorkType(createdType, iAiWork, symbol))
                {
                    workTypes.Add(ToTypeOfName(createdType));
                }
            }
        }

        return new PlaybookInfo(
            displayName,
            ToTypeOfName(tIn),
            ToTypeOfName(tOut),
            ToSortedDistinctEquatableArray(workTypes),
            ToSortedDistinctEquatableArray(understandTypes));
    }

    private static INamedTypeSymbol? FindConstructedBaseType(
        INamedTypeSymbol symbol,
        INamedTypeSymbol? openGenericBase)
    {
        if (openGenericBase is null) return null;

        for (var current = symbol.BaseType; current is not null; current = current.BaseType)
        {
            if (current.IsGenericType
                && SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, openGenericBase))
            {
                return current;
            }
        }

        return null;
    }

    private static bool IsConcreteAiWorkType(
        ITypeSymbol type,
        INamedTypeSymbol? iAiWork,
        INamedTypeSymbol playbookSymbol)
    {
        if (iAiWork is null) return false;
        if (type is not INamedTypeSymbol named) return false;
        if (named.TypeKind != TypeKind.Class || named.IsAbstract) return false;
        if (named.IsUnboundGenericType || ContainsTypeParameter(named) || ContainsErrorType(named)) return false;
        if (SymbolEqualityComparer.Default.Equals(named, playbookSymbol)) return false;
        if (!IsTypeAccessibleFromGeneratedCode(named)) return false;
        return Implements(named, iAiWork);
    }

    private static bool IsConcreteUnderstandType(ITypeSymbol type)
    {
        if (type.IsAbstract) return false;
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Enum or TypeKind.Array)) return false;
        if (ContainsTypeParameter(type) || ContainsErrorType(type)) return false;
        if (type is INamedTypeSymbol named && named.IsUnboundGenericType) return false;
        return IsTypeAccessibleFromGeneratedCode(type);
    }

    private static bool IsTypeAccessibleFromGeneratedCode(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
        {
            return IsTypeAccessibleFromGeneratedCode(array.ElementType);
        }

        if (type is INamedTypeSymbol named)
        {
            if (!IsAccessibleFromGeneratedCode(named))
            {
                return false;
            }

            if (named.IsGenericType)
            {
                foreach (var arg in named.TypeArguments)
                {
                    if (!IsTypeAccessibleFromGeneratedCode(arg))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static bool ContainsTypeParameter(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.TypeParameter) return true;
        if (type is INamedTypeSymbol named && named.IsGenericType)
        {
            foreach (var arg in named.TypeArguments)
            {
                if (ContainsTypeParameter(arg)) return true;
            }
        }
        else if (type is IArrayTypeSymbol array)
        {
            return ContainsTypeParameter(array.ElementType);
        }

        return false;
    }

    private static bool ContainsErrorType(ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Error) return true;
        if (type is INamedTypeSymbol named && named.IsGenericType)
        {
            foreach (var arg in named.TypeArguments)
            {
                if (ContainsErrorType(arg)) return true;
            }
        }
        else if (type is IArrayTypeSymbol array)
        {
            return ContainsErrorType(array.ElementType);
        }

        return false;
    }

    /// <summary>The type as a cast names it: nullable annotations kept, so a setter assigns without a nullability warning.</summary>
    private static string ToCastName(ITypeSymbol type)
        => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));

    private static string ToTypeOfName(ITypeSymbol type)
    {
        var normalized = type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated
            ? type.WithNullableAnnotation(NullableAnnotation.None)
            : type;
        return normalized.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
    }

    private static EquatableArray<string> ToSortedDistinctEquatableArray(ImmutableArray<string>.Builder builder)
    {
        if (builder.Count == 0)
        {
            return EquatableArray<string>.Empty;
        }

        return new EquatableArray<string>(builder
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static item => item, StringComparer.Ordinal)
            .ToImmutableArray());
    }

    private static DiagnosticLocationInfo ToLocationInfo(Location? location)
    {
        if (location is null || location == Location.None || !location.IsInSource)
        {
            return default;
        }

        var lineSpan = location.GetLineSpan();
        var filePath = lineSpan.Path ?? location.SourceTree?.FilePath ?? string.Empty;
        return new DiagnosticLocationInfo(filePath, location.SourceSpan, lineSpan.Span);
    }

    private static EquatableArray<string> GetSingleStringCapabilities(
        INamedTypeSymbol symbol,
        INamedTypeSymbol? attributeSymbol)
    {
        if (attributeSymbol is null) return EquatableArray<string>.Empty;

        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (var attributeData in symbol.GetAttributes())
        {
            if (attributeData.AttributeClass is null
                || !SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass, attributeSymbol))
            {
                continue;
            }

            if (attributeData.ConstructorArguments.Length == 1
                && attributeData.ConstructorArguments[0].Value is string capability
                && !string.IsNullOrWhiteSpace(capability))
            {
                builder.Add(capability.Trim());
            }
        }

        return builder.Count == 0
            ? EquatableArray<string>.Empty
            : new EquatableArray<string>(builder
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static item => item, StringComparer.Ordinal)
                .ToImmutableArray());
    }

    private static EquatableArray<string> GetActivatesWhenCapabilities(
        INamedTypeSymbol symbol,
        INamedTypeSymbol? attributeSymbol)
    {
        if (attributeSymbol is null) return EquatableArray<string>.Empty;

        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (var attributeData in symbol.GetAttributes())
        {
            if (attributeData.AttributeClass is null
                || !SymbolEqualityComparer.Default.Equals(attributeData.AttributeClass, attributeSymbol))
            {
                continue;
            }

            if (attributeData.ConstructorArguments.Length == 1)
            {
                var arg = attributeData.ConstructorArguments[0];
                if (arg.Kind == TypedConstantKind.Array)
                {
                    foreach (var item in arg.Values)
                    {
                        if (item.Value is string capability && !string.IsNullOrWhiteSpace(capability))
                        {
                            builder.Add(capability.Trim());
                        }
                    }
                }
                else if (arg.Value is string single && !string.IsNullOrWhiteSpace(single))
                {
                    builder.Add(single.Trim());
                }
            }
        }

        return builder.Count == 0
            ? EquatableArray<string>.Empty
            : new EquatableArray<string>(builder
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static item => item, StringComparer.Ordinal)
                .ToImmutableArray());
    }

    private static bool Implements(INamedTypeSymbol type, INamedTypeSymbol interfaceSymbol)
    {
        foreach (var iface in type.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(iface, interfaceSymbol))
            {
                return true;
            }
        }

        return false;
    }

    private static EntityDescriptorInfo? ResolveEntityDescriptorInfo(
        out UnreachableSetterInfo? unreachableIdentitySetter,
        Compilation compilation,
        INamedTypeSymbol symbol,
        string displayName,
        INamedTypeSymbol? iEntity,
        INamedTypeSymbol? iEntityOfT,
        INamedTypeSymbol? identifierAttribute,
        INamedTypeSymbol? dataSourceAttribute,
        INamedTypeSymbol? dataAdapterAttribute,
        INamedTypeSymbol? sourceAdapterAttribute,
        INamedTypeSymbol? storageAttribute,
        INamedTypeSymbol? storageNamingAttribute,
        INamedTypeSymbol? entityTraitAttribute,
        INamedTypeSymbol? softDeleteAttribute,
        INamedTypeSymbol? auditAttribute,
        INamedTypeSymbol? streamChangesAttribute,
        INamedTypeSymbol? embeddingAttribute,
        MemberAttributes memberAttributes)
    {
        unreachableIdentitySetter = null;
        if (iEntity is null || iEntityOfT is null || !Implements(symbol, iEntity))
        {
            return null;
        }

        if (!compilation.IsSymbolAccessibleWithin(symbol, compilation.Assembly))
        {
            return null;
        }

        ITypeSymbol? keyType = null;
        var multipleKeys = false;
        foreach (var iface in symbol.AllInterfaces)
        {
            if (!iface.IsGenericType
                || !SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, iEntityOfT)
                || iface.TypeArguments.Length != 1)
            {
                continue;
            }

            var candidateKey = iface.TypeArguments[0];
            if (keyType is null)
            {
                keyType = candidateKey;
            }
            else if (!SymbolEqualityComparer.Default.Equals(keyType, candidateKey))
            {
                multipleKeys = true;
                break;
            }
        }

        if (keyType is null || multipleKeys)
        {
            return null;
        }

        if (ContainsErrorType(keyType)
            || ContainsTypeParameter(keyType)
            || !IsTypeAccessibleFromGeneratedCode(keyType)
            || (keyType.IsReferenceType && keyType.NullableAnnotation == NullableAnnotation.Annotated)
            || (keyType is INamedTypeSymbol { IsGenericType: true } nullableKey
                && nullableKey.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T))
        {
            return null;
        }

        // Mirror EntityRootDescriptor.ValidateProperties: bail out if collisions or __koan_type exist so runtime throws identically.
        var publicNames = new HashSet<string>(StringComparer.Ordinal);
        var caseInsensitiveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var current = symbol; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol prop
                    || prop.IsStatic
                    || prop.DeclaredAccessibility != Accessibility.Public)
                {
                    continue;
                }

                if (string.Equals(prop.Name, "__koan_type", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                if (publicNames.Add(prop.Name) && !caseInsensitiveNames.Add(prop.Name))
                {
                    return null;
                }
            }
        }

        // Mirror EntityDescriptor.IdentityName: [Identifier] first, then "Id".
        IPropertySymbol? idProp = null;
        if (identifierAttribute is not null)
        {
            for (var current = symbol; current is not null && current.SpecialType != SpecialType.System_Object && idProp is null; current = current.BaseType)
            {
                foreach (var member in current.GetMembers())
                {
                    if (member is IPropertySymbol prop
                        && !prop.IsStatic
                        && !prop.IsIndexer
                        && prop.DeclaredAccessibility == Accessibility.Public
                        && FindAttribute(prop, identifierAttribute) is not null)
                    {
                        idProp = prop;
                        break;
                    }
                }
            }
        }

        if (idProp is null)
        {
            for (var current = symbol; current is not null && current.SpecialType != SpecialType.System_Object && idProp is null; current = current.BaseType)
            {
                foreach (var member in current.GetMembers("Id"))
                {
                    if (member is IPropertySymbol prop
                        && !prop.IsStatic
                        && !prop.IsIndexer
                        && prop.DeclaredAccessibility == Accessibility.Public)
                    {
                        idProp = prop;
                        break;
                    }
                }
            }
        }

        if (idProp is null
            || idProp.GetMethod is null
            || !compilation.IsSymbolAccessibleWithin(idProp, compilation.Assembly)
            || !compilation.IsSymbolAccessibleWithin(idProp.GetMethod, compilation.Assembly)
            || ContainsErrorType(idProp.Type)
            || ContainsTypeParameter(idProp.Type)
            || !IsTypeAccessibleFromGeneratedCode(idProp.Type)
            || idProp.Type.IsRefLikeType)
        {
            return null;
        }

        // The identity's setter, wherever declared and however accessible: an init-only or non-public one is reached
        // through an UnsafeAccessor declared on its own type, so the member table never needs reflection for it.
        string? identityAccessorTarget = null;
        if (idProp.SetMethod is { } identitySetter
            && (identitySetter.IsInitOnly || !compilation.IsSymbolAccessibleWithin(identitySetter, compilation.Assembly)))
        {
            var declaring = idProp.ContainingType;
            if (declaring.IsGenericType
                || HasOpenGenericContainingType(declaring)
                || !IsAccessibleFromGeneratedCode(declaring))
            {
                unreachableIdentitySetter = new UnreachableSetterInfo(idProp.Name, declaring.ToDisplayString());
                return null;
            }

            identityAccessorTarget = ToTypeOfName(declaring);
        }

        INamedTypeSymbol? highestConcrete = null;
        for (var current = symbol; current is not null && Implements(current, iEntity); current = current.BaseType)
        {
            if (!current.IsAbstract)
            {
                highestConcrete = current;
            }
        }

        if (highestConcrete is null
            || highestConcrete.IsGenericType
            || HasOpenGenericContainingType(highestConcrete)
            || !IsAccessibleFromGeneratedCode(highestConcrete))
        {
            return null;
        }

        var rootTypeName = ToTypeOfName(highestConcrete);
        var variantTypeName = !SymbolEqualityComparer.Default.Equals(symbol, highestConcrete)
            ? displayName
            : null;

        string? declaredDataSource = null;
        if (dataSourceAttribute is not null)
        {
            var dsAttr = FindAttribute(symbol, dataSourceAttribute);
            if (dsAttr is { ConstructorArguments.Length: >= 1 } && dsAttr.ConstructorArguments[0].Value is string dsName)
            {
                declaredDataSource = dsName;
            }
        }

        // Both declarations, raw: the descriptor owns the rule that picks one (EntityDescriptor.DeclaredAdapter).
        var declaredSourceAdapter = FindStringArgInHierarchy(symbol, sourceAdapterAttribute);
        var declaredDataAdapter = FindStringArgInHierarchy(symbol, dataAdapterAttribute);

        // The policy the type declares on itself (EntityPolicy): its own [Storage] and [FrameworkEntity], never a base
        // type's; [OptimizeStorage] is inherited.
        var policyLayout = 0;
        var policyReadOnly = false;
        var policyIgnoreAmbientPartition = false;
        if (FindAttribute(symbol, storageAttribute) is { } ownStorage)
        {
            foreach (var named in ownStorage.NamedArguments)
            {
                switch (named.Key)
                {
                    case "Layout" when named.Value.Value is int layoutValue: policyLayout = layoutValue; break;
                    case "ReadOnly" when named.Value.Value is bool readOnlyValue: policyReadOnly = readOnlyValue; break;
                    case "IgnoreAmbientPartition" when named.Value.Value is bool ignoreValue: policyIgnoreAmbientPartition = ignoreValue; break;
                }
            }
        }

        var policyFramework = FindAttribute(symbol, compilation.GetTypeByMetadataName("Koan.Data.Abstractions.Annotations.FrameworkEntityAttribute")) is not null;
        int? policyOptimization = null;
        string? policyOptimizationReason = null;
        if (FindAttributeInHierarchy(symbol, compilation.GetTypeByMetadataName("Koan.Data.Core.Optimization.OptimizeStorageAttribute")) is { } optimize)
        {
            // Mirrors the attribute: Guid and its default reason, a constructor's (type, reason), or named values.
            policyOptimization = 1;
            policyOptimizationReason = "Entity marked for storage optimization";
            if (optimize.ConstructorArguments.Length >= 1 && optimize.ConstructorArguments[0].Value is int ctorType)
                policyOptimization = ctorType;
            if (optimize.ConstructorArguments.Length >= 2 && optimize.ConstructorArguments[1].Value is string ctorReason && ctorReason.Length > 0)
                policyOptimizationReason = ctorReason;
            foreach (var named in optimize.NamedArguments)
            {
                if (named.Key == "OptimizationType" && named.Value.Value is int namedType) policyOptimization = namedType;
                else if (named.Key == "Reason" && named.Value.Value is string namedReason) policyOptimizationReason = namedReason;
            }
        }

        // [StorageName] is a declaration the descriptor folds; the binding carries [Storage] and [StorageNaming].
        var storageAttr = FindAttributeInHierarchy(symbol, storageAttribute);
        var storageNamingAttr = FindAttribute(symbol, storageNamingAttribute);

        string? storageAttrName = null;
        string? storageAttrNamespace = null;
        if (storageAttr is not null)
        {
            foreach (var named in storageAttr.NamedArguments)
            {
                if (string.Equals(named.Key, "Name", StringComparison.Ordinal) && named.Value.Value is string sName)
                {
                    storageAttrName = sName;
                }
                else if (string.Equals(named.Key, "Namespace", StringComparison.Ordinal) && named.Value.Value is string sNs)
                {
                    storageAttrNamespace = sNs;
                }
            }
        }

        var hasStorageNamingStyle = false;
        var storageNamingStyle = 0;
        if (storageNamingAttr is { ConstructorArguments.Length: >= 1 } && storageNamingAttr.ConstructorArguments[0].Value is int styleInt)
        {
            hasStorageNamingStyle = true;
            storageNamingStyle = styleInt;
        }

        var hasStorageBinding = storageAttr is not null || storageNamingAttr is not null;
        var resolvedStorageName = storageAttrName;

        var traits = 0;
        for (var current = symbol; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var attr in current.GetAttributes())
            {
                if (attr.AttributeClass is null)
                {
                    continue;
                }

                if (softDeleteAttribute is not null && InheritsFrom(attr.AttributeClass, softDeleteAttribute))
                {
                    traits |= 1;
                }
                else if (auditAttribute is not null && InheritsFrom(attr.AttributeClass, auditAttribute))
                {
                    traits |= 2;
                }
                else if (streamChangesAttribute is not null && InheritsFrom(attr.AttributeClass, streamChangesAttribute))
                {
                    traits |= 4;
                }
                else if (embeddingAttribute is not null && InheritsFrom(attr.AttributeClass, embeddingAttribute))
                {
                    traits |= 8;
                }
                else if (entityTraitAttribute is not null && Implements(attr.AttributeClass, entityTraitAttribute))
                {
                    // Unknown custom IEntityTraitAttribute: leave it to the reflective build, which reads the live attribute.
                    return null;
                }
            }
        }

        // The member table (data 2): public instance properties with a public getter, the most derived declaration of
        // a name, in declaration order. Mirrors EntityDescriptor.Reflect; any member this code cannot name sends the whole
        // Entity to the reflective build, so the two never disagree.
        var members = ImmutableArray.CreateBuilder<EntityMemberInfo>();
        var seenMembers = new HashSet<string>(StringComparer.Ordinal);
        for (var current = symbol; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol prop
                    || prop.IsStatic
                    || prop.IsIndexer
                    || prop.DeclaredAccessibility != Accessibility.Public
                    || prop.GetMethod is not { DeclaredAccessibility: Accessibility.Public })
                {
                    continue;
                }

                if (prop.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer
                    || prop.Type.IsRefLikeType
                    || prop.ReturnsByRef
                    || prop.ReturnsByRefReadonly)
                {
                    continue;
                }

                if (!seenMembers.Add(prop.Name))
                {
                    continue;
                }

                if (ContainsErrorType(prop.Type)
                    || ContainsTypeParameter(prop.Type)
                    || !IsTypeAccessibleFromGeneratedCode(prop.Type))
                {
                    return null;
                }

                var flags = 0;
                if (string.Equals(prop.Name, idProp.Name, StringComparison.Ordinal)) flags |= 1;
                if (FindPropertyAttribute(prop, memberAttributes.NotMapped) is not null
                    || FindPropertyAttribute(prop, memberAttributes.IgnoreStorage) is not null) flags |= 2;
                if (FindPropertyAttribute(prop, memberAttributes.Classified) is not null) flags |= 8;
                if (FindPropertyAttribute(prop, memberAttributes.Version) is not null
                    || FindPropertyAttribute(prop, memberAttributes.ConcurrencyToken) is not null
                    || FindPropertyAttribute(prop, memberAttributes.ConcurrencyCheck) is not null) flags |= 32;
                if (FindPropertyAttribute(prop, memberAttributes.Privileged) is not null) flags |= 128;
                if (FindPropertyAttribute(prop, memberAttributes.Trim) is not null) flags |= 1 << 8;
                if (FindPropertyAttribute(prop, memberAttributes.Lowercase) is not null) flags |= 1 << 9;
                if (FindPropertyAttribute(prop, memberAttributes.Uppercase) is not null) flags |= 1 << 10;
                if (FindPropertyAttribute(prop, memberAttributes.EmbeddingIgnore) is not null) flags |= 1 << 13;
                if (FindPropertyAttribute(prop, memberAttributes.Timestamp) is { } timestampAttr)
                {
                    var onSave = timestampAttr.NamedArguments.Any(static named =>
                        string.Equals(named.Key, "OnSave", StringComparison.Ordinal) && named.Value.Value is true);
                    flags |= onSave ? 1 << 12 : 1 << 11;
                }

                if (!TryDeclarations(compilation, memberAttributes.Declarations, PropertyLevels(prop), out var memberDeclarations))
                {
                    return null;
                }

                string? parentTypeName = null;
                var onDelete = 0;
                if (FindPropertyAttribute(prop, memberAttributes.Parent) is { } parentAttr)
                {
                    flags |= 64;
                    var parentType = parentAttr.AttributeClass is { IsGenericType: true, TypeArguments.Length: 1 } generic
                        ? generic.TypeArguments[0]
                        : parentAttr.ConstructorArguments.Length >= 1 ? parentAttr.ConstructorArguments[0].Value as ITypeSymbol : null;
                    if (parentType is null || !IsTypeAccessibleFromGeneratedCode(parentType))
                    {
                        return null;
                    }

                    parentTypeName = ToTypeOfName(parentType);
                    foreach (var named in parentAttr.NamedArguments)
                    {
                        if (string.Equals(named.Key, "OnDelete", StringComparison.Ordinal) && named.Value.Value is int behavior)
                        {
                            onDelete = behavior;
                        }
                    }

                    // DeleteBehavior.SetNull on a reference the compiler knows is not nullable: the reflective build
                    // raises the corrective error, so leave this Entity to it.
                    if (onDelete == 3 && !prop.Type.IsValueType && prop.NullableAnnotation == NullableAnnotation.NotAnnotated)
                    {
                        return null;
                    }
                }

                string? jsonName = null;
                if (FindPropertyAttribute(prop, memberAttributes.JsonPropertyName) is { ConstructorArguments.Length: >= 1 } jsonAttr
                    && jsonAttr.ConstructorArguments[0].Value is string declaredJson)
                {
                    jsonName = declaredJson;
                }

                var priors = ImmutableArray.CreateBuilder<string>();
                if (memberAttributes.RenamedFrom is not null)
                {
                    var seenPriors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    for (var declared = prop; declared is not null; declared = declared.OverriddenProperty)
                    {
                        foreach (var attr in declared.GetAttributes())
                        {
                            if (attr.AttributeClass is null || !InheritsFrom(attr.AttributeClass, memberAttributes.RenamedFrom))
                            {
                                continue;
                            }

                            if (attr.ConstructorArguments.Length >= 1
                                && attr.ConstructorArguments[0].Value is string priorName
                                && !string.IsNullOrWhiteSpace(priorName)
                                && seenPriors.Add(priorName))
                            {
                                priors.Add(priorName);
                            }
                        }
                    }
                }

                // A member's setter is a public, non-init one; the identity's is whichever it declares (above).
                var isIdentity = (flags & 1) != 0;
                var writable = isIdentity
                    ? prop.SetMethod is not null
                    : prop.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false };
                members.Add(new EntityMemberInfo(
                    prop.Name,
                    ToTypeOfName(prop.Type),
                    ToCastName(prop.Type),
                    jsonName,
                    writable,
                    flags,
                    parentTypeName,
                    onDelete,
                    priors.Count == 0 ? EquatableArray<string>.Empty : new EquatableArray<string>(priors.ToImmutable()),
                    isIdentity ? identityAccessorTarget : null,
                    memberDeclarations));
            }
        }

        // Declaration order, most derived type first: the descriptor folds indexes, projection and search in it.
        var orderedMembers = members.ToImmutable();
        if (!TryDeclarations(compilation, memberAttributes.Declarations, TypeLevels(symbol), out var typeDeclarations))
        {
            return null;
        }

        return new EntityDescriptorInfo(
            displayName,
            ToTypeOfName(keyType),
            rootTypeName,
            variantTypeName,
            declaredDataSource,
            declaredSourceAdapter,
            declaredDataAdapter,
            policyLayout,
            policyReadOnly,
            policyIgnoreAmbientPartition,
            policyFramework,
            policyOptimization,
            policyOptimizationReason,
            hasStorageBinding,
            resolvedStorageName,
            storageAttrNamespace,
            hasStorageNamingStyle,
            storageNamingStyle,
            typeDeclarations,
            traits,
            new EquatableArray<EntityMemberInfo>(orderedMembers));
    }

    // The base types the Abstractions assembly names with [EntityDeclarationBase]: attributes it does not own that the
    // descriptor folds. Read from the assembly, so the generator and the reflective build share one list.
    private static ImmutableArray<INamedTypeSymbol> DeclarationBases(INamedTypeSymbol? marker)
    {
        if (marker is null) return ImmutableArray<INamedTypeSymbol>.Empty;
        var bases = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
        foreach (var attr in marker.ContainingAssembly.GetAttributes())
        {
            if (attr.AttributeClass is { Name: "EntityDeclarationBaseAttribute" } declared
                && SymbolEqualityComparer.Default.Equals(declared.ContainingNamespace, marker.ContainingNamespace)
                && attr.ConstructorArguments.Length == 1
                && attr.ConstructorArguments[0].Value is INamedTypeSymbol baseType)
            {
                bases.Add(baseType);
            }
        }

        return bases.ToImmutable();
    }

    // A property's attribute lists as Attribute.GetCustomAttributes(property, inherit: true) walks them: its own
    // declaration, then each one it overrides.
    private static IEnumerable<ImmutableArray<AttributeData>> PropertyLevels(IPropertySymbol property)
    {
        for (var declared = property; declared is not null; declared = declared.OverriddenProperty)
            yield return declared.GetAttributes();
    }

    // A type's attribute lists as Type.GetCustomAttributes(inherit: true) walks them: the type, then each base type.
    private static IEnumerable<ImmutableArray<AttributeData>> TypeLevels(INamedTypeSymbol type)
    {
        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
            yield return current.GetAttributes();
    }

    // The one routine that carries declarations into the registration (data 2). It does not know what any attribute
    // means: each application of a declaration attribute is re-emitted as a construction (constructor arguments, then
    // named arguments, as literals), with GetCustomAttributes(inherit: true)'s rules (a base level contributes only
    // inherited attributes, and a single-use attribute declared nearer hides the base one). The descriptor folds the
    // instances. False when an application is not a constant construction generated code can write, which sends the
    // Entity to the reflective build.
    private static bool TryDeclarations(
        Compilation compilation,
        DeclarationMarker marker,
        IEnumerable<ImmutableArray<AttributeData>> levels,
        out EquatableArray<string> declarations)
    {
        declarations = EquatableArray<string>.Empty;
        if (marker.Marker is null) return true;

        var emitted = ImmutableArray.CreateBuilder<string>();
        var single = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var inheritedLevel = false;
        foreach (var attributes in levels)
        {
            var singleHere = new List<INamedTypeSymbol>();
            foreach (var attr in attributes)
            {
                if (attr.AttributeClass is not { } attributeClass || !IsDeclaration(attributeClass, marker)) continue;

                var (allowMultiple, inherited) = AttributeUsageOf(attributeClass);
                if (inheritedLevel && !inherited) continue;
                if (!allowMultiple)
                {
                    if (single.Contains(attributeClass)) continue;
                    singleHere.Add(attributeClass);
                }

                if (Construction(compilation, attr) is not { } construction) return false;
                emitted.Add(construction);
            }

            single.UnionWith(singleHere);
            inheritedLevel = true;
        }

        if (emitted.Count > 0) declarations = new EquatableArray<string>(emitted.ToImmutable());
        return true;
    }

    private static bool IsDeclaration(INamedTypeSymbol attributeClass, DeclarationMarker marker)
    {
        if (marker.Marker is not null && Implements(attributeClass, marker.Marker)) return true;
        foreach (var baseType in marker.Bases)
        {
            if (InheritsFrom(attributeClass, baseType)) return true;
        }

        return false;
    }

    // [AttributeUsage] as the runtime reads it: the nearest declaration in the attribute's hierarchy; by default an
    // attribute is single-use and inherited.
    private static (bool AllowMultiple, bool Inherited) AttributeUsageOf(INamedTypeSymbol attributeClass)
    {
        for (var current = attributeClass; current is not null; current = current.BaseType)
        {
            foreach (var attr in current.GetAttributes())
            {
                if (attr.AttributeClass is not { Name: "AttributeUsageAttribute" } usage
                    || usage.ContainingNamespace?.ToDisplayString() != "System")
                {
                    continue;
                }

                var allowMultiple = false;
                var inherited = true;
                foreach (var named in attr.NamedArguments)
                {
                    if (named.Key == "AllowMultiple" && named.Value.Value is bool multiple) allowMultiple = multiple;
                    else if (named.Key == "Inherited" && named.Value.Value is bool inherits) inherited = inherits;
                }

                return (allowMultiple, inherited);
            }
        }

        return (false, true);
    }

    // One attribute application as a construction expression, or null when generated code cannot write it.
    private static string? Construction(Compilation compilation, AttributeData attr)
    {
        if (attr.AttributeClass is not { } attributeClass
            || attr.AttributeConstructor is not { } constructor
            || ContainsErrorType(attributeClass)
            || !IsTypeAccessibleFromGeneratedCode(attributeClass)
            || !compilation.IsSymbolAccessibleWithin(constructor, compilation.Assembly)
            || attr.ConstructorArguments.Length != constructor.Parameters.Length)
        {
            return null;
        }

        var sb = new StringBuilder("new ").Append(ToTypeOfName(attributeClass)).Append('(');
        for (var i = 0; i < attr.ConstructorArguments.Length; i++)
        {
            if (Constant(attr.ConstructorArguments[i], constructor.Parameters[i].Type) is not { } argument) return null;
            if (i > 0) sb.Append(", ");
            sb.Append(argument);
        }

        sb.Append(')');
        if (attr.NamedArguments.Length == 0) return sb.ToString();

        sb.Append(" { ");
        for (var i = 0; i < attr.NamedArguments.Length; i++)
        {
            var (name, value) = (attr.NamedArguments[i].Key, attr.NamedArguments[i].Value);
            if (SettableMember(compilation, attributeClass, name) is not { } memberType
                || Constant(value, memberType) is not { } argument)
            {
                return null;
            }

            if (i > 0) sb.Append(", ");
            sb.Append(name).Append(" = ").Append(argument);
        }

        return sb.Append(" }").ToString();
    }

    // The type of the property or field a named argument sets, when generated code can set it.
    private static ITypeSymbol? SettableMember(Compilation compilation, INamedTypeSymbol attributeClass, string name)
    {
        for (var current = attributeClass; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers(name))
            {
                switch (member)
                {
                    case IPropertySymbol { IsStatic: false, SetMethod: { } setter } property
                        when compilation.IsSymbolAccessibleWithin(setter, compilation.Assembly):
                        return property.Type;
                    case IFieldSymbol { IsStatic: false, IsReadOnly: false, IsConst: false } field
                        when compilation.IsSymbolAccessibleWithin(field, compilation.Assembly):
                        return field.Type;
                }
            }
        }

        return null;
    }

    // An attribute argument as a literal cast to the parameter or member type, so the same constructor is chosen.
    private static string? Constant(TypedConstant constant, ITypeSymbol target)
    {
        if (ContainsErrorType(target) || !IsTypeAccessibleFromGeneratedCode(target)) return null;

        string? value;
        if (constant.Kind == TypedConstantKind.Error) return null;
        if (constant.IsNull)
        {
            value = "null";
        }
        else if (constant.Kind == TypedConstantKind.Array)
        {
            if (constant.Type is not IArrayTypeSymbol array) return null;
            var elements = new List<string>(constant.Values.Length);
            foreach (var element in constant.Values)
            {
                if (Constant(element, array.ElementType) is not { } item) return null;
                elements.Add(item);
            }

            value = "new " + ToTypeOfName(array.ElementType) + "[] { " + string.Join(", ", elements) + " }";
        }
        else if (constant.Kind == TypedConstantKind.Type)
        {
            if (constant.Value is not ITypeSymbol type || ContainsErrorType(type) || !IsTypeAccessibleFromGeneratedCode(type)) return null;
            value = "typeof(" + ToTypeOfName(type) + ")";
        }
        else if (constant.Kind == TypedConstantKind.Enum)
        {
            if (constant.Type is null || !IsTypeAccessibleFromGeneratedCode(constant.Type) || Literal(constant.Value) is not { } underlying) return null;
            value = "(" + ToTypeOfName(constant.Type) + ")(" + underlying + ")";
        }
        else
        {
            value = Literal(constant.Value);
            if (value is null) return null;
        }

        return "(" + ToCastName(target) + ")(" + value + ")";
    }

    private static string? Literal(object? value) => value switch
    {
        string text => SymbolDisplay.FormatLiteral(text, true),
        char character => SymbolDisplay.FormatLiteral(character, true),
        bool flag => flag ? "true" : "false",
        double d when double.IsNaN(d) => "double.NaN",
        double d when double.IsPositiveInfinity(d) => "double.PositiveInfinity",
        double d when double.IsNegativeInfinity(d) => "double.NegativeInfinity",
        double d => d.ToString("R", CultureInfo.InvariantCulture) + "D",
        float f when float.IsNaN(f) => "float.NaN",
        float f when float.IsPositiveInfinity(f) => "float.PositiveInfinity",
        float f when float.IsNegativeInfinity(f) => "float.NegativeInfinity",
        float f => f.ToString("R", CultureInfo.InvariantCulture) + "F",
        decimal m => m.ToString(CultureInfo.InvariantCulture) + "M",
        long l => l.ToString(CultureInfo.InvariantCulture) + "L",
        ulong ul => ul.ToString(CultureInfo.InvariantCulture) + "UL",
        uint ui => ui.ToString(CultureInfo.InvariantCulture) + "U",
        int or short or ushort or byte or sbyte => ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture),
        _ => null,
    };

    // An attribute on the property or on a property it overrides, matching Attribute.IsDefined(property, type, true).
    private static AttributeData? FindPropertyAttribute(IPropertySymbol property, INamedTypeSymbol? attributeSymbol)
    {
        if (attributeSymbol is null) return null;
        for (var declared = property; declared is not null; declared = declared.OverriddenProperty)
        {
            if (FindAttribute(declared, attributeSymbol) is { } found) return found;
        }

        return null;
    }

    private static AttributeData? FindAttributeInHierarchy(INamedTypeSymbol symbol, INamedTypeSymbol? attributeSymbol)
    {
        if (attributeSymbol is null) return null;

        for (var current = symbol; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            var found = FindAttribute(current, attributeSymbol);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static string? FindStringArgInHierarchy(INamedTypeSymbol symbol, INamedTypeSymbol? attributeSymbol)
    {
        var attr = FindAttributeInHierarchy(symbol, attributeSymbol);
        return attr is { ConstructorArguments.Length: >= 1 } && attr.ConstructorArguments[0].Value is string text
            ? text
            : null;
    }

    private static bool IsAccessibleFromGeneratedCode(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal
                || current.DeclaredAccessibility is not (
                    Accessibility.Public
                    or Accessibility.Internal
                    or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasOpenGenericContainingType(INamedTypeSymbol type)
    {
        for (var current = type.ContainingType; current is not null; current = current.ContainingType)
        {
            if (current.IsGenericType)
            {
                return true;
            }
        }

        return false;
    }

    private static EquatableArray<string> GetContributionTargets(
        INamedTypeSymbol type,
        INamedTypeSymbol? contributionInterface)
    {
        if (contributionInterface is null) return EquatableArray<string>.Empty;

        var targets = type.AllInterfaces
            .Where(contract =>
                contract.IsGenericType
                && SymbolEqualityComparer.Default.Equals(
                    contract.OriginalDefinition,
                    contributionInterface))
            .Select(static contract =>
                contract.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static target => target, StringComparer.Ordinal)
            .ToImmutableArray();

        return targets.IsEmpty
            ? EquatableArray<string>.Empty
            : new EquatableArray<string>(targets);
    }

    private static AttributeData? FindAttribute(ISymbol symbol, INamedTypeSymbol? attributeSymbol)
    {
        if (attributeSymbol is null) return null;

        foreach (var attributeData in symbol.GetAttributes())
        {
            if (attributeData.AttributeClass is null) continue;
            if (InheritsFrom(attributeData.AttributeClass, attributeSymbol))
            {
                return attributeData;
            }
        }

        return null;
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

    private enum AiWorkParamKind
    {
        WorkType,
        Prompt,
        ToolEntityTypes,
        PassAbove,
        RejectBelow,
        EvaluatorSource,
        EvaluatorModel,
        IsAgent,
        HasEvaluator,
        KindString,
        NullLiteral,
        ZeroDouble,
        FalseLiteral
    }

    private readonly record struct AiWorkParamMapping(AiWorkParamKind Kind, bool IsNullable);

    private readonly record struct AiWorkRegistryBinding(
        string? DescriptorTypeName,
        EquatableArray<AiWorkParamMapping> Parameters);

    private readonly record struct CompilationMetadata(
        string? AssemblyName,
        bool HasRegistryInfrastructure,
        bool HasEmbeddingRegistry,
        bool HasEntityDescriptor,
        AiWorkRegistryBinding? AiWorkRegistry);

    private readonly record struct ProjectSettings(string? Identity, bool IsTestProject);

    private readonly record struct IdentityMetadata(
        string? AssemblyName,
        bool HasRegistryInfrastructure,
        bool HasModuleIdentityMetadata);

    private readonly record struct DiagnosticLocationInfo(
        string FilePath,
        TextSpan Span,
        LinePositionSpan LineSpan)
    {
        public Location ToLocation()
            => string.IsNullOrEmpty(FilePath)
                ? Location.None
                : Location.Create(FilePath, Span, LineSpan);
    }

    private readonly record struct PlaybookInfo(
        string PlaybookType,
        string InputType,
        string OutputType,
        EquatableArray<string> WorkTypes,
        EquatableArray<string> UnderstandTypes);

    private readonly record struct AiWorkInfo(
        string WorkType,
        bool IsAgent,
        string? Prompt,
        EquatableArray<string> ToolEntityTypes,
        bool HasEvaluator,
        double PassAbove,
        double RejectBelow,
        string? EvaluatorSource,
        string? EvaluatorModel);

    private readonly record struct MemberAttributes(
        INamedTypeSymbol? NotMapped,
        INamedTypeSymbol? IgnoreStorage,
        INamedTypeSymbol? Classified,
        INamedTypeSymbol? EmbeddingIgnore,
        INamedTypeSymbol? Version,
        INamedTypeSymbol? ConcurrencyToken,
        INamedTypeSymbol? ConcurrencyCheck,
        INamedTypeSymbol? Privileged,
        INamedTypeSymbol? Trim,
        INamedTypeSymbol? Lowercase,
        INamedTypeSymbol? Uppercase,
        INamedTypeSymbol? Timestamp,
        INamedTypeSymbol? Parent,
        INamedTypeSymbol? JsonPropertyName,
        INamedTypeSymbol? RenamedFrom,
        DeclarationMarker Declarations);

    // What makes an attribute a declaration the descriptor folds: the IEntityDeclaration marker, or a base type the
    // Abstractions assembly names with [EntityDeclarationBase].
    private readonly record struct DeclarationMarker(INamedTypeSymbol? Marker, ImmutableArray<INamedTypeSymbol> Bases);

    private readonly record struct EntityMemberInfo(
        string Name,
        string TypeOfName,
        string CastTypeName,
        string? JsonName,
        bool Writable,
        int Flags,
        string? ParentType,
        int OnDelete,
        EquatableArray<string> PriorNames,
        string? SetterAccessorTarget,
        EquatableArray<string> Declarations);

    private readonly record struct EntityDescriptorInfo(
        string EntityType,
        string KeyType,
        string RootType,
        string? VariantType,
        string? DeclaredDataSource,
        string? DeclaredSourceAdapter,
        string? DeclaredDataAdapter,
        int PolicyLayout,
        bool PolicyReadOnly,
        bool PolicyIgnoreAmbientPartition,
        bool PolicyFramework,
        int? PolicyOptimization,
        string? PolicyOptimizationReason,
        bool HasStorageBinding,
        string? StorageName,
        string? StorageNamespace,
        bool HasStorageNamingStyle,
        int StorageNamingStyle,
        EquatableArray<string> Declarations,
        int Traits,
        EquatableArray<EntityMemberInfo> Members);

    private readonly record struct CandidateInfo(
        string DisplayName,
        bool IsConcreteModule,
        bool IsInvalidContributionOwner,
        EquatableArray<string> ContributionTargets,
        EquatableArray<string> Provides,
        EquatableArray<string> Requires,
        EquatableArray<string> ActivatesWhen,
        bool IsServiceDiscoveryAdapter,
        bool IsEmbeddingEntity,
        bool IsConfiguredEntity,
        bool IsConfiguredAi,
        PlaybookInfo? Playbook,
        AiWorkInfo? AiWork,
        EntityDescriptorInfo? EntityDescriptor,
        EquatableArray<string> DiscoveredContracts,
        DiagnosticLocationInfo Location,
        UnreachableSetterInfo? UnreachableIdentitySetter = null,
        DeclaredEntityInfo? DeclaredEntity = null);

    private readonly record struct UnreachableSetterInfo(string Property, string DeclaringType);

    // An Entity declared with the reflective build: the type (or its nearest nameable containing type and the nested
    // names below it) and, where nameable, its key.
    private readonly record struct DeclaredEntityInfo(string Type, string? KeyType, EquatableArray<string> Nested);

    private readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>, IEnumerable<T>
        where T : IEquatable<T>
    {
        public static readonly EquatableArray<T> Empty = new(ImmutableArray<T>.Empty);

        private readonly ImmutableArray<T> _array;

        public EquatableArray(ImmutableArray<T> array)
        {
            _array = array.IsDefault ? ImmutableArray<T>.Empty : array;
        }

        public bool IsEmpty => _array.IsDefaultOrEmpty;

        public int Length => _array.IsDefault ? 0 : _array.Length;

        public ImmutableArray<T> AsImmutableArray() => _array.IsDefault ? ImmutableArray<T>.Empty : _array;

        public bool Equals(EquatableArray<T> other)
        {
            var left = AsImmutableArray();
            var right = other.AsImmutableArray();
            if (left.Length != right.Length) return false;
            for (var i = 0; i < left.Length; i++)
            {
                if (!left[i].Equals(right[i])) return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

        public override int GetHashCode()
        {
            var items = AsImmutableArray();
            unchecked
            {
                var hash = 17;
                foreach (var item in items)
                {
                    hash = (hash * 31) + item.GetHashCode();
                }
                return hash;
            }
        }

        public static bool operator ==(EquatableArray<T> left, EquatableArray<T> right) => left.Equals(right);

        public static bool operator !=(EquatableArray<T> left, EquatableArray<T> right) => !left.Equals(right);

        public ImmutableArray<T>.Enumerator GetEnumerator() => AsImmutableArray().GetEnumerator();

        IEnumerator<T> IEnumerable<T>.GetEnumerator() => ((IEnumerable<T>)AsImmutableArray()).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable)AsImmutableArray()).GetEnumerator();
    }

    private readonly record struct RegistryModel(
        ImmutableArray<SemanticModuleInfo> SemanticModules,
        ImmutableArray<string> ServiceDiscoveryAdapters,
        ImmutableArray<string> EmbeddingEntities,
        ImmutableArray<string> ConfiguredEntities,
        ImmutableArray<string> ConfiguredAiTypes,
        ImmutableArray<PlaybookInfo> AiPlaybooks,
        ImmutableArray<AiWorkInfo> AiWorks,
        ImmutableArray<EntityDescriptorInfo> EntityDescriptors,
        ImmutableArray<DeclaredEntityInfo> DeclaredEntities,
        ImmutableArray<DiscoverableInfo> DiscoveredImplementors,
        ImmutableArray<InvalidContributionOwnerInfo> InvalidContributionOwners,
        bool HasEmbeddingRegistry,
        bool HasEntityDescriptor,
        AiWorkRegistryBinding? AiWorkRegistryBinding)
    {
        public bool HasEntries =>
            SemanticModules.Length > 0 ||
            ServiceDiscoveryAdapters.Length > 0 ||
            EmbeddingEntities.Length > 0 ||
            ConfiguredEntities.Length > 0 ||
            ConfiguredAiTypes.Length > 0 ||
            AiPlaybooks.Length > 0 ||
            (AiWorks.Length > 0 && AiWorkRegistryBinding.HasValue) ||
            ((EntityDescriptors.Length > 0 || DeclaredEntities.Length > 0) && HasEntityDescriptor) ||
            DiscoveredImplementors.Length > 0;

        internal static RegistryModel Create(
            string moduleIdentity,
            bool emitSemanticModules,
            bool hasEmbeddingRegistry,
            bool hasEntityDescriptor,
            AiWorkRegistryBinding? aiWorkRegistryBinding,
            ImmutableArray<CandidateInfo> candidates)
        {
            var semanticModules = ImmutableArray.CreateBuilder<SemanticModuleInfo>();
            var serviceDiscoveryAdapters = ImmutableArray.CreateBuilder<string>();
            var embeddingEntities = ImmutableArray.CreateBuilder<string>();
            var configuredEntities = ImmutableArray.CreateBuilder<string>();
            var configuredAiTypes = ImmutableArray.CreateBuilder<string>();
            var playbooksByType = new Dictionary<string, (PlaybookInfo Base, ImmutableArray<string>.Builder Works, ImmutableArray<string>.Builder Understands)>(StringComparer.Ordinal);
            var aiWorks = ImmutableArray.CreateBuilder<AiWorkInfo>();
            var entityDescriptors = ImmutableArray.CreateBuilder<EntityDescriptorInfo>();
            var declaredEntities = ImmutableArray.CreateBuilder<DeclaredEntityInfo>();
            var discoveredImplementors = ImmutableArray.CreateBuilder<DiscoverableInfo>();
            var invalidContributionOwners = ImmutableArray.CreateBuilder<InvalidContributionOwnerInfo>();

            foreach (var candidate in candidates)
            {
                if (candidate.Playbook is not { } pb) continue;
                if (!playbooksByType.TryGetValue(pb.PlaybookType, out var entry))
                {
                    entry = (pb, ImmutableArray.CreateBuilder<string>(), ImmutableArray.CreateBuilder<string>());
                    playbooksByType[pb.PlaybookType] = entry;
                }
                entry.Works.AddRange(pb.WorkTypes.AsImmutableArray());
                entry.Understands.AddRange(pb.UnderstandTypes.AsImmutableArray());
            }

            var distinct = candidates
                .OrderBy(static c => c.DisplayName, StringComparer.Ordinal)
                .ThenBy(static c => c.Location.FilePath, StringComparer.Ordinal)
                .ThenBy(static c => c.Location.Span.Start)
                .GroupBy(static c => c.DisplayName, StringComparer.Ordinal)
                .Select(static g => g.First());

            foreach (var candidate in distinct)
            {
                if (candidate.IsInvalidContributionOwner)
                {
                    invalidContributionOwners.Add(new InvalidContributionOwnerInfo(
                        candidate.DisplayName,
                        candidate.Location));
                }

                if (candidate.IsConcreteModule && emitSemanticModules)
                {
                    semanticModules.Add(new SemanticModuleInfo(
                        moduleIdentity,
                        candidate.DisplayName,
                        candidate.ContributionTargets,
                        candidate.Provides,
                        candidate.Requires,
                        candidate.ActivatesWhen,
                        candidate.Location));
                }

                if (candidate.IsServiceDiscoveryAdapter)
                {
                    serviceDiscoveryAdapters.Add(candidate.DisplayName);
                }

                if (candidate.IsEmbeddingEntity)
                {
                    embeddingEntities.Add(candidate.DisplayName);
                }

                if (candidate.IsConfiguredEntity)
                {
                    configuredEntities.Add(candidate.DisplayName);
                }

                if (candidate.IsConfiguredAi)
                {
                    configuredAiTypes.Add(candidate.DisplayName);
                }

                if (candidate.AiWork is { } aiWork)
                {
                    aiWorks.Add(aiWork);
                }

                if (candidate.EntityDescriptor is { } entityDescriptor)
                {
                    entityDescriptors.Add(entityDescriptor);
                }

                if (candidate.DeclaredEntity is { } declaredEntity)
                {
                    declaredEntities.Add(declaredEntity);
                }

                foreach (var contract in candidate.DiscoveredContracts)
                {
                    discoveredImplementors.Add(new DiscoverableInfo(contract, candidate.DisplayName));
                }
            }

            var aiPlaybooks = playbooksByType.Values
                .Select(static entry => new PlaybookInfo(
                    entry.Base.PlaybookType,
                    entry.Base.InputType,
                    entry.Base.OutputType,
                    ToSortedDistinctEquatableArray(entry.Works),
                    ToSortedDistinctEquatableArray(entry.Understands)))
                .OrderBy(static pb => pb.PlaybookType, StringComparer.Ordinal)
                .ToImmutableArray();

            return new RegistryModel(
                semanticModules.ToImmutable(),
                serviceDiscoveryAdapters
                    .OrderBy(static s => s, StringComparer.Ordinal)
                    .ToImmutableArray(),
                embeddingEntities
                    .OrderBy(static s => s, StringComparer.Ordinal)
                    .ToImmutableArray(),
                configuredEntities
                    .OrderBy(static s => s, StringComparer.Ordinal)
                    .ToImmutableArray(),
                configuredAiTypes
                    .OrderBy(static s => s, StringComparer.Ordinal)
                    .ToImmutableArray(),
                aiPlaybooks,
                aiWorks
                    .OrderBy(static w => w.WorkType, StringComparer.Ordinal)
                    .ToImmutableArray(),
                entityDescriptors
                    .OrderBy(static e => e.EntityType, StringComparer.Ordinal)
                    .ToImmutableArray(),
                declaredEntities
                    .OrderBy(static e => e.Type, StringComparer.Ordinal)
                    .ThenBy(static e => string.Join("+", e.Nested), StringComparer.Ordinal)
                    .ToImmutableArray(),
                discoveredImplementors
                    .OrderBy(static d => d.Contract, StringComparer.Ordinal)
                    .ThenBy(static d => d.Implementer, StringComparer.Ordinal)
                    .ToImmutableArray(),
                invalidContributionOwners.ToImmutable(),
                hasEmbeddingRegistry,
                hasEntityDescriptor,
                aiWorkRegistryBinding);
        }
    }

    private readonly record struct SemanticModuleInfo(
        string Id,
        string TypeName,
        EquatableArray<string> ContributionTargets,
        EquatableArray<string> Provides,
        EquatableArray<string> Requires,
        EquatableArray<string> ActivatesWhen,
        DiagnosticLocationInfo Location);

    private readonly record struct InvalidContributionOwnerInfo(string TypeName, DiagnosticLocationInfo Location);

    private readonly record struct DiscoverableInfo(string Contract, string Implementer);

    private static class RegistryEmitter
    {
        public static string Emit(string assemblyName, RegistryModel model)
        {
            var sb = new StringBuilder();
            var sanitizedAssemblyName = Sanitize(assemblyName);
            sb.AppendLine("// <auto-generated />");
            sb.AppendLine("#nullable enable");
            sb.AppendLine("#pragma warning disable CS0612, CS0618");
            sb.AppendLine("namespace Koan.Core.Hosting.Registry;");
            sb.AppendLine();
            sb.Append("file static class KoanRegistryModule_").Append(sanitizedAssemblyName).AppendLine();
            sb.AppendLine("{");
            sb.AppendLine("    [global::System.Runtime.CompilerServices.ModuleInitializer]");
            sb.Append("    internal static void RegisterAssembly_").Append(sanitizedAssemblyName).AppendLine("()");
            sb.AppendLine("    {");

            foreach (var module in model.SemanticModules)
            {
                sb.AppendLine("        global::Koan.Core.Hosting.Registry.KoanRegistry.RegisterSemanticModule(");
                sb.Append("            ").Append(ToLiteral(module.Id)).AppendLine(",");
                sb.Append("            typeof(").Append(module.TypeName).AppendLine("),");
                sb.Append("            static () => new ").Append(module.TypeName).AppendLine("(),");
                sb.Append("            ").Append(ToContributionBindings(module.TypeName, module.ContributionTargets));
                if (!module.Provides.IsEmpty)
                {
                    sb.AppendLine(",");
                    sb.Append("            provides: ").Append(ToStringArray(module.Provides));
                }
                if (!module.Requires.IsEmpty)
                {
                    sb.AppendLine(",");
                    sb.Append("            requires: ").Append(ToStringArray(module.Requires));
                }
                if (!module.ActivatesWhen.IsEmpty)
                {
                    sb.AppendLine(",");
                    sb.Append("            activatesWhen: ").Append(ToStringArray(module.ActivatesWhen));
                }
                sb.AppendLine(");");
            }

            if (model.ServiceDiscoveryAdapters.Length > 0)
            {
                sb.AppendLine("        global::Koan.Core.Hosting.Registry.KoanRegistry.RegisterServiceDiscoveryAdapters(new global::Koan.Core.Hosting.Registry.KoanRegistry.ServiceDiscoveryAdapterDescriptor[]");
                sb.AppendLine("        {");
                foreach (var typeName in model.ServiceDiscoveryAdapters)
                {
                    sb.Append("            new global::Koan.Core.Hosting.Registry.KoanRegistry.ServiceDiscoveryAdapterDescriptor(typeof(").Append(typeName).AppendLine(")),");
                }
                sb.AppendLine("        });");
            }

            if (model.DiscoveredImplementors.Length > 0)
            {
                foreach (var group in model.DiscoveredImplementors.GroupBy(static d => d.Contract, StringComparer.Ordinal))
                {
                    sb.Append("        global::Koan.Core.Hosting.Registry.KoanRegistry.RegisterDiscoveredImplementors(typeof(").Append(group.Key).AppendLine("), new global::System.Type[]");
                    sb.AppendLine("        {");
                    foreach (var info in group)
                    {
                        sb.Append("            typeof(").Append(info.Implementer).AppendLine("),");
                    }
                    sb.AppendLine("        });");
                }
            }

            if (model.EmbeddingEntities.Length > 0 && model.HasEmbeddingRegistry)
            {
                sb.AppendLine("        global::Koan.Data.AI.EmbeddingRegistry.RegisterTypes(new global::System.Type[]");
                sb.AppendLine("        {");
                foreach (var typeName in model.EmbeddingEntities)
                {
                    sb.Append("            typeof(").Append(typeName).AppendLine("),");
                }
                sb.AppendLine("        });");
            }

            if (model.ConfiguredEntities.Length > 0)
            {
                foreach (var typeName in model.ConfiguredEntities)
                {
                    sb.Append("        global::Koan.Core.Hosting.Registry.KoanRegistry.RegisterEntityConfiguration(typeof(")
                        .Append(typeName)
                        .Append("), static () => InvokeConfigure<")
                        .Append(typeName)
                        .AppendLine(">());");
                }
            }

            if (model.ConfiguredAiTypes.Length > 0)
            {
                foreach (var typeName in model.ConfiguredAiTypes)
                {
                    sb.Append("        global::Koan.Core.Hosting.Registry.KoanRegistry.RegisterAiConfiguration(typeof(")
                        .Append(typeName)
                        .Append("), static () => InvokeConfigureAi<")
                        .Append(typeName)
                        .AppendLine(">());");
                }
            }

            if (model.AiPlaybooks.Length > 0)
            {
                foreach (var playbook in model.AiPlaybooks)
                {
                    sb.Append("        global::Koan.Core.Hosting.Registry.KoanRegistry.RegisterAiPlaybook(typeof(")
                        .Append(playbook.PlaybookType)
                        .Append("), typeof(")
                        .Append(playbook.InputType)
                        .Append("), typeof(")
                        .Append(playbook.OutputType)
                        .Append("), ")
                        .Append(ToTypeArray(playbook.WorkTypes))
                        .Append(", ")
                        .Append(ToTypeArray(playbook.UnderstandTypes))
                        .AppendLine(");");
                }
            }

            if (model.AiWorks.Length > 0 && model.AiWorkRegistryBinding is { } aiWorkBinding)
            {
                foreach (var work in model.AiWorks)
                {
                    var args = string.Join(", ", aiWorkBinding.Parameters.Select(p => FormatAiWorkArgument(p, work)));
                    sb.Append("        global::Koan.AI.AiWorkRegistry.Register(");
                    if (!string.IsNullOrEmpty(aiWorkBinding.DescriptorTypeName))
                    {
                        sb.Append("new ").Append(aiWorkBinding.DescriptorTypeName).Append('(').Append(args).Append(')');
                    }
                    else
                    {
                        sb.Append(args);
                    }
                    sb.AppendLine(");");
                }
            }

            var setterAccessors = new List<(string Name, string Target, string Property, string ValueType)>();
            if (model.EntityDescriptors.Length > 0 && model.HasEntityDescriptor)
            {
                foreach (var shape in model.EntityDescriptors)
                {
                    sb.Append("        global::Koan.Data.Core.Model.EntityDescriptor.Register<")
                        .Append(shape.EntityType).Append(", ").Append(shape.KeyType)
                        .AppendLine(">(static () => new global::Koan.Data.Core.Model.EntityDescriptor(");
                    sb.Append("            typeof(").Append(shape.EntityType).AppendLine("),");
                    sb.Append("            typeof(").Append(shape.KeyType).AppendLine("),");
                    sb.Append("            typeof(").Append(shape.RootType).AppendLine("),");
                    sb.Append("            ").Append(shape.VariantType is null ? "null" : "typeof(" + shape.VariantType + ")").AppendLine(",");
                    sb.AppendLine("            new global::Koan.Data.Core.Model.EntityMember[]");
                    sb.AppendLine("            {");
                    foreach (var member in shape.Members)
                    {
                        // The property as the Entity type reflects it, resolved once here with literals (trim-safe). Naming
                        // its type picks the most derived declaration where a base's is hidden, as the reflective build does.
                        sb.Append("                new(typeof(").Append(shape.EntityType).Append(").GetProperty(")
                            .Append(ToLiteral(member.Name))
                            .Append(", global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.Instance, null, typeof(")
                            .Append(member.TypeOfName).Append("), global::System.Type.EmptyTypes, null)!, ")
                            .Append(ToLiteral(member.JsonName)).Append(", ")
                            .Append("static e => ((").Append(shape.EntityType).Append(")e).").Append(member.Name).Append(", ");
                        if (member.Writable && member.SetterAccessorTarget is { } accessorTarget)
                        {
                            var accessorName = "__KoanSet_" + setterAccessors.Count.ToString(CultureInfo.InvariantCulture);
                            setterAccessors.Add((accessorName, accessorTarget, member.Name, member.CastTypeName));
                            sb.Append("static (e, v) => ").Append(accessorName).Append("((").Append(shape.EntityType).Append(")e, (")
                                .Append(member.CastTypeName).Append(")v!), ");
                        }
                        else if (member.Writable)
                        {
                            sb.Append("static (e, v) => ((").Append(shape.EntityType).Append(")e).").Append(member.Name)
                                .Append(" = (").Append(member.CastTypeName).Append(")v!, ");
                        }
                        else
                        {
                            sb.Append("null, ");
                        }
                        sb.Append("(global::Koan.Data.Core.Model.EntityMemberFlags)").Append(member.Flags.ToString(CultureInfo.InvariantCulture));
                        if (member.ParentType is not null || member.OnDelete != 0 || !member.PriorNames.IsEmpty)
                        {
                            sb.Append(", ").Append(member.ParentType is null ? "null" : "typeof(" + member.ParentType + ")")
                                .Append(", (global::Koan.Data.Abstractions.Annotations.DeleteBehavior)").Append(member.OnDelete.ToString(CultureInfo.InvariantCulture))
                                .Append(", ").Append(member.PriorNames.IsEmpty ? "null" : ToStringArray(member.PriorNames));
                        }
                        if (!member.Declarations.IsEmpty)
                        {
                            sb.Append(", declarations: ").Append(ToAttributeArray(member.Declarations));
                        }
                        sb.AppendLine("),");
                    }
                    sb.AppendLine("            },");
                    sb.Append("            ").Append(ToLiteral(shape.DeclaredDataSource)).AppendLine(",");
                    sb.Append("            ").Append(ToLiteral(shape.DeclaredSourceAdapter)).AppendLine(",");
                    sb.Append("            ").Append(ToLiteral(shape.DeclaredDataAdapter)).AppendLine(",");
                    if (shape.HasStorageBinding)
                    {
                        var styleExpr = shape.HasStorageNamingStyle
                            ? $"(global::Koan.Data.Abstractions.Naming.StorageNamingStyle){shape.StorageNamingStyle.ToString(CultureInfo.InvariantCulture)}"
                            : "null";
                        sb.Append("            new global::Koan.Data.Core.Model.EntityStorageBinding(")
                            .Append(ToLiteral(shape.StorageName)).Append(", ")
                            .Append(ToLiteral(shape.StorageNamespace)).Append(", ")
                            .Append(styleExpr)
                            .AppendLine("),");
                    }
                    else
                    {
                        sb.AppendLine("            null,");
                    }
                    if (shape.PolicyLayout != 0 || shape.PolicyReadOnly || shape.PolicyIgnoreAmbientPartition || shape.PolicyFramework || shape.PolicyOptimization is not null)
                    {
                        sb.Append("            new global::Koan.Data.Core.Model.EntityPolicy((global::Koan.Data.Abstractions.Annotations.StorageLayout)")
                            .Append(shape.PolicyLayout.ToString(CultureInfo.InvariantCulture)).Append(", ")
                            .Append(shape.PolicyReadOnly ? "true" : "false").Append(", ")
                            .Append(shape.PolicyIgnoreAmbientPartition ? "true" : "false").Append(", ")
                            .Append(shape.PolicyFramework ? "true" : "false").Append(", ")
                            .Append(shape.PolicyOptimization is { } optimization
                                ? "(global::Koan.Data.Core.Optimization.StorageOptimizationType)" + optimization.ToString(CultureInfo.InvariantCulture)
                                : "null").Append(", ")
                            .Append(ToLiteral(shape.PolicyOptimizationReason)).AppendLine("),");
                    }
                    else
                    {
                        sb.AppendLine("            null,");
                    }
                    sb.Append("            ").Append(shape.Declarations.IsEmpty ? "null" : ToAttributeArray(shape.Declarations)).AppendLine(",");
                    sb.Append("            (global::Koan.Data.Abstractions.Annotations.EntityTraitKind)")
                        .Append(shape.Traits.ToString(CultureInfo.InvariantCulture)).AppendLine("));");
                }
            }

            // Entities the member table cannot describe: declared now, so the host's catalog knows them; their
            // descriptor is the reflective build, which the Declare call's annotations name.
            if (model.DeclaredEntities.Length > 0 && model.HasEntityDescriptor)
            {
                foreach (var declared in model.DeclaredEntities)
                {
                    sb.Append("        global::Koan.Data.Core.Model.EntityDescriptor.Declare");
                    if (declared.KeyType is { } key && declared.Nested.IsEmpty)
                    {
                        sb.Append('<').Append(declared.Type).Append(", ").Append(key).AppendLine(">();");
                        continue;
                    }

                    sb.Append("(typeof(").Append(declared.Type).Append(')');
                    foreach (var name in declared.Nested)
                    {
                        sb.Append(".GetNestedType(").Append(ToLiteral(name))
                            .Append(", global::System.Reflection.BindingFlags.Public | global::System.Reflection.BindingFlags.NonPublic)!");
                    }
                    sb.AppendLine(");");
                }
            }

            sb.AppendLine("    }");

            // An identity whose setter is init-only or not reachable from here: the runtime binds it by name, no reflection.
            foreach (var accessor in setterAccessors)
            {
                sb.AppendLine();
                sb.Append("    [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = \"set_")
                    .Append(accessor.Property).AppendLine("\")]");
                sb.Append("    private static extern void ").Append(accessor.Name).Append('(').Append(accessor.Target).Append(" target, ")
                    .Append(accessor.ValueType).AppendLine(" value);");
            }

            if (model.ConfiguredEntities.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine("    private static void InvokeConfigure<T>() where T : global::Koan.Core.IConfiguredEntity => T.Configure();");
            }

            if (model.ConfiguredAiTypes.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine("    private static void InvokeConfigureAi<T>() where T : global::Koan.AI.IConfiguredAi => T.Configure();");
            }

            sb.AppendLine("}");

            return sb.ToString();
        }

        public static string EmitModuleIdentity(string identity)
        {
            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated />");
            sb.Append("[assembly: global::System.Reflection.AssemblyMetadata(")
                .Append(ToLiteral(ModuleIdentityMetadataName))
                .Append(", ")
                .Append(ToLiteral(identity))
                .AppendLine(")]");
            return sb.ToString();
        }

        public static string Sanitize(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "Assembly";
            }

            var builder = new StringBuilder(value!.Length);
            foreach (var ch in value)
            {
                builder.Append(char.IsLetterOrDigit(ch) ? ch : '_');
            }

            var result = builder.ToString();
            if (result.Length == 0)
            {
                return "Assembly";
            }

            if (char.IsDigit(result[0]))
            {
                return "_" + result;
            }

            return result;
        }

        private static string ToLiteral(string? value) => value is null ? "null" : SymbolDisplay.FormatLiteral(value, true);

        private static string FormatAiWorkArgument(AiWorkParamMapping mapping, AiWorkInfo work) => mapping.Kind switch
        {
            AiWorkParamKind.WorkType => "typeof(" + work.WorkType + ")",
            AiWorkParamKind.Prompt => ToLiteral(work.Prompt),
            AiWorkParamKind.ToolEntityTypes => ToTypeArray(work.ToolEntityTypes),
            AiWorkParamKind.PassAbove => mapping.IsNullable && !work.HasEvaluator ? "null" : work.PassAbove.ToString("R", CultureInfo.InvariantCulture),
            AiWorkParamKind.RejectBelow => mapping.IsNullable && !work.HasEvaluator ? "null" : work.RejectBelow.ToString("R", CultureInfo.InvariantCulture),
            AiWorkParamKind.EvaluatorSource => ToLiteral(work.EvaluatorSource),
            AiWorkParamKind.EvaluatorModel => ToLiteral(work.EvaluatorModel),
            AiWorkParamKind.IsAgent => work.IsAgent ? "true" : "false",
            AiWorkParamKind.HasEvaluator => work.HasEvaluator ? "true" : "false",
            AiWorkParamKind.KindString => work.IsAgent ? "\"Agent\"" : "\"Judge\"",
            AiWorkParamKind.ZeroDouble => "0d",
            AiWorkParamKind.FalseLiteral => "false",
            _ => "null"
        };

        // The attribute constructions the descriptor folds, as one array expression.
        private static string ToAttributeArray(EquatableArray<string> constructions)
            => "new global::System.Attribute[] { " + string.Join(", ", constructions) + " }";

        private static string ToStringArray(EquatableArray<string> values)
        {
            return "new string[] { " + string.Join(", ", values.Select(ToLiteral)) + " }";
        }

        private static string ToTypeArray(EquatableArray<string> types)
        {
            if (types.IsEmpty)
            {
                return "global::System.Array.Empty<global::System.Type>()";
            }

            return "new global::System.Type[] { "
                + string.Join(", ", types.Select(static typeName => "typeof(" + typeName + ")"))
                + " }";
        }

        private static string ToContributionBindings(
            string moduleType,
            EquatableArray<string> targetTypes)
        {
            if (targetTypes.IsEmpty)
            {
                return "global::System.Array.Empty<global::Koan.Core.Semantics.Contributions.SemanticContributionBinding>()";
            }

            return "new global::Koan.Core.Semantics.Contributions.SemanticContributionBinding[] { "
                + string.Join(", ", targetTypes.Select(targetType =>
                    "new global::Koan.Core.Semantics.Contributions.SemanticContributionBinding("
                    + "typeof(" + targetType + "), "
                    + "static (module, target) => ((global::Koan.Core.Semantics.Contributions.IContributeTo<"
                    + targetType + ">)(" + moduleType + ")module).Contribute((" + targetType + ")target))"))
                + " }";
        }
    }
}
