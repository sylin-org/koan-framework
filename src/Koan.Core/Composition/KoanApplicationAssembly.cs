using System.Reflection;
using Koan.Core.Semantics;
using Microsoft.Extensions.Hosting;

namespace Koan.Core.Composition;

/// <summary>
/// ARCH-0155 — tells the application from a module by composition. The application is the entry assembly, as the lock builder
/// defines it; a module is an assembly that contributes an active <see cref="KoanModule"/> and is not the application. Neither is read from an
/// identity stamp, which every project that references Koan carries.
/// </summary>
public static class KoanApplicationAssembly
{
    /// <summary>The assembly of the application this host serves: the one its <see cref="IHostEnvironment.ApplicationName"/> names, else the entry assembly.</summary>
    public static Assembly? Of(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var applicationName = (services.GetService(typeof(IHostEnvironment)) as IHostEnvironment)?.ApplicationName;
        if (!string.IsNullOrWhiteSpace(applicationName))
        {
            var named = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(assembly => string.Equals(assembly.GetName().Name, applicationName, StringComparison.Ordinal));
            if (named is not null) return named;
        }

        return Assembly.GetEntryAssembly();
    }

    /// <summary>Whether <paramref name="assembly"/> is a module of this host: it contributes an active <see cref="KoanModule"/>, and it is not the application.</summary>
    public static bool IsModule(IServiceProvider services, Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(assembly);
        if (assembly == Of(services)) return false;
        return services.GetService(typeof(SemanticHostConstitution)) is SemanticHostConstitution constitution
               && constitution.ActiveDescriptors.Any(descriptor =>
                   descriptor.ImplementationType.Assembly == assembly && typeof(KoanModule).IsAssignableFrom(descriptor.ImplementationType));
    }
}
