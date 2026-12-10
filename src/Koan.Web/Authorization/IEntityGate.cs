using System.Security.Claims;
using Koan.Data.Abstractions;

namespace Koan.Web.Authorization;

/// <summary>
/// SEC-0043: the one entry through which a framework projection of an Entity (a route, a tool, a stream, a search, a
/// report) reaches that Entity's data. It runs the Entity's access ladder once for the caller and the action and answers a
/// refusal or an <see cref="Admitted{TEntity}"/>, which only the gate issues and which carries the reads and writes the
/// projection needs, already bound to the caller's rows and fields.
/// </summary>
/// <remarks>
/// <code>
/// var admission = await gate.Admit&lt;Order&gt;(User, EntityAuthorizeActions.Read, ct);
/// if (admission.Admitted is not { } orders) return this.Refused(admission.Refused!);
/// var order = await orders.Get(id, ct);
/// </code>
/// Application code keeps the Entity statics (<c>Order.Get(id)</c>): in-process code is trusted, and this governs only what
/// the framework projects.
/// </remarks>
public interface IEntityGate
{
    /// <summary>
    /// Judges <paramref name="principal"/> for <paramref name="action"/> (<see cref="EntityAuthorizeActions"/>) on
    /// <typeparamref name="TEntity"/>. Inside an HTTP request whose user is <paramref name="principal"/>, the request's
    /// connection origin and rejected credentials count, as they do on the entity routes.
    /// </summary>
    Task<Admission<TEntity>> Admit<TEntity>(ClaimsPrincipal principal, string action, CancellationToken ct = default)
        where TEntity : class, IEntity;
}
