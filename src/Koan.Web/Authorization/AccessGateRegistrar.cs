using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Koan.Core.Hosting.Bootstrap;
using Koan.Data.Abstractions;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Authorization;

namespace Koan.Web.Authorization;

/// <summary>
/// SEC-0004: boot-time fail-fast validation of every <c>[Access]</c> declaration. Scans the populated
/// <see cref="AssemblyCache"/> at registrar time (after the bootstrapper's assembly-closure pass), compiles each
/// <c>[Access]</c>-bearing entity, and AGGREGATES every malformed declaration into ONE
/// <see cref="AccessGateException"/> so a developer sees all bad gates in a single boot rather than one-at-a-time
/// on first request. A typo can therefore never reach production as a silently-open or silently-denied gate.
/// SEC-0012: an entity's <c>[Authorize]</c> / <c>[RequireScope]</c> floor is compiled here too, so a requirement the
/// gate cannot express stops boot instead of failing each request.
/// </summary>
internal static class AccessGateRegistrar
{
    /// <summary>Compiles every declaration, and returns the entities whose controller's bare <c>[Authorize]</c> is lowered into their gate
    /// as "authenticated" (SEC-0043): the gate cache applies it to every action the entity does not declare.</summary>
    public static IReadOnlySet<Type> Validate() => Validate(AssemblyCache.Instance.GetAllAssemblies());

    internal static IReadOnlySet<Type> Validate(IEnumerable<Assembly> assemblies)
    {
        var failures = new List<string>();
        var floors = new HashSet<Type>();
        var types = LoadTypes(assemblies).ToArray();
        foreach (var type in types)
        {
            try
            {
                if (EntityControllerFloor.Lower(type) is { } entity) floors.Add(entity);
            }
            catch (AccessGateException ex)
            {
                failures.Add(ex.Message);
            }
        }

        foreach (var declaration in DiscoverAccessDeclarations(types))
        {
            try
            {
                if (declaration is Type type)
                {
                    AccessGateCache.Compile(type);
                    if (type.IsDefined(typeof(CommandAttribute), inherit: false)
                        && !type.IsAbstract
                        && !type.ContainsGenericParameters)
                    {
                        var resultType = CommandEndpointRegistry.ResolveResultType(type);
                        var controllerType = CommandEndpointRegistry.CreateControllerType(type, resultType);
                        var execute = controllerType.GetMethod(nameof(CommandEndpointController<Data.Core.Commands.ICommand<object>, object>.Execute))!;
                        AccessGateCache.Compile(execute);
                    }
                }
                else if (declaration is MethodInfo verb) AccessGateCache.Compile(verb);
                else AccessGateCache.Compile((PropertyInfo)declaration);
            }
            catch (AccessGateException ex)
            {
                failures.Add(ex.Message);
            }
        }

        if (failures.Count == 0) return floors;

        var sb = new StringBuilder();
        sb.Append(failures.Count).AppendLine(" malformed [Access] declaration(s) found at boot:");
        foreach (var f in failures) sb.Append("  • ").AppendLine(f);
        throw new AccessGateException(sb.ToString());
    }

    private static IEnumerable<Type> LoadTypes(IEnumerable<Assembly> assemblies)
    {
        var attributeAssembly = typeof(AccessAttribute).Assembly;
        var attributeAssemblyName = attributeAssembly.GetName();
        var authorizeAssemblyName = typeof(AuthorizeAttribute).Assembly.GetName();
        var entityAssemblyName = typeof(IEntity<>).Assembly.GetName();
        foreach (var assembly in assemblies)
        {
            // Only these assemblies can declare Access, or an Entity carrying an ASP.NET [Authorize]. Do not load
            // unrelated metadata.
            if (assembly != attributeAssembly)
            {
                AssemblyName[]? references = null;
                try
                {
                    references = assembly.GetReferencedAssemblies();
                }
                catch (PlatformNotSupportedException)
                {
                    // NativeAOT does not preserve assembly reference tables; fall through to scan rooted types.
                }

                if (references is not null)
                {
                    bool References(AssemblyName name) => references.Any(r => AssemblyName.ReferenceMatchesDefinition(r, name));
                    if (!References(attributeAssemblyName) && !(References(authorizeAssemblyName) && References(entityAssemblyName)))
                        continue;
                }
            }

            Type?[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types;
            }
            catch
            {
                continue;
            }

            foreach (var type in types)
                if (type is not null) yield return type;
        }
    }

    private static IEnumerable<MemberInfo> DiscoverAccessDeclarations(IEnumerable<Type> types)
    {
        foreach (var type in types)
        {
            if (type.GetCustomAttribute<AccessAttribute>(inherit: false) is not null
                || type.IsDefined(typeof(CommandAttribute), inherit: false)
                || DeclaresEntityFloor(type))
                yield return type;
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                if (property.GetCustomAttribute<AccessAttribute>(inherit: false) is not null)
                    yield return property;
            foreach (var verb in type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                if (verb.IsDefined(typeof(AccessAttribute), false))
                    yield return verb;
        }
    }

    // An Entity carrying the floor sugar the gate lowers. Controllers carry [Authorize] too; ASP.NET enforces theirs.
    private static bool DeclaresEntityFloor(Type type)
        => (type.IsDefined(typeof(AuthorizeAttribute), inherit: false)
            || type.IsDefined(typeof(RequireScopeAttribute), inherit: false))
           && type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEntity<>));
}
