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
        /// context routes to), issued once per variant. A type no binding serves for this store is composed its name
        /// now, unmemoized, by <see cref="StorageNameGenerator.Compose(Type, string?, StorageNamingCapability, NameGrammar?, string?, IServiceProvider?)"/>.
        /// </summary>
        public string ResolveStorage(Type entityType, string? partition, IServiceProvider services)
            => SourceBindings.Find(entityType, provider.Provider, services) is { } variants
                ? variants.Variant(partition).Container.Value
                : StorageNameGenerator.Compose(
                    entityType,
                    partition,
                    provider.GetNamingCapability(services),
                    provider.Names,
                    services: services).Value;
    }
}
