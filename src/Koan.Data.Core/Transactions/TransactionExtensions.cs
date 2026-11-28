using Koan.Core.Context;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core.Transactions;

/// <summary>
/// Helpers for scheduling context-preserving work after a transaction coordinator commits.
/// </summary>
public static class TransactionExtensions
{
    /// <summary>
    /// Registers <paramref name="work"/> to run after <paramref name="scope"/> commits, capturing the current
    /// <see cref="KoanContextCarrierRegistry"/> context and <see cref="EntityContext.Current"/> (outside the
    /// transaction) and restoring them when <paramref name="work"/> executes.
    /// </summary>
    public static void AfterCommitWithContext(this ITransactionCoordinator scope, Func<CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(work);

        var registry = AppHost.Current?.GetService<KoanContextCarrierRegistry>();
        var capturedCarriers = registry?.Capture();
        var capturedEntityContext = EntityContext.Current is { } current
            ? current with { Transaction = null, TransactionCoordinator = null }
            : null;

        scope.AfterCommit(async ct =>
        {
            var carrierScope = registry?.Restore(capturedCarriers, ContextIngressTrust.HostTrusted);
            try
            {
                using var entityScope = capturedEntityContext is not null
                    ? KoanContext.Push(capturedEntityContext)
                    : null;
                await work(ct).ConfigureAwait(false);
            }
            finally
            {
                carrierScope?.Dispose();
            }
        });
    }
}
