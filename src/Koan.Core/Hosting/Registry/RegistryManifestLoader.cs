using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Koan.Core.Hosting.Registry;
using Koan.Core.Logging;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Semantics;
using Koan.Core.Semantics.Contributions;
using Koan.Core.Infrastructure;

namespace Koan.Core.Hosting.Bootstrap;

/// <summary>
/// Runtime fallback that reflects loaded assemblies to populate the registry when source-generated
/// manifests are missing.
/// </summary>
internal static class RegistryManifestLoader
{
    private static readonly Type ModuleType = typeof(KoanModule);
    private static readonly Type DiscoveryAdapterInterface = typeof(IServiceDiscoveryAdapter);
    private static readonly Type ConfiguredEntityInterface = typeof(IConfiguredEntity);
    private const string ConfiguredAiInterfaceFullName = "Koan.AI.IConfiguredAi";
    private static readonly ConcurrentDictionary<Assembly, byte> WarnedUnmanifestedAssemblies = new();

    private static readonly string[] SkipPrefixes =
    {
        "System.",
        "Microsoft.",
        "mscorlib",
        "netstandard",
        "WindowsBase",
        "PresentationFramework",
        "PresentationCore",
    };

    public static void PopulateFromAssembly(Assembly assembly)
        => PopulateFromAssemblyCore(assembly, registerSemanticModules: true);

    internal static void PopulateFromAssemblyCore(Assembly assembly, bool registerSemanticModules)
    {
        if (assembly is null) return;
        if (ShouldSkipAssembly(assembly)) return;

        Type[] types;
        try
        {
#pragma warning disable IL2026
            types = assembly.GetTypes();
#pragma warning restore IL2026
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t is not null)!.Cast<Type>().ToArray();
        }
        catch
        {
            return;
        }

        if (types.Length == 0) return;

        var discoveryAdapters = new List<KoanRegistry.ServiceDiscoveryAdapterDescriptor>();
        var discoverables = new Dictionary<Type, List<Type>>();

        var moduleIdentity = assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => string.Equals(
                attribute.Key,
                Constants.Composition.ModuleIdentityMetadataName,
                StringComparison.Ordinal))
            ?.Value;
        if (string.IsNullOrWhiteSpace(moduleIdentity))
        {
            moduleIdentity = assembly.GetName().Name;
        }

        var skipRuntimeModules = assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Any(attribute => string.Equals(
                attribute.Key,
                "Koan.SkipRuntimeModuleDiscovery",
                StringComparison.Ordinal)
                && string.Equals(attribute.Value, "true", StringComparison.OrdinalIgnoreCase));

        var hasGeneratedManifest = !skipRuntimeModules && HasGeneratedRegistryManifest(types);
        var discoveredUnmanifestedModule = false;

        foreach (var type in types)
        {
            try
            {
                if (type is null || type.IsAbstract || type.IsGenericTypeDefinition) continue;

                var isSemanticModule = ModuleType.IsAssignableFrom(type);
                if (isSemanticModule && !skipRuntimeModules && !string.IsNullOrWhiteSpace(moduleIdentity))
                {
                    if (!hasGeneratedManifest && !IsSemanticModuleRegistered(type))
                    {
                        discoveredUnmanifestedModule = true;
                    }

                    if (registerSemanticModules)
                    {
                        var provides = type.GetCustomAttributes<ProvidesCapabilityAttribute>(inherit: false)
                            .Select(static attr => attr.Capability)
                            .Where(static cap => !string.IsNullOrWhiteSpace(cap))
                            .ToArray();
                        var requires = type.GetCustomAttributes<RequiresCapabilityAttribute>(inherit: false)
                            .Select(static attr => attr.Capability)
                            .Where(static cap => !string.IsNullOrWhiteSpace(cap))
                            .ToArray();
                        var activatesWhen = type.GetCustomAttributes<ActivatesWhenAttribute>(inherit: false)
                            .SelectMany(static attr => attr.Capabilities)
                            .Where(static cap => !string.IsNullOrWhiteSpace(cap))
                            .ToArray();

                        KoanRegistry.RegisterSemanticModule(
                            moduleIdentity,
                            type,
                            () => (KoanModule)(Activator.CreateInstance(type)
                                ?? throw new InvalidOperationException($"Koan could not construct semantic module '{type.FullName}'.")),
                            BuildSemanticContributionBindings(type),
                            provides.Length > 0 ? provides : null,
                            requires.Length > 0 ? requires : null,
                            activatesWhen.Length > 0 ? activatesWhen : null);
                    }
                }

                if (DiscoveryAdapterInterface.IsAssignableFrom(type))
                {
                    discoveryAdapters.Add(new KoanRegistry.ServiceDiscoveryAdapterDescriptor(type));
                }

                if (!type.ContainsGenericParameters)
                {
                    if (!KoanRegistry.HasEntityConfiguration(type) && ConfiguredEntityInterface.IsAssignableFrom(type))
                    {
                        var configure = ResolveStaticConfigureAction(type, ConfiguredEntityInterface, nameof(IConfiguredEntity.Configure));
                        if (configure is not null)
                        {
                            KoanRegistry.RegisterEntityConfiguration(type, configure);
                        }
                    }

                    if (!KoanRegistry.HasAiConfiguration(type))
                    {
                        var configuredAiInterface = type.GetInterfaces()
                            .FirstOrDefault(static iface => string.Equals(iface.FullName, ConfiguredAiInterfaceFullName, StringComparison.Ordinal));
                        if (configuredAiInterface is not null)
                        {
                            var configure = ResolveStaticConfigureAction(type, configuredAiInterface, "Configure");
                            if (configure is not null)
                            {
                                KoanRegistry.RegisterAiConfiguration(type, configure);
                            }
                        }
                    }
                }

                if (!type.IsNestedPrivate)
                {
                    foreach (var contract in type.GetInterfaces())
                    {
                        if (contract.GetCustomAttribute<KoanDiscoverableAttribute>(inherit: false) is null) continue;
                        if (!discoverables.TryGetValue(contract, out var implementers))
                        {
                            implementers = new List<Type>();
                            discoverables[contract] = implementers;
                        }
                        implementers.Add(type);
                    }
                }
            }
            catch (Exception ex) when (
                ex is TypeLoadException or FileNotFoundException or FileLoadException or BadImageFormatException)
            {
            }
        }

        if (discoveredUnmanifestedModule)
        {
            WarnUnmanifestedAssemblyOnce(assembly);
        }

        if (discoveryAdapters.Count > 0)
        {
            KoanRegistry.RegisterServiceDiscoveryAdapters(discoveryAdapters);
        }

        foreach (var pair in discoverables)
        {
            KoanRegistry.RegisterDiscoveredImplementors(pair.Key, pair.Value);
        }
    }

    private static bool HasGeneratedRegistryManifest(Type[] types)
    {
        foreach (var type in types)
        {
            if (type is not null
                && string.Equals(type.Namespace, "Koan.Core.Hosting.Registry", StringComparison.Ordinal)
                && type.Name.Contains("KoanRegistryModule_", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSemanticModuleRegistered(Type moduleType)
    {
        foreach (var descriptor in KoanRegistry.GetSemanticModuleDescriptors())
        {
            if (descriptor.ImplementationType == moduleType)
            {
                return true;
            }
        }

        return false;
    }

    private static void WarnUnmanifestedAssemblyOnce(Assembly assembly)
    {
        if (!WarnedUnmanifestedAssemblies.TryAdd(assembly, 0))
        {
            return;
        }

        var assemblyName = assembly.GetName().Name ?? assembly.FullName ?? "<unknown>";
        var outcome =
            $"Assembly '{assemblyName}' defines a KoanModule discovered via runtime reflection fallback because Koan.Core.Registry.Generators did not run at compile time. " +
            "Attach the generator by referencing the Sylin.Koan.Core package or adding <Import Project=\"$(KoanRoot)build\\Koan.SourceConsumer.props\" /> when referencing Koan from source.";

        var logger = KoanLog.CreateLogger(typeof(RegistryManifestLoader).FullName ?? nameof(RegistryManifestLoader));
        KoanLog.BootWarning(logger, "registry.manifest.fallback", outcome, ("assembly", assemblyName));
        if (logger is null && KoanLog.TestSink is null)
        {
            KoanStandardStreams.Diagnostics.WriteLine($"[K:BOOT] warn|registry.manifest.fallback|{outcome}");
        }
    }

    internal static SemanticContributionBinding[] BuildSemanticContributionBindings(Type moduleType)
    {
        ArgumentNullException.ThrowIfNull(moduleType);

        return moduleType.GetInterfaces()
            .Where(static contract =>
                contract.IsGenericType
                && contract.GetGenericTypeDefinition() == typeof(IContributeTo<>))
            .Select(static contract => contract.GetGenericArguments()[0])
            .Distinct()
            .OrderBy(static targetType => targetType.AssemblyQualifiedName, StringComparer.Ordinal)
            .Select(CreateSemanticContributionBinding)
            .ToArray();
    }

    private static SemanticContributionBinding CreateSemanticContributionBinding(Type targetType)
    {
        var factory = typeof(RegistryManifestLoader)
            .GetMethod(
                nameof(CreateSemanticContributionBindingCore),
                BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(targetType);
        return (SemanticContributionBinding)factory.Invoke(null, null)!;
    }

    private static SemanticContributionBinding CreateSemanticContributionBindingCore<TTarget>() =>
        new(
            typeof(TTarget),
            static (module, target) =>
                ((IContributeTo<TTarget>)module).Contribute((TTarget)target));

    private static Action? ResolveStaticConfigureAction(Type type, Type interfaceType, string methodName)
    {
        MethodInfo? method = null;
        try
        {
            var map = type.GetInterfaceMap(interfaceType);
            for (var i = 0; i < map.InterfaceMethods.Length; i++)
            {
                if (string.Equals(map.InterfaceMethods[i].Name, methodName, StringComparison.Ordinal)
                    && map.InterfaceMethods[i].GetParameters().Length == 0)
                {
                    method = map.TargetMethods[i];
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            // Fallback to direct public static lookup if interface mapping is unavailable for this type shape or under NativeAOT.
        }

        try
        {
            method ??= type.GetMethod(
                methodName,
                BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy,
                binder: null,
                types: Type.EmptyTypes,
                modifiers: null);

            return method is not null && method.IsStatic && method.ReturnType == typeof(void) && !method.ContainsGenericParameters
                ? (Action)Delegate.CreateDelegate(typeof(Action), method)
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or MissingMethodException)
        {
            return null;
        }
    }

    private static bool ShouldSkipAssembly(Assembly assembly)
    {
        var name = assembly.GetName().Name;
        if (string.IsNullOrEmpty(name)) return true;
        foreach (var prefix in SkipPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
