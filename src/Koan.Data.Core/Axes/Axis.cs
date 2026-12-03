using System;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Pipeline;

namespace Koan.Data.Core.Axes;

/// <summary>
/// The fluent <b>data-axis builder</b> (ARCH-0101 §7) an <see cref="IDataAxis.Declare"/> populates. Purely
/// <b>accumulative</b>: each verb records intent; validation (<see cref="Validate"/>) and seam registration happen
/// afterwards in <c>DataAxisExpander</c>, so verb order never changes the result (<c>.Reads().Field()</c> ≡
/// <c>.Field().Reads()</c>).
///
/// <para>An axis declares no ambient value: a value read from the ambient is a scope dimension, of the grade that says
/// how it isolates (Logical, Container, Physical; data 3). An axis declares what an operation owns:</para>
/// <list type="bullet">
/// <item><see cref="Field"/> ⇒ an operation-sourced <c>ManagedFieldDescriptor</c> (serialized, indexed), set only by
/// the axis's <see cref="OnDelete"/>.</item>
/// <item><see cref="Reads"/> ⇒ an <c>IReadFilterContributor</c> (RowScoped, excluded from cache) reading its
/// <see cref="ReadScopeInput"/>.</item>
/// <item><see cref="OnDelete"/> ⇒ an <c>OperationOverrideDescriptor</c>.</item>
/// </list>
/// </summary>
public sealed class Axis
{
    /// <summary>The logical axis id (e.g. <c>"soft-delete"</c>) — dedup key and boot-report / <c>.Explain</c> label.
    /// Set by <see cref="Named"/>.</summary>
    internal string? Id { get; private set; }

    /// <summary>The per-entity activation predicate (ARCH-0101 §5). Defaults to "all types" until <see cref="AppliesTo"/>.</summary>
    internal Func<Type, bool> AppliesToPredicate { get; private set; } = static _ => true;

    /// <summary>The operation-sourced managed field's storage name (e.g. <c>"__deleted"</c>), or <c>null</c>.</summary>
    internal string? FieldName { get; private set; }

    /// <summary>The managed field's CLR type (defaults to <see cref="string"/> when <see cref="Field"/> omits it).</summary>
    internal Type? FieldClrType { get; private set; }

    /// <summary>The read predicate over the operation's read-scope input, or <c>null</c>. Set by <see cref="Reads"/>.</summary>
    internal Func<ReadScopeInput, Filter?>? ReadPredicate { get; private set; }

    /// <summary>The operation-semantics override, or <c>null</c>. Set by <see cref="OnDelete"/>.</summary>
    internal LogicalDelete? OnDeleteValue { get; private set; }

    /// <summary>Set the logical axis id (required). The dedup key + boot-report label.</summary>
    /// <exception cref="ArgumentException">The id is null, empty, or whitespace.</exception>
    public Axis Named(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("A data axis must be .Named(...) with a non-empty logical id.", nameof(id));
        Id = id;
        return this;
    }

    /// <summary>Set the per-entity activation predicate (ARCH-0101 §5) — broad (<c>t =&gt; !IsHostScoped(t)</c>) or
    /// attribute-gated (<c>t =&gt; t has [SoftDelete]</c>). A stable type→bool decision; it is memoized per type.</summary>
    /// <exception cref="ArgumentNullException">The predicate is null.</exception>
    public Axis AppliesTo(Func<Type, bool> predicate)
    {
        AppliesToPredicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        return this;
    }

    /// <summary>
    /// Declare the invisible managed field this axis's operation sets (soft delete's <c>__deleted</c>, set by its
    /// <see cref="OnDelete"/>): serialized with the record and indexed, never read from the ambient.
    /// </summary>
    /// <param name="storageName">The persisted key — must be camel-case-stable (lead with <c>'_'</c> or be all-lowercase);
    /// validated at registration by <c>ManagedFieldRegistry</c>.</param>
    /// <param name="clrType">The field CLR type; defaults to <see cref="string"/>.</param>
    /// <exception cref="ArgumentException">The storage name is null/empty.</exception>
    public Axis Field(string storageName, Type? clrType = null)
    {
        if (string.IsNullOrWhiteSpace(storageName))
            throw new ArgumentException("A data axis .Field(...) requires a non-empty storage name.", nameof(storageName));
        FieldName = storageName;
        FieldClrType = clrType;
        return this;
    }

    /// <summary>
    /// Supply a read-visibility predicate (DATA-0106) — the soft-delete / moderation shape (hide-deleted,
    /// <c>visibility IN viewer.clearances</c>). It reads only its <see cref="ReadScopeInput"/> (the context frame
    /// captured at the operation's entry, the clock, the bound scope values); the type-applicability check is added by
    /// the framework. It hard-binds the axis to RowScoped + cache-exclusion (a hidden-row predicate without isolation is
    /// a leak — there is no opt-out).
    /// </summary>
    /// <exception cref="ArgumentNullException">The predicate is null.</exception>
    public Axis Reads(Func<ReadScopeInput, Filter?> predicate)
    {
        ReadPredicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
        return this;
    }

    /// <summary>Declare an operation-semantics override (ARCH-0101 §4) — e.g. <c>OnDelete(Logical.SetTrue("__deleted"))</c>.
    /// The field MUST be the <see cref="Field"/> the same axis declares (enforced by <see cref="Validate"/>).</summary>
    public Axis OnDelete(LogicalDelete op)
    {
        OnDeleteValue = op;
        return this;
    }

    /// <summary>
    /// Validate the accumulated declaration (ARCH-0101 §8 — fail loud at boot, never ship a half-axis). Run by the
    /// expander before any registry write. Enforces a logical id, at least one plane, and that a field and its
    /// <c>OnDelete</c> come together: the field is set only by that operation, and the operation stamps that field with
    /// a value of its type.
    /// </summary>
    /// <exception cref="InvalidOperationException">The declaration is malformed.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id))
            throw new InvalidOperationException("A data axis must be .Named(...) with a non-empty logical id.");

        var hasPlane = FieldName is not null || ReadPredicate is not null || OnDeleteValue is not null;
        if (!hasPlane)
            throw new InvalidOperationException(
                $"Data axis '{Id}' declares no plane — call at least one of .Field / .Reads / .OnDelete.");

        if (FieldName is not null && OnDeleteValue is null)
            throw new InvalidOperationException(
                $"Data axis '{Id}' declares .Field(\"{FieldName}\") but no .OnDelete that sets it. An axis field is set by " +
                "its operation; a value read from the ambient is a scope dimension (Logical, Container or Physical).");

        if (OnDeleteValue is { } od)
        {
            if (!string.Equals(od.Field, FieldName, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Data axis '{Id}' declares .OnDelete(\"{od.Field}\") but no matching .Field(\"{od.Field}\"). " +
                    "An operation override stamps a managed field; declare .Field(<name>) for the same name.");
            // The override value is written into the managed field, so it must match the field's CLR type — else a
            // mistyped value (e.g. a string into a bool __deleted) is silently serialized AND the hide-deleted predicate
            // never matches it, leaving the "deleted" row visible. Fail loud at boot (ARCH-0101 §8).
            var fieldType = FieldClrType ?? typeof(string);
            if (od.OnDeleteValue is not null && !fieldType.IsInstanceOfType(od.OnDeleteValue))
                throw new InvalidOperationException(
                    $"Data axis '{Id}' .OnDelete sets '{od.Field}' to a {od.OnDeleteValue.GetType().Name} value, but the " +
                    $"field is declared {fieldType.Name}. The override value must be assignable to the field's CLR type.");
        }
    }
}
