using Koan.Data.Abstractions;
using Koan.Data.Core.Commands;
using Koan.Web.Controllers;
using Koan.Web.Hooks;

namespace Koan.Web.Authorization;

/// <summary>
/// SEC-0043: what <see cref="IEntityGate.Admit{TEntity}"/> answers: an <see cref="Admitted"/> the projection reaches data
/// through, or the reason it is <see cref="Refused"/>. Exactly one of the two is set; only the gate issues either.
/// </summary>
public sealed class Admission<TEntity>
    where TEntity : class, IEntity
{
    private Admission(Admitted<TEntity>? admitted, AuthorizeDecision? decision)
    {
        Admitted = admitted;
        Decision = decision;
    }

    /// <summary>The admission, or <c>null</c> when the caller was refused.</summary>
    public Admitted<TEntity>? Admitted { get; }

    /// <summary>
    /// Why the caller was refused, in the one refusal shape (ARCH-0143), or <c>null</c> when admitted. A route answers it
    /// with <c>this.Refused(reason)</c>: a gated reason is 401 to a caller not signed in and 403 otherwise.
    /// </summary>
    public Reason? Refused => Decision switch
    {
        null => null,
        AuthorizeDecision.Refuse refuse => refuse.Reason,
        AuthorizeDecision.Absent => Reason.Absent(Answers.Nothing),
        AuthorizeDecision.Challenge => Reason.Gated(Answers.SignIn),
        _ => Reason.Gated(Answers.NotOpen),
    };

    /// <summary>The ladder's own decision, for a framework door that maps it itself (the shared endpoint, MCP).</summary>
    internal AuthorizeDecision? Decision { get; }

    internal static Admission<TEntity> Admit(Admitted<TEntity> admitted)
        => new(admitted ?? throw new ArgumentNullException(nameof(admitted)), null);

    internal static Admission<TEntity> Refuse(AuthorizeDecision decision)
        => decision is null or AuthorizeDecision.Allow
            ? throw new ArgumentException("A refusal needs a decision that is not an allow.", nameof(decision))
            : new(null, decision);
}
