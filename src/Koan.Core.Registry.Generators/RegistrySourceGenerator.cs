using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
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
                compilation.GetTypeByMetadataName("Koan.Data.AI.EmbeddingRegistry") is not null));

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
                rawCandidates);

            foreach (var invalidOwner in model.InvalidContributionOwners)
            {
                spc.ReportDiagnostic(Diagnostic.Create(
                    InvalidContributionOwner,
                    invalidOwner.Location.ToLocation(),
                    invalidOwner.TypeName));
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
        var discoverableAttribute = compilation.GetTypeByMetadataName("Koan.Core.KoanDiscoverableAttribute");
        var embeddingAttribute = compilation.GetTypeByMetadataName("Koan.Data.AI.Attributes.EmbeddingAttribute");
        var providesAttribute = compilation.GetTypeByMetadataName("Koan.Core.ProvidesCapabilityAttribute");
        var requiresAttribute = compilation.GetTypeByMetadataName("Koan.Core.RequiresCapabilityAttribute");
        var activatesWhenAttribute = compilation.GetTypeByMetadataName("Koan.Core.ActivatesWhenAttribute");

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

        if (symbol.IsAbstract
            || symbol.IsGenericType
            || HasOpenGenericContainingType(symbol)
            || symbol.TypeKind != TypeKind.Class
            || !accessibleFromGeneratedCode)
        {
            return isInvalidContributionOwner
                ? new CandidateInfo(
                    displayName,
                    IsConcreteModule: false,
                    IsInvalidContributionOwner: true,
                    EquatableArray<string>.Empty,
                    EquatableArray<string>.Empty,
                    EquatableArray<string>.Empty,
                    EquatableArray<string>.Empty,
                    IsServiceDiscoveryAdapter: false,
                    IsEmbeddingEntity: false,
                    IsConfiguredEntity: false,
                    EquatableArray<string>.Empty,
                    location)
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
            discoveredContracts,
            location);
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

    private readonly record struct CompilationMetadata(
        string? AssemblyName,
        bool HasRegistryInfrastructure,
        bool HasEmbeddingRegistry);

    private readonly record struct ProjectSettings(string? Identity, bool IsTestProject);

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
        EquatableArray<string> DiscoveredContracts,
        DiagnosticLocationInfo Location);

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
        ImmutableArray<DiscoverableInfo> DiscoveredImplementors,
        ImmutableArray<InvalidContributionOwnerInfo> InvalidContributionOwners,
        bool HasEmbeddingRegistry)
    {
        public bool HasEntries =>
            SemanticModules.Length > 0 ||
            ServiceDiscoveryAdapters.Length > 0 ||
            EmbeddingEntities.Length > 0 ||
            ConfiguredEntities.Length > 0 ||
            DiscoveredImplementors.Length > 0;

        internal static RegistryModel Create(
            string moduleIdentity,
            bool emitSemanticModules,
            bool hasEmbeddingRegistry,
            ImmutableArray<CandidateInfo> candidates)
        {
            var semanticModules = ImmutableArray.CreateBuilder<SemanticModuleInfo>();
            var serviceDiscoveryAdapters = ImmutableArray.CreateBuilder<string>();
            var embeddingEntities = ImmutableArray.CreateBuilder<string>();
            var configuredEntities = ImmutableArray.CreateBuilder<string>();
            var discoveredImplementors = ImmutableArray.CreateBuilder<DiscoverableInfo>();
            var invalidContributionOwners = ImmutableArray.CreateBuilder<InvalidContributionOwnerInfo>();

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

                foreach (var contract in candidate.DiscoveredContracts)
                {
                    discoveredImplementors.Add(new DiscoverableInfo(contract, candidate.DisplayName));
                }
            }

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
                discoveredImplementors
                    .OrderBy(static d => d.Contract, StringComparer.Ordinal)
                    .ThenBy(static d => d.Implementer, StringComparer.Ordinal)
                    .ToImmutableArray(),
                invalidContributionOwners.ToImmutable(),
                hasEmbeddingRegistry);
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

            sb.AppendLine("    }");

            if (model.ConfiguredEntities.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine("    private static void InvokeConfigure<T>() where T : global::Koan.Core.IConfiguredEntity => T.Configure();");
            }

            sb.AppendLine("}");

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

        private static string ToStringArray(EquatableArray<string> values)
        {
            return "new string[] { " + string.Join(", ", values.Select(ToLiteral)) + " }";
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
