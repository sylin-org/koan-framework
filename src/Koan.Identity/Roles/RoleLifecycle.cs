using System.Diagnostics.CodeAnalysis;
using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Identity.Roles;

public enum RoleChangePhase { Before, After }
public sealed record RoleChangeDecision(bool Allowed, string Code, string Message)
{
    public static RoleChangeDecision Continue() => new(true, "role.change.allowed", "The role change may continue.");
    public static RoleChangeDecision Veto(string code, string message) => new(false, code, message);
}

public sealed record RoleChangeContext(Role Previous, Role Current, string? Subject, string? Actor,
    RoleChangePhase Phase, CancellationToken CancellationToken);

/// <summary>
/// An overwrite change. <see cref="Previous"/> is null when the overwrite is new; on a removal both name the row
/// being removed.
/// </summary>
public sealed record OverwriteChangeContext(PermissionOverwrite? Previous, PermissionOverwrite Current, string? Actor,
    RoleChangePhase Phase, CancellationToken CancellationToken);

public sealed class RolePostEventException(string message, Exception innerException) : Exception(message, innerException);

public sealed class RoleLifecycleBuilder
{
    public RoleLifecycleBuilder MemberAdding(Func<RoleChangeContext, ValueTask<RoleChangeDecision>> h) => Add(RoleEventKind.MemberAdding, h);
    public RoleLifecycleBuilder MemberAdded(Func<RoleChangeContext, ValueTask> h) => Add(RoleEventKind.MemberAdded, h);
    public RoleLifecycleBuilder MemberRemoving(Func<RoleChangeContext, ValueTask<RoleChangeDecision>> h) => Add(RoleEventKind.MemberRemoving, h);
    public RoleLifecycleBuilder MemberRemoved(Func<RoleChangeContext, ValueTask> h) => Add(RoleEventKind.MemberRemoved, h);
    public RoleLifecycleBuilder PermissionsChanging(Func<RoleChangeContext, ValueTask<RoleChangeDecision>> h) => Add(RoleEventKind.PermissionsChanging, h);
    public RoleLifecycleBuilder PermissionsChanged(Func<RoleChangeContext, ValueTask> h) => Add(RoleEventKind.PermissionsChanged, h);
    public RoleLifecycleBuilder RoleChanging(Func<RoleChangeContext, ValueTask<RoleChangeDecision>> h) => Add(RoleEventKind.RoleChanging, h);
    public RoleLifecycleBuilder RoleChanged(Func<RoleChangeContext, ValueTask> h) => Add(RoleEventKind.RoleChanged, h);
    public RoleLifecycleBuilder RoleDeleting(Func<RoleChangeContext, ValueTask<RoleChangeDecision>> h) => Add(RoleEventKind.RoleDeleting, h);
    public RoleLifecycleBuilder RoleDeleted(Func<RoleChangeContext, ValueTask> h) => Add(RoleEventKind.RoleDeleted, h);
    public RoleLifecycleBuilder OverwriteChanging(Func<OverwriteChangeContext, ValueTask<RoleChangeDecision>> h) => Add(RoleEventKind.OverwriteChanging, h);
    public RoleLifecycleBuilder OverwriteChanged(Func<OverwriteChangeContext, ValueTask> h) => Add(RoleEventKind.OverwriteChanged, h);
    public RoleLifecycleBuilder OverwriteRemoving(Func<OverwriteChangeContext, ValueTask<RoleChangeDecision>> h) => Add(RoleEventKind.OverwriteRemoving, h);
    public RoleLifecycleBuilder OverwriteRemoved(Func<OverwriteChangeContext, ValueTask> h) => Add(RoleEventKind.OverwriteRemoved, h);
    public RoleLifecycleBuilder Reset() { RoleEventRegistry.Reset(); return this; }
    private static RoleLifecycleBuilder Add(RoleEventKind kind, Delegate handler) { ArgumentNullException.ThrowIfNull(handler); RoleEventRegistry.Add(kind, handler); return new(); }
}

internal enum RoleEventKind
{
    MemberAdding, MemberAdded, MemberRemoving, MemberRemoved, PermissionsChanging, PermissionsChanged, RoleChanging, RoleChanged,
    RoleDeleting, RoleDeleted, OverwriteChanging, OverwriteChanged, OverwriteRemoving, OverwriteRemoved,
}

public sealed class RoleEventCatalog
{
    private readonly object _gate = new();
    private readonly Dictionary<RoleEventKind, Delegate[]> _handlers = [];
    private readonly AsyncLocal<bool> _dispatching = new();

    internal RoleEventCatalog() { }

    internal void Add(RoleEventKind kind, Delegate handler)
    {
        lock (_gate) _handlers[kind] = _handlers.TryGetValue(kind, out var h) ? [.. h, handler] : [handler];
    }

    public void Reset()
    {
        lock (_gate) _handlers.Clear();
    }

    internal void DemandMutationAllowed()
    {
        if (_dispatching.Value) throw new InvalidOperationException("Recursive role mutation from a role lifecycle handler is not supported.");
    }

    internal async ValueTask Before<TContext>(RoleEventKind kind, TContext context)
    {
        DemandMutationAllowed();
        var handlers = Snapshot(kind);
        _dispatching.Value = true;
        try
        {
            foreach (var h in handlers.Cast<Func<TContext, ValueTask<RoleChangeDecision>>>())
            {
                var d = await h(context);
                if (!d.Allowed) throw new UnauthorizedAccessException($"{d.Code}: {d.Message}");
            }
        }
        finally
        {
            _dispatching.Value = false;
        }
    }

    internal async ValueTask After<TContext>(RoleEventKind kind, TContext context)
    {
        DemandMutationAllowed();
        var handlers = Snapshot(kind);
        _dispatching.Value = true;
        try
        {
            foreach (var h in handlers.Cast<Func<TContext, ValueTask>>()) await h(context);
        }
        catch (Exception e)
        {
            throw new RolePostEventException("The role change committed and the compiled state it affects was invalidated, but a post-change handler failed.", e);
        }
        finally
        {
            _dispatching.Value = false;
        }
    }

    private Delegate[] Snapshot(RoleEventKind kind)
    {
        lock (_gate) return _handlers.TryGetValue(kind, out var h) ? h : [];
    }

    internal static RoleEventCatalog CreateSeededFrom(RoleEventCatalog source)
    {
        var catalog = new RoleEventCatalog();
        lock (source._gate)
        {
            foreach (var entry in source._handlers)
            {
                if (entry.Value.Length > 0)
                {
                    catalog._handlers[entry.Key] = [.. entry.Value];
                }
            }
        }
        return catalog;
    }
}

internal static class RoleEventRegistry
{
    private static readonly RoleEventCatalog FallbackCatalog = new();

    public static void EnsureAttached(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = Attach(services);
    }

    public static RoleEventCatalog Current()
    {
        if (KoanCompositionScope.TryGetServices(out var services))
            return Attach(services);
        if (TryGetService(AppHost.Current, out var hostCatalog))
            return hostCatalog;
        return FallbackCatalog;
    }

    public static void Add(RoleEventKind kind, Delegate handler) => Current().Add(kind, handler);
    public static void Reset() => Current().Reset();

    private static RoleEventCatalog Attach(IServiceCollection services)
    {
        var catalog = FindAttached(services);
        if (catalog is not null) return catalog;
        catalog = RoleEventCatalog.CreateSeededFrom(FallbackCatalog);
        services.AddSingleton(catalog);
        return catalog;
    }

    private static RoleEventCatalog? FindAttached(IServiceCollection services)
        => services.Where(static descriptor => descriptor.ServiceType == typeof(RoleEventCatalog))
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<RoleEventCatalog>()
            .LastOrDefault();

    private static bool TryGetService(IServiceProvider? services, [NotNullWhen(true)] out RoleEventCatalog? catalog)
    {
        catalog = null;
        if (services is null) return false;
        try
        {
            catalog = services.GetService(typeof(RoleEventCatalog)) as RoleEventCatalog;
            return catalog is not null;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }
}
