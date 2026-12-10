using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Web.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Analytics.Web.Controllers;

/// <summary>
/// What the entity gate (SEC-0043) answered for one analytics question's Entity: the reason the caller is refused, or the row
/// filter its reads are bound to (<c>null</c> for every row). A question that scopes the caller's reads is answered live over
/// <see cref="Rows"/>, never from the shared materialization.
/// </summary>
internal readonly record struct AnalyticsScope(Reason? Refused, Filter? Rows);

/// <summary>
/// Asks <see cref="IEntityGate"/> for the caller of an analytics request. A door that holds the Entity as a type argument asks
/// <see cref="Admit{TEntity}"/>; the catalog holds it only as a <see cref="Type"/> and reaches the same call through the
/// Entity's key visitor, without reflection.
/// </summary>
internal static class AnalyticsAdmission
{
    internal static async Task<AnalyticsScope> Admit<TEntity>(HttpContext http, string action, CancellationToken ct)
        where TEntity : class, IEntity
    {
        var gate = http.RequestServices.GetRequiredService<IEntityGate>();
        var admission = await gate.Admit<TEntity>(http.User, action, ct).ConfigureAwait(false);
        if (admission.Admitted is not { } admitted) return new AnalyticsScope(admission.Refused, null);

        // A write is bound by the Entity's declared constraint. A read is bound by what the entity routes read: the
        // request-option hooks' filter with that constraint, and a hook that ends the request closes analytics too.
        if (!string.Equals(action, EntityAuthorizeActions.Read, StringComparison.OrdinalIgnoreCase))
            return new AnalyticsScope(null, Filter.Snapshot(admitted.Rows));
        var rows = await admitted.ReadScope().ConfigureAwait(false);
        return rows.Open
            ? new AnalyticsScope(null, rows.Filter)
            : new AnalyticsScope(Reason.Gated(Koan.Web.Controllers.Answers.NotOpen), null);
    }

    internal static Task<AnalyticsScope> Admit(HttpContext http, Type entityType, string action, CancellationToken ct)
        => EntityOperations.For(entityType).Accept(new Admitting(http, action, ct));

    private sealed class Admitting(HttpContext http, string action, CancellationToken ct) : IEntityKeyVisitor<Task<AnalyticsScope>>
    {
        public Task<AnalyticsScope> Visit<TEntity, TKey>()
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => Admit<TEntity>(http, action, ct);
    }
}
