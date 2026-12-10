using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Koan.Web.Authorization;
using Koan.Web.Contracts;
using Koan.Web.Controllers;
using Koan.Web.Infrastructure;

namespace Koan.Web.Extensions.Controllers;

[ApiController]
public abstract class EntityAuditController<TEntity> : ControllerBase
    where TEntity : class, IEntity<string>
{
    protected virtual string AuditSet => KoanWebConstants.Sets.Audit;

    /// <summary>
    /// Create an audit snapshot of the current entity state.
    /// Route: {id}/audit/snapshot
    /// </summary>
    /// <param name="id">Entity identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Audit.Snapshot)]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpPost("{id}/audit/snapshot")]
    public virtual async Task<IActionResult> Snapshot([FromRoute] string id, CancellationToken ct)
    {
        // SEC-0043: a snapshot copies what the caller may read; the live row is reached only through the read admission.
        var admission = await Gate().Admit<TEntity>(User, EntityAuthorizeActions.Read, ct);
        if (admission.Admitted is not { } reader) return this.Refused(admission.Refused!);
        // The snapshot is a row written into the audit set, so the write admission is the same one a revert needs.
        var writeAdmission = await Gate().Admit<TEntity>(User, EntityAuthorizeActions.Write, ct);
        if (writeAdmission.Admitted is null) return this.Refused(writeAdmission.Refused!);
        var current = await reader.Get(id, ct);
        if (current is null) return this.Refused(Reason.Absent(Answers.Nothing));
        var nextVersion = await GetNextVersion(id, ct);
        var snapshotId = ComposeSnapshotId(id, nextVersion);
        var json = EntityJsonSerialization.SerializeDocument(current);
        var clone = (TEntity)EntityJsonSerialization.DeserializeDocument(json, typeof(TEntity));
        SetEntityId(clone, snapshotId);
        using var _ = Data<TEntity, string>.WithPartition(AuditSet);
        await Data<TEntity, string>.Upsert(clone, ct);
        return NoContent();
    }

    /// <summary>
    /// List audit snapshots for an entity.
    /// Route: {id}/audit
    /// </summary>
    /// <param name="id">Entity identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Audit.List)]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpGet("{id}/audit")]
    public virtual async Task<IActionResult> ListSnapshots([FromRoute] string id, CancellationToken ct)
    {
        // SEC-0043: a snapshot is a copy of its row, so the caller's read admission bounds the audit set too (a snapshot
        // carries the stamps of the row it copied).
        var admission = await Gate().Admit<TEntity>(User, EntityAuthorizeActions.Read, ct);
        if (admission.Admitted is not { } reader) return this.Refused(admission.Refused!);
        using var _ = Data<TEntity, string>.WithPartition(AuditSet);
        // The id prefix is pushed into the query and the answer is one bounded page: the audit set holds every snapshot of
        // every row, so a read never loads it whole.
        var snapshots = new QueryDefinition
        {
            Filter = Filter.On(FieldPath.Of("Id"), FilterOperator.StartsWith, FilterValue.Of(id + "#v")),
            Page = 1,
            PageSize = KoanWebConstants.Defaults.MaxPageSize
        };
        var items = await reader.Query(snapshots, ct);
        var json = HttpContext.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>().Value.JsonSerializerOptions;
        return new JsonResult(items, reader.Fields.CreateSerializerOptions(json));
    }

    /// <summary>
    /// Revert an entity to a specific audit snapshot version.
    /// Route: {id}/audit/revert
    /// </summary>
    /// <param name="id">Entity identifier.</param>
    /// <param name="body">Revert request with version and optional target set.</param>
    /// <param name="ct">Cancellation token.</param>
    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Audit.Revert)]
    [Consumes("application/json")]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpPost("{id}/audit/revert")]
    public virtual async Task<IActionResult> Revert([FromRoute] string id, [FromBody] AuditRevert body, CancellationToken ct)
    {
        if (body is null) return this.Refused(Reason.Invalid("Request body is required."));
        // A caller never names the partition a write lands in: the revert writes the Entity's own default set only.
        if (!string.IsNullOrWhiteSpace(body.TargetSet)) return this.Refused(Reason.Invalid("TargetSet is not accepted; a revert writes the entity's own set."));
        // SEC-0043: a revert is a write of the live row; the admission's own row bounds judge both the snapshot it reads
        // and the row it replaces, and a refused outcome is the answer.
        var admission = await Gate().Admit<TEntity>(User, EntityAuthorizeActions.Write, ct);
        if (admission.Admitted is not { } writer) return this.Refused(admission.Refused!);
        var snapshotId = ComposeSnapshotId(id, body.Version);
        TEntity? snapshot;
        using (Data<TEntity, string>.WithPartition(AuditSet))
        {
            snapshot = await writer.Get(snapshotId, ct);
        }
        if (snapshot is null) return this.Refused(Reason.Absent(Answers.Nothing));
        SetEntityId(snapshot, id);
        var outcome = await writer.Upsert(snapshot, ct);
        return outcome is Outcome<TEntity>.Refused refused ? this.Refused(refused.Reason) : NoContent();
    }

    private IEntityGate Gate() => HttpContext.RequestServices.GetRequiredService<IEntityGate>();

    protected static string ComposeSnapshotId(string id, int version) => string.Concat(id, "#v", version.ToString());

    protected static void SetEntityId(TEntity entity, string id)
    {
        var idProp = typeof(TEntity).GetProperty("Id");
        idProp?.SetValue(entity, id);
    }

    protected virtual async Task<int> GetNextVersion(string id, CancellationToken ct)
    {
        using var _ = Data<TEntity, string>.WithPartition(AuditSet);
        var prefix = id + "#v";
        var rows = await Data<TEntity, string>.Query(e => e.Id.StartsWith(prefix), ct);
        var max = 0;
        foreach (var item in rows)
        {
            var curId = item.Id ?? "";
            if (!curId.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var tail = curId.AsSpan(prefix.Length);
            if (int.TryParse(tail, out var v) && v > max) max = v;
        }
        return max + 1;
    }
}
