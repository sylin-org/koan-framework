using Koan.Data.Core.Naming;

namespace Koan.Data.Abstractions.Naming;

/// <summary>The issued container name's text, for stores not yet rebuilt on <see cref="ContainerName"/>.</summary>
public static class NamingProviderExtensions
{
    extension(INamingProvider provider)
    {
        /// <summary>
        /// The container name for <paramref name="entityType"/>, optionally scoped by <paramref name="partition"/>,
        /// issued by <see cref="StorageNameGenerator"/> under the store's announced naming capability.
        /// </summary>
        public string ResolveStorage(Type entityType, string? partition, IServiceProvider services)
            => StorageNameGenerator.Issue(
                provider.Provider,
                entityType,
                partition,
                () => provider.GetNamingCapability(services),
                services).Value;
    }
}
