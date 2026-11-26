using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Web.Contracts;
using Koan.Web.Controllers;
using Koan.Web.Extensions.Moderation;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.Extensions.Controllers;

[ApiController]
public abstract class EntityModerationController<TEntity, TKey, TFlow> : ControllerBase
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
    where TFlow : IModerationFlow<TEntity>, IModerationValidator<TEntity>
{
    private enum ModerationTransition
    {
        Submit,
        Withdraw,
        Approve,
        Reject,
        Return
    }

    private sealed record TransitionRule(
        string FromState,
        string ToState,
        Func<EntityModerationController<TEntity, TKey, TFlow>, string> FromSet,
        Func<EntityModerationController<TEntity, TKey, TFlow>, string> ToSet,
        Func<TFlow, TransitionContext<TEntity>, CancellationToken, ValueTask<FlowResult>> Validate,
        Func<TFlow, TransitionContext<TEntity>, CancellationToken, ValueTask<FlowResult>> Before,
        Func<TFlow, TransitionContext<TEntity>, CancellationToken, ValueTask> After);

    private static readonly IReadOnlyDictionary<ModerationTransition, TransitionRule> Transitions =
        new Dictionary<ModerationTransition, TransitionRule>
        {
            [ModerationTransition.Submit] = new(
                "Draft",
                "Submitted",
                static c => c.DraftSet,
                static c => c.SubmittedSet,
                static (flow, ctx, ct) => flow.ValidateSubmit(ctx, ct),
                static (flow, ctx, ct) => flow.BeforeSubmit(ctx, ct),
                static (flow, ctx, ct) => flow.AfterSubmitted(ctx, ct)),
            [ModerationTransition.Withdraw] = new(
                "Submitted",
                "Withdrawn",
                static c => c.SubmittedSet,
                static c => c.DraftSet,
                static (flow, ctx, ct) => flow.ValidateWithdraw(ctx, ct),
                static (flow, ctx, ct) => flow.BeforeWithdraw(ctx, ct),
                static (flow, ctx, ct) => flow.AfterWithdrawn(ctx, ct)),
            [ModerationTransition.Approve] = new(
                "Submitted",
                "Approved",
                static c => c.SubmittedSet,
                static c => c.ApprovedSet,
                static (flow, ctx, ct) => flow.ValidateApprove(ctx, ct),
                static (flow, ctx, ct) => flow.BeforeApprove(ctx, ct),
                static (flow, ctx, ct) => flow.AfterApproved(ctx, ct)),
            [ModerationTransition.Reject] = new(
                "Submitted",
                "Rejected",
                static c => c.SubmittedSet,
                static c => c.DeniedSet,
                static (flow, ctx, ct) => flow.ValidateReject(ctx, ct),
                static (flow, ctx, ct) => flow.BeforeReject(ctx, ct),
                static (flow, ctx, ct) => flow.AfterRejected(ctx, ct)),
            [ModerationTransition.Return] = new(
                "Submitted",
                "Returned",
                static c => c.SubmittedSet,
                static c => c.DraftSet,
                static (flow, ctx, ct) => flow.ValidateReturn(ctx, ct),
                static (flow, ctx, ct) => flow.BeforeReturn(ctx, ct),
                static (flow, ctx, ct) => flow.AfterReturned(ctx, ct)),
        };

    protected virtual string DraftSet => KoanWebConstants.Sets.Moderation.Draft;
    protected virtual string SubmittedSet => KoanWebConstants.Sets.Moderation.Submitted;
    protected virtual string ApprovedSet => KoanWebConstants.Sets.Moderation.Approved;
    protected virtual string DeniedSet => KoanWebConstants.Sets.Moderation.Denied;

    protected virtual IDataRepository<TEntity, TKey> Repo
        => HttpContext.RequestServices.GetRequiredService<IDataService>().GetRepository<TEntity, TKey>();

    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Moderation.DraftCreate)]
    [Consumes("application/json")]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpPost("{id}/moderation/draft")]
    public virtual async Task<IActionResult> CreateDraft([FromRoute] TKey id, [FromBody] DraftCreate body, CancellationToken ct)
    {
        TEntity? baseModel = await Data<TEntity, TKey>.Get(id!, ct);
        if (body?.Snapshot != null)
        {
            var json = JsonSerializer.Serialize(body.Snapshot);
            baseModel = (TEntity)EntityJsonSerialization.DeserializeDocument(
                json,
                baseModel?.GetType() ?? typeof(TEntity));
        }
        baseModel ??= Activator.CreateInstance<TEntity>();
        typeof(TEntity).GetProperty("Id")?.SetValue(baseModel, id);
        using var _ = Data<TEntity, TKey>.WithPartition(DraftSet);
        await Data<TEntity, TKey>.Upsert(baseModel, ct);
        return NoContent();
    }

    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Moderation.DraftUpdate)]
    [Consumes("application/json")]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpPatch("{id}/moderation/draft")]
    public virtual async Task<IActionResult> UpdateDraft([FromRoute] TKey id, [FromBody] DraftUpdate body, CancellationToken ct)
    {
        using var _ = Data<TEntity, TKey>.WithPartition(DraftSet);
        var draft = await Data<TEntity, TKey>.Get(id!, ct);
        if (draft is null) return this.Refused(Reason.Absent(Answers.Nothing));
        if (body?.Snapshot != null)
        {
            var json = JsonSerializer.Serialize(body.Snapshot);
            var updated = (TEntity)EntityJsonSerialization.DeserializeDocument(json, draft.GetType());
            if (updated is not null)
            {
                typeof(TEntity).GetProperty("Id")?.SetValue(updated, id);
                draft = updated;
            }
        }
        await Data<TEntity, TKey>.Upsert(draft!, ct);
        return NoContent();
    }

    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Moderation.DraftGet)]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpGet("{id}/moderation/draft")]
    public virtual async Task<ActionResult<TEntity>> GetDraft([FromRoute] TKey id, CancellationToken ct)
    {
        using var _ = Data<TEntity, TKey>.WithPartition(DraftSet);
        var draft = await Data<TEntity, TKey>.Get(id!, ct);
        if (draft is null) return (ActionResult)this.Refused(Reason.Absent(Answers.Nothing));
        return Ok(draft);
    }

    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Moderation.Submit)]
    [Consumes("application/json")]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpPost("{id}/moderation/submit")]
    public virtual Task<IActionResult> Submit([FromRoute] TKey id, [FromBody] DraftSubmit? body, CancellationToken ct)
        => ExecuteTransition(id, ModerationTransition.Submit, body, ct);

    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Moderation.Withdraw)]
    [Consumes("application/json")]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpPost("{id}/moderation/withdraw")]
    public virtual Task<IActionResult> Withdraw([FromRoute] TKey id, [FromBody] DraftWithdraw? body, CancellationToken ct)
        => ExecuteTransition(id, ModerationTransition.Withdraw, body, ct);

    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Moderation.Queue)]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpGet("moderation/queue")]
    public virtual async Task<ActionResult<IReadOnlyList<TEntity>>> ReviewQueue([FromQuery] int page = 1, [FromQuery] int size = KoanWebConstants.Defaults.DefaultPageSize, CancellationToken ct = default)
    {
        using var _ = Data<TEntity, TKey>.WithPartition(SubmittedSet);
        var items = await Data<TEntity, TKey>.Page(page <= 0 ? 1 : page, size <= 0 ? KoanWebConstants.Defaults.DefaultPageSize : Math.Min(size, KoanWebConstants.Defaults.MaxPageSize), ct);
        try
        {
            var total = await Data<TEntity, TKey>.Count(ct);
            var totalPages = size > 0 ? (int)Math.Ceiling((double)total / size) : 0;
            Response.Headers["X-Total-Count"] = total.ToString();
            Response.Headers["X-Page"] = (page <= 0 ? 1 : page).ToString();
            Response.Headers["X-Page-Size"] = (size <= 0 ? KoanWebConstants.Defaults.DefaultPageSize : size).ToString();
            Response.Headers["X-Total-Pages"] = totalPages.ToString();
        }
        catch { }
        return Ok(items);
    }

    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Moderation.Approve)]
    [Consumes("application/json")]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpPost("{id}/moderation/approve")]
    public virtual Task<IActionResult> Approve([FromRoute] TKey id, [FromBody] ApproveOptions? options, CancellationToken ct)
        => ExecuteTransition(id, ModerationTransition.Approve, options, ct, async (ctx, token) =>
        {
            if (options?.Transform is not null && ctx.SubmittedSnapshot is not null)
            {
                ctx.SubmittedSnapshot = ApplyTransform(ctx.SubmittedSnapshot, options.Transform);
                try { typeof(TEntity).GetProperty("Id")?.SetValue(ctx.SubmittedSnapshot, id); } catch { }
            }
            var toSet = !string.IsNullOrWhiteSpace(options?.TargetSet) ? options!.TargetSet! : null;
            if (!string.IsNullOrWhiteSpace(toSet))
            {
                using var _t = Data<TEntity, TKey>.WithPartition(toSet!);
                await Data<TEntity, TKey>.Upsert(ctx.SubmittedSnapshot!, token);
            }
            else
            {
                await Data<TEntity, TKey>.Upsert(ctx.SubmittedSnapshot!, token);
            }
        });

    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Moderation.Reject)]
    [Consumes("application/json")]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpPost("{id}/moderation/reject")]
    public virtual async Task<IActionResult> Reject([FromRoute] TKey id, [FromBody] RejectOptions body, CancellationToken ct)
    {
        if (body is null || string.IsNullOrWhiteSpace(body.Reason))
            return this.Refused(Reason.Invalid("reason", "Reason is required."));
        return await ExecuteTransition(id, ModerationTransition.Reject, body, ct);
    }

    [Authorize]
    [Koan.Web.Extensions.Authorization.RequireCapability(Koan.Web.Extensions.Capabilities.CapabilityActions.Moderation.Return)]
    [Consumes("application/json")]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [HttpPost("{id}/moderation/return")]
    public virtual async Task<IActionResult> Return([FromRoute] TKey id, [FromBody] RejectOptions body, CancellationToken ct)
    {
        if (body is null || string.IsNullOrWhiteSpace(body.Reason))
            return this.Refused(Reason.Invalid("reason", "Reason is required."));
        return await ExecuteTransition(id, ModerationTransition.Return, body, ct);
    }

    private async Task<IActionResult> ExecuteTransition(
        TKey id,
        ModerationTransition transition,
        object? options,
        CancellationToken ct,
        Func<TransitionContext<TEntity>, CancellationToken, Task>? beforeMove = null)
    {
        var rule = Transitions[transition];
        var flow = ActivatorUtilities.CreateInstance<TFlow>(HttpContext.RequestServices);
        var current = await Data<TEntity, TKey>.Get(id!, ct);
        using var _s = Data<TEntity, TKey>.WithPartition(SubmittedSet);
        var submitted = await Data<TEntity, TKey>.Get(id!, ct);
        var ctx = new TransitionContext<TEntity>
        {
            Id = id!,
            Current = current,
            SubmittedSnapshot = submitted,
            User = User,
            Services = HttpContext.RequestServices,
            Options = options
        };

        var validation = await rule.Validate(flow, ctx, ct);
        if (!validation.Ok) return FlowRefusal(validation);

        var before = await rule.Before(flow, ctx, ct);
        if (!before.Ok) return FlowRefusal(before);

        if (beforeMove is not null)
        {
            await beforeMove(ctx, ct);
        }

        _ = await Data<TEntity, TKey>.Move(e => Equals(e.Id, id))
            .From(partition: rule.FromSet(this)).To(partition: rule.ToSet(this)).Batch(500).Run(ct);

        await rule.After(flow, ctx, ct);
        return NoContent();
    }

    private IActionResult FlowRefusal(FlowResult failure) => failure.Status switch
    {
        StatusCodes.Status404NotFound => this.Refused(Reason.Absent(Answers.Nothing)),
        StatusCodes.Status409Conflict => this.Refused(string.IsNullOrWhiteSpace(failure.Code)
            ? Reason.Conflict(failure.Message ?? "Conflict.")
            : Reason.Conflict(failure.Code, failure.Message ?? "Conflict.")),
        StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden =>
            new Koan.Web.Controllers.Problem(failure.Status.Value, failure.Message, failure.Code).ToResult(),
        _ => new Koan.Web.Controllers.Problem(
            failure.Status ?? StatusCodes.Status400BadRequest,
            failure.Message,
            failure.Code).ToResult()
    };

    protected virtual TEntity ApplyTransform(TEntity source, object transform)
    {
        try
        {
            var srcNode = JsonNode.Parse(EntityJsonSerialization.SerializeDocument(source)) as JsonObject ?? new JsonObject();
            var patchNode = JsonNode.Parse(JsonSerializer.Serialize(transform)) as JsonObject;
            if (patchNode is null) return source;
            MergeJson(srcNode, patchNode);
            return (TEntity)EntityJsonSerialization.DeserializeDocument(srcNode.ToJsonString(), source.GetType());
        }
        catch
        {
            return source;
        }
    }

    private static void MergeJson(JsonObject target, JsonObject patch)
    {
        foreach (var kvp in patch)
        {
            var key = kvp.Key;
            var val = kvp.Value;
            if (val is null)
            {
                target[key] = null;
                continue;
            }
            if (val is JsonObject pobj)
            {
                var tgtChild = target[key] as JsonObject ?? new JsonObject();
                MergeJson(tgtChild, pobj);
                target[key] = tgtChild;
            }
            else
            {
                target[key] = val;
            }
        }
    }
}

public abstract class EntityModerationController<TEntity, TKey> : EntityModerationController<TEntity, TKey, StandardModerationFlow<TEntity>>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{ }

public abstract class EntityModerationController<TEntity> : EntityModerationController<TEntity, string, StandardModerationFlow<TEntity>>
    where TEntity : class, IEntity<string>
{ }
