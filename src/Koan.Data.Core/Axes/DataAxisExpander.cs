using System;
using System.Collections.Generic;
using System.Linq;
using Koan.Core.Hosting.Registry;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Pipeline;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core.Axes;

/// <summary>
/// The boot-time engine that turns discovered <see cref="IDataAxis"/> authoring (ARCH-0101 §7) into the exact raw
/// Phase A/B/C seam registrations — so a <c>[DataAxis]</c> and the equivalent hand-written registration produce
/// byte-identical behavior. Invoked once from <c>RegisterKoanDataCoreServices</c> (before the IDataService add, after
/// the built-in equality contributor); discovery is already populated by then (the manifest loader
/// runs in the assembly-closure walk, before the initializer/Register loop).
///
/// <para>The host-owned registry facades (<see cref="ManagedFieldRegistry"/>,
/// <see cref="OperationOverrideRegistry"/>) dedup by key, so re-entrant / cross-host expansion is idempotent. The
/// DI-enumerable read-filter seams are per-ServiceCollection — the expander runs once per collection (the IDataService
/// guard), so NO static guard is needed for them.</para>
///
/// <para><b>Fail-loud collision detection (ARCH-0101 §8).</b> The within-batch checks name two colliding axes; a
/// <b>cross-source</b> field collision — a <c>[DataAxis]</c> reusing a managed-field name a hand-written module
/// (e.g. <c>Koan.Data.SoftDelete</c>'s <c>__deleted</c>) already registered
/// — would otherwise be silently first-wins-dropped by the registry's idempotent dedup (a nondeterministic, boot-order
/// dependent half-axis / isolation hole). The expander owns a per-host field ledger so it can
/// tell <i>its own re-entrant re-expansion</i> from a genuine cross-source clash, and throws
/// loudly on the latter. The override plane rides the field (its <c>OnDelete</c> name must equal a declared
/// <c>.Field</c>), so it is covered.</para>
/// </summary>
public static class DataAxisExpander
{
    /// <summary>
    /// Discover every <see cref="IDataAxis"/> implementor this host activated and expand it. The production entry point.
    /// An axis declared in an assembly whose module the host left inactive (unreferenced or side-loaded) does not apply
    /// (ARCH-0138).
    /// </summary>
    public static void ExpandDiscovered(IServiceCollection services)
        => Expand(KoanRegistry.GetDiscoveredImplementors(typeof(IDataAxis), services), services);

    /// <summary>
    /// Instantiate each axis type, declare it, and expand. Skips a type that is abstract or has no public parameterless
    /// constructor (it cannot be an axis — a generic/DI-constructed type or a test double); a well-formed axis always
    /// has one. Exposed (independent of discovery) so the skip guard is directly testable.
    /// </summary>
    public static void Expand(IEnumerable<Type> axisTypes, IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(axisTypes);
        ArgumentNullException.ThrowIfNull(services);
        var builders = new List<Axis>();
        foreach (var type in axisTypes)
        {
            if (type is null || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null) continue;
            var axis = (IDataAxis)Activator.CreateInstance(type)!;
            var builder = new Axis();
            axis.Declare(builder);
            builders.Add(builder);
        }
        ExpandAxes(builders, services);
    }

    /// <summary>
    /// The testable core: validate, batch-collision-check, and register a set of declared <see cref="Axis"/> builders
    /// (independent of discovery). Two passes so a malformed or colliding axis fails loud <b>before</b> any registry
    /// write (never a half-applied batch).
    /// </summary>
    public static void ExpandAxes(IReadOnlyList<Axis> axes, IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(axes);
        ArgumentNullException.ThrowIfNull(services);
        if (axes.Count == 0) return;   // off = structurally absent
        using var composition = Koan.Core.Composition.KoanCompositionScope.Enter(services);

        // Pass 1 — validate each axis, then detect WITHIN-BATCH collisions and NAME the offending axes (the host
        // catalogs silently dedup by key, which is correct for re-entrant Reference=Intent but the WRONG diagnostic
        // for two DISTINCT axes claiming the same key — surface it loudly here instead). Cross-SOURCE collisions (vs a
        // hand-written registrar already in the host catalogs) are caught in Pass 2 via the field-ownership ledger.
        var seenIds = new Dictionary<string, int>(StringComparer.Ordinal);          // axis id → index
        var seenFields = new Dictionary<string, string>(StringComparer.Ordinal);    // managed field name → axis id
        for (var i = 0; i < axes.Count; i++)
        {
            var axis = axes[i];
            axis.Validate();
            var id = axis.Id!;

            if (!seenIds.TryAdd(id, i))
                throw new InvalidOperationException(
                    $"Two data axes share the logical id '{id}'. Each [DataAxis] must be .Named(...) uniquely.");

            if (axis.FieldName is { } field && seenFields.TryGetValue(field, out var owner))
                throw new InvalidOperationException(
                    $"Data axes '{owner}' and '{id}' both declare the managed field '{field}'. A managed field name must be unique across axes.");
            if (axis.FieldName is { } f2)
                seenFields[f2] = id;
        }

        // Pass 2 — register the planes. Order within an axis is moot (the registries fold deterministically).
        foreach (var axis in axes)
            Register(axis, services);
    }

    private static void Register(Axis axis, IServiceCollection services)
    {
        var id = axis.Id!;
        var appliesTo = axis.AppliesToPredicate;

        if (axis.FieldName is { } fieldName)
        {
            // Fail loud on a CROSS-SOURCE field clash (a reserved name a hand-written module already owns) before
            // the registry silently first-wins-drops it (ARCH-0101 §8). Re-entrant self (same axis, another host)
            // is recognized via the ledger and proceeds idempotently.
            ClaimField(fieldName, id, services);

            // The field is operation-sourced: only the axis's OnDelete sets it (Validate holds that). RowScoped
            // fail-closed and indexed.
            ManagedFieldRegistry.Register(new ManagedFieldDescriptor(
                StorageName: fieldName,
                ClrType: axis.FieldClrType ?? typeof(string),
                AppliesTo: appliesTo,
                RequiredIsolation: DataIsolationRequirement.RowScoped,
                Indexed: true,
                Priority: 0));
        }

        if (axis.ReadPredicate is { } predicate)
        {
            // Plain Add (NOT TryAddEnumerable): every axis's contributor is the SAME CLR type, so TryAddEnumerable
            // (dedup-by-impl-type) would collapse them into one — a silent read-scope hole. Hard-bound to RowScoped
            // (a hidden-row predicate without isolation is a leak) + cache-excluded (DATA-0106 §5).
            services.Add(ServiceDescriptor.Singleton<IReadFilterContributor>(
                new DelegatingReadFilterContributor(id, appliesTo, predicate, DataIsolationRequirement.RowScoped)));
        }

        if (axis.OnDeleteValue is { } od)
            OperationOverrideRegistry.Register(new OperationOverrideDescriptor(od.Field, od.OnDeleteValue, appliesTo));
    }

    // Claim a managed-field name for an axis. Throws on a cross-source clash: the name is already in ManagedFieldRegistry
    // but this expander never claimed it for THIS axis ⇒ a hand-written module (or, defensively, a different axis across
    // hosts) owns it. A re-entrant claim by the same axis is a no-op.
    private static void ClaimField(string fieldName, string axisId, IServiceCollection services)
    {
        var ledger = services.Where(static descriptor => descriptor.ServiceType == typeof(DataAxisOwnershipCatalog))
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<DataAxisOwnershipCatalog>().LastOrDefault();
        if (ledger is null)
        {
            ledger = new DataAxisOwnershipCatalog();
            services.AddSingleton(ledger);
        }
        ledger.Claim(fieldName, axisId, services);
    }

    /// <summary>Test-support: clear the cross-host field-ownership ledger (pair with the registries' Reset so a unit
    /// spec sees a clean slate). Production never calls this.</summary>
    public static void ResetForTesting()
    {
        if (!Koan.Core.Composition.KoanCompositionScope.TryGetServices(out var services)) return;
        services.Where(static descriptor => descriptor.ServiceType == typeof(DataAxisOwnershipCatalog))
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<DataAxisOwnershipCatalog>().LastOrDefault()?.Reset();
    }

    private sealed class DataAxisOwnershipCatalog
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, string> _fieldOwners = new(StringComparer.Ordinal);

        public void Claim(string fieldName, string axisId, IServiceCollection services)
        {
            lock (_gate)
            {
                if (_fieldOwners.TryGetValue(fieldName, out var owner))
                {
                    if (!string.Equals(owner, axisId, StringComparison.Ordinal))
                        throw new InvalidOperationException(
                            $"Data axis '{axisId}' declares the managed field '{fieldName}', already claimed by axis '{owner}'. " +
                            "A managed field name must be owned by exactly one axis.");
                    return;
                }
                if (ManagedFieldRegistry.AllIn(services).Any(descriptor =>
                        string.Equals(descriptor.StorageName, fieldName, StringComparison.Ordinal)))
                    throw new InvalidOperationException(
                        $"Data axis '{axisId}' declares the managed field '{fieldName}', already registered by another source. " +
                        "Choose a distinct field name; a managed field has one owner per host.");
                _fieldOwners[fieldName] = axisId;
            }
        }

        public void Reset()
        {
            lock (_gate) _fieldOwners.Clear();
        }
    }
}
