using Koan.Core.Hosting.App;
using Koan.Core.Semantics;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Core.Composition;

/// <summary>
/// Identifies the exact application composition currently being declared.
/// </summary>
/// <remarks>
/// <para>
/// Koan's terse static capability facets need an owner while the host is still being composed.
/// This flow-local scope supplies that owner without retaining a process-global service collection.
/// Registrations therefore belong to the host being built and cannot leak into a later host.
/// </para>
/// <para>
/// Application code normally enters this scope through <c>AddKoan(() =&gt; ...)</c>. Framework
/// modules enter it automatically while their registration methods run.
/// </para>
/// </remarks>
public static class KoanCompositionScope
{
    private static readonly AsyncLocal<IServiceCollection?> Current = new();

    /// <summary>
    /// Gets the service collection that owns the current declaration.
    /// </summary>
    /// <exception cref="InvalidOperationException">No Koan composition is active.</exception>
    public static IServiceCollection RequireServices(string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        return Current.Value ?? throw new InvalidOperationException(
            $"{operation} must be declared while Koan is composing the application. " +
            "Place the declaration inside builder.Services.AddKoan(() => { ... }) or a Koan module registration method.");
    }

    /// <summary>Returns the exact service collection currently being composed, when one exists.</summary>
    public static bool TryGetServices(out IServiceCollection services)
    {
        services = Current.Value!;
        return services is not null;
    }

    /// <summary>
    /// Declares into the composed catalog <typeparamref name="T"/> of the host being composed: the catalog the
    /// current composition already holds, or the one <paramref name="create"/> makes, registered once as an instance
    /// singleton so the built host resolves the same object.
    /// </summary>
    /// <remarks>
    /// A declaration belongs to the host being composed: inside <c>AddKoan(() =&gt; ...)</c>, an
    /// <see cref="IConfiguredEntity.Configure"/> method or a Koan module registration method. Once that composition is
    /// complete (the outermost <c>AddKoan</c> returned) the catalog belongs to a built host and a declaration throws,
    /// even inside an explicitly re-entered scope. There is no process fallback catalog and nothing to reset.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// No Koan composition is active, or the active composition is already complete. The message names
    /// <paramref name="operation"/>.
    /// </exception>
    public static T Declare<T>(string operation, Func<T> create) where T : class
    {
        ArgumentNullException.ThrowIfNull(create);
        var services = RequireServices(operation);
        return SemanticCompositionSession.GetOrCreate(services).FindOrAddCatalog(services, create, operation);
    }

    /// <summary>
    /// Declares into the composed catalog <typeparamref name="T"/> exactly as <see cref="Declare{T}(string, Func{T})"/>
    /// does, and when this declaration creates the catalog also registers the same instance under each of
    /// <paramref name="aliases"/>, so a host resolving one of the catalog's interfaces reaches the very object declared into.
    /// </summary>
    /// <exception cref="ArgumentException">An alias is not implemented by the created catalog.</exception>
    public static T Declare<T>(string operation, Func<T> create, params Type[] aliases) where T : class
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(aliases);
        var services = RequireServices(operation);
        return SemanticCompositionSession.GetOrCreate(services).FindOrAddCatalog(services, create, operation, aliases);
    }

    /// <summary>
    /// Attaches the composed catalog <typeparamref name="T"/> to <paramref name="services"/>: finds the one it holds
    /// or adds the one <paramref name="create"/> makes. Module registration uses it so constructor-injected readers
    /// always resolve a catalog, declared into or not. Idempotent per collection; no open composition is required.
    /// </summary>
    public static T Attach<T>(IServiceCollection services, Func<T> create) where T : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(create);
        return SemanticCompositionSession.GetOrCreate(services).FindOrAddCatalog(services, create, operation: null);
    }

    /// <summary>
    /// The composed catalog <typeparamref name="T"/> for the calling flow: the open composition's when one is open
    /// (it may not hold one yet), otherwise the bound host's, otherwise <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// While a composition is open the bound host is never consulted, so a host composing inside another host's flow
    /// reads only its own declarations. A disposed host reads as no host.
    /// </remarks>
    public static T? Find<T>() where T : class
    {
        if (TryGetServices(out var services)) return Find<T>(services);

        var host = AppHost.Current;
        if (host is null) return null;
        try
        {
            return host.GetService(typeof(T)) as T;
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>The composed catalog <typeparamref name="T"/> that <paramref name="services"/> holds, without adding one.</summary>
    public static T? Find<T>(IServiceCollection services) where T : class
    {
        ArgumentNullException.ThrowIfNull(services);
        var session = SemanticCompositionSession.Find(services);
        return session is not null
            ? session.FindCatalog<T>(services)
            : SemanticCompositionSession.ScanCatalog<T>(services);
    }

    /// <summary>
    /// Enters an explicit composition owner. Framework expanders use this when they receive a service collection
    /// directly; ordinary applications enter through <c>AddKoan</c>.
    /// </summary>
    public static IDisposable Enter(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var previous = Current.Value;
        Current.Value = services;
        return new Pop(previous);
    }

    private sealed class Pop(IServiceCollection? previous) : IDisposable
    {
        private IServiceCollection? _previous = previous;
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Current.Value = Interlocked.Exchange(ref _previous, null);
        }
    }
}
