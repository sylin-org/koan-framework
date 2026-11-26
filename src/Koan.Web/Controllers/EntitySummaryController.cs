using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koan.Data.Abstractions;
using Koan.Web.Hooks;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Web.Controllers;

/// <summary>
/// Controller variant of <see cref="EntityController{TEntity}"/> that projects collection responses
/// to <typeparamref name="TSummary"/> by default. Single-item GETs (<c>GET /{id}</c>) and write
/// endpoints stay on the full <typeparamref name="TEntity"/>; only list-style reads are projected.
/// </summary>
public abstract class EntitySummaryController<TEntity, TSummary> : EntityController<TEntity>
    where TEntity : class, IEntity
    where TSummary : IProjectionOf<TEntity, TSummary>
{
    /// <summary>Query-string flag that bypasses projection and returns the full entity collection.</summary>
    public const string FullViewToken = "full";

    /// <inheritdoc />
    protected override string DefaultCollectionView => "summary";

    /// <inheritdoc />
    public override async Task<IActionResult> GetCollection(CancellationToken ct)
    {
        var result = await base.GetCollection(ct);
        if (!ShouldProject(result)) return result;
        var objResult = (ObjectResult)result;
        objResult.Value = WrappedPayload.Transform(objResult.Value!, static payload => ProjectCollection(payload));
        return objResult;
    }

    private bool ShouldProject(IActionResult result)
    {
        if (result is not ObjectResult obj || obj.Value is null) return false;
        // Caller can opt out via ?view=full.
        if (HttpContext is { } ctx && ctx.Request.Query.TryGetValue("view", out var v) &&
            string.Equals(v.ToString(), FullViewToken, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        // Only project when the payload (or wrapped inner payload) is a flat sequence of TEntity.
        // Custom shapes (?shape=map | ?shape=dict | hook-supplied wrappers) pass through untouched.
        return WrappedPayload.Unwrap(obj.Value) is IEnumerable<TEntity>;
    }

    private static IReadOnlyList<TSummary> ProjectCollection(object payload)
    {
        var entities = (IEnumerable<TEntity>)payload;
        return entities.Select(TSummary.From).ToList();
    }
}
