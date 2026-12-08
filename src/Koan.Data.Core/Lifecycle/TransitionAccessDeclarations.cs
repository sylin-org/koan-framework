using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Core.Lifecycle;

/// <summary>
/// The one owner of transition <c>[Access]</c> declaration checks. A host validates its own declarations with its own
/// <see cref="IEntityTransitionAccessEvaluator"/>; a host without one gates nothing and says so once.
/// </summary>
internal static class TransitionAccessDeclarations
{
    /// <summary>
    /// Validates every transition that declares access in <paramref name="catalogs"/> with the evaluator
    /// <paramref name="services"/> holds. A malformed declaration refuses; every malformed one is named at once.
    /// </summary>
    public static void Validate(IEnumerable<IEntityStateMachineCatalog> catalogs, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(catalogs);
        ArgumentNullException.ThrowIfNull(services);

        var evaluator = services.GetService<IEntityTransitionAccessEvaluator>();
        List<Exception>? failures = null;
        string? ungated = null;
        foreach (var catalog in catalogs)
        foreach (var machine in catalog.StateMachines)
        foreach (var transition in machine.Transitions)
        {
            if (transition.Access is null) continue;
            if (evaluator is null)
            {
                ungated ??= $"{catalog.EntityType.Name}.{transition.Verb}";
                continue;
            }

            try
            {
                evaluator.ValidateDeclaration(catalog.EntityType, transition.Verb, transition.Access);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                (failures ??= []).Add(failure);
            }
        }

        if (failures is { Count: 1 }) ExceptionDispatchInfo.Throw(failures[0]);
        if (failures is { Count: > 1 })
            throw new AggregateException(
                $"{failures.Count} transitions declare malformed access: " +
                string.Join(" ", failures.Select(static failure => failure.Message)),
                failures);

        if (ungated is not null) services.GetService<TransitionAccessNotice>()?.Ungated(services, ungated);
    }

    /// <summary>Validates one catalog, as <see cref="Validate(IEnumerable{IEntityStateMachineCatalog}, IServiceProvider)"/>.</summary>
    public static void Validate(IEntityStateMachineCatalog catalog, IServiceProvider services)
        => Validate([catalog], services);
}

/// <summary>
/// The host's notice that a transition declares access while the host has no access evaluator (O14): warned once per
/// host, then the transition proceeds ungated, as a missing capability does unless a declaration marks it Required.
/// </summary>
internal sealed class TransitionAccessNotice
{
    private int _warned;

    /// <summary>True once this host has warned.</summary>
    public bool Warned => Volatile.Read(ref _warned) != 0;

    public void Ungated(IServiceProvider services, string transition)
    {
        if (Interlocked.Exchange(ref _warned, 1) != 0) return;
        services.GetService<ILoggerFactory>()?.CreateLogger("Koan.Data.Lifecycle").LogWarning(
            "Transition {Transition} declares access, and this host has no transition access evaluator, so a transition " +
            "run with a user is not gated. Reference Koan.Web, or register an IEntityTransitionAccessEvaluator, to enforce it.",
            transition);
    }
}
