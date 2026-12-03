using Koan.Data.Core.Naming;
using Koan.Data.Core.Routing;

namespace Koan.Data.Abstractions.Naming;

/// <summary>The issued container name's text, for stores not yet rebuilt on <see cref="ContainerName"/>.</summary>
public static class NamingProviderExtensions
{
    extension(INamingProvider provider)
    {
        /// <summary>
        /// The container name for <paramref name="entityType"/>, optionally scoped by <paramref name="partition"/>: the
        /// storage variant's name on the Entity's source binding (the operation in flight's, else the one the ambient
        /// context routes to), issued once per variant. A type no binding serves for this store is issued its name by
        /// <see cref="StorageNameGenerator.Issue"/>.
        /// </summary>
        public string ResolveStorage(Type entityType, string? partition, IServiceProvider services)
            => SourceBindings.Find(entityType, provider.Provider, services) is { } binding
                ? binding.Variant(partition).Container.Value
                : StorageNameGenerator.Issue(
                    provider.Provider,
                    entityType,
                    partition,
                    () => provider.GetNamingCapability(services),
                    services,
                    names: provider.Names).Value;
    }
}
