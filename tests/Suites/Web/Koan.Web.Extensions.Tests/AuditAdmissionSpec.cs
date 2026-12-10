using System.Security.Claims;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Contracts;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Koan.Web.Extensions.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Web.Extensions.Tests;

/// <summary>The audit controller over the owned <see cref="Memo"/> (realization <see cref="MemoAccess"/>).</summary>
[Route("api/memo-audit-probe")]
public sealed class MemoAuditProbeController : EntityAuditController<Memo>;

/// <summary>
/// SEC-0043: the audit routes reach an Entity only through the entity gate's admission. A caller who cannot read a row cannot
/// snapshot it or read its snapshots, and a caller who cannot write it cannot revert it; the owner is unaffected.
/// The controller is called directly with the caller as its user, so the capability policy (a separate gate) is not in play.
/// </summary>
[Collection(RestEntityCollection.Name)]
public sealed class AuditAdmissionSpec(RestEntityWebFactory fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ClaimsPrincipal Person(string subject)
        => new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, subject)], "audit-spec"));

    private async Task<T> As<T>(string subject, Func<MemoAuditProbeController, Task<T>> act)
    {
        using var scope = fx.Services.CreateScope();
        var http = new DefaultHttpContext { User = Person(subject), RequestServices = scope.ServiceProvider };
        var controller = new MemoAuditProbeController { ControllerContext = new ControllerContext { HttpContext = http } };
        return await act(controller);
    }

    private static int? StatusOf(IActionResult result) => (result as IStatusCodeActionResult)?.StatusCode;

    private async Task<int> SnapshotsSeenBy(string subject, string id)
    {
        var listed = await As(subject, c => c.ListSnapshots(id, Ct));
        return listed.Should().BeOfType<JsonResult>().Which.Value.Should().BeAssignableTo<IReadOnlyCollection<Memo>>().Subject.Count;
    }

    [Fact]
    public async Task A_caller_who_cannot_read_the_row_cannot_snapshot_it()
    {
        var memo = await new Memo { OwnerId = "audit-alice-1", Text = "private" }.Save(Ct);

        var denied = await As("audit-bob-1", c => c.Snapshot(memo.Id, Ct));

        StatusOf(denied).Should().Be(StatusCodes.Status404NotFound, "out of scope is indistinguishable from missing");
        (await SnapshotsSeenBy("audit-alice-1", memo.Id)).Should().Be(0, "nothing was copied for the refused caller");
    }

    [Fact]
    public async Task The_owner_snapshots_and_a_caller_who_cannot_read_the_row_does_not_see_the_snapshots()
    {
        var memo = await new Memo { OwnerId = "audit-alice-2", Text = "mine" }.Save(Ct);

        var taken = await As("audit-alice-2", c => c.Snapshot(memo.Id, Ct));

        taken.Should().BeOfType<NoContentResult>();
        (await SnapshotsSeenBy("audit-alice-2", memo.Id)).Should().Be(1);
        (await SnapshotsSeenBy("audit-bob-2", memo.Id)).Should().Be(0, "a snapshot carries the owner of the row it copied");
    }

    [Fact]
    public async Task A_caller_who_cannot_write_the_row_cannot_revert_it_and_the_owner_can()
    {
        var memo = await new Memo { OwnerId = "audit-alice-3", Text = "first" }.Save(Ct);
        (await As("audit-alice-3", c => c.Snapshot(memo.Id, Ct))).Should().BeOfType<NoContentResult>();
        memo.Text = "second";
        await memo.Save(Ct);

        var denied = await As("audit-bob-3", c => c.Revert(memo.Id, new AuditRevert { Version = 1 }, Ct));

        StatusOf(denied).Should().Be(StatusCodes.Status404NotFound);
        (await Memo.Get(memo.Id, Ct))!.Text.Should().Be("second", "a refused revert changes nothing");

        var reverted = await As("audit-alice-3", c => c.Revert(memo.Id, new AuditRevert { Version = 1 }, Ct));

        reverted.Should().BeOfType<NoContentResult>();
        (await Memo.Get(memo.Id, Ct))!.Text.Should().Be("first");
    }

    [Fact]
    public async Task A_revert_naming_a_foreign_target_set_is_refused_and_writes_nothing()
    {
        var memo = await new Memo { OwnerId = "audit-alice-4", Text = "first" }.Save(Ct);
        (await As("audit-alice-4", c => c.Snapshot(memo.Id, Ct))).Should().BeOfType<NoContentResult>();
        memo.Text = "second";
        await memo.Save(Ct);

        var refused = await As("audit-alice-4", c => c.Revert(memo.Id, new AuditRevert { Version = 1, TargetSet = "foreign-set" }, Ct));

        refused.Should().NotBeOfType<NoContentResult>("a caller never names the partition a revert writes to");
        (await Memo.Get(memo.Id, Ct))!.Text.Should().Be("second", "a refused revert changes nothing");
        using (Data<Memo, string>.WithPartition("foreign-set"))
        {
            (await Data<Memo, string>.Get(memo.Id, Ct)).Should().BeNull("nothing was written to the named set");
        }
    }

    [Fact]
    public async Task Listing_snapshots_answers_one_bounded_page_of_the_rows_own_snapshots()
    {
        var memo = await new Memo { OwnerId = "audit-alice-6", Text = "busy" }.Save(Ct);
        var other = await new Memo { OwnerId = "audit-alice-6", Text = "other" }.Save(Ct);
        (await As("audit-alice-6", c => c.Snapshot(other.Id, Ct))).Should().BeOfType<NoContentResult>();
        var cap = Koan.Web.Infrastructure.KoanWebConstants.Defaults.MaxPageSize;
        for (var i = 0; i < cap + 1; i++)
            (await As("audit-alice-6", c => c.Snapshot(memo.Id, Ct))).Should().BeOfType<NoContentResult>();

        (await SnapshotsSeenBy("audit-alice-6", memo.Id)).Should().Be(cap, "a list never loads the whole audit set");
        (await SnapshotsSeenBy("audit-alice-6", other.Id)).Should().Be(1, "another row's snapshots stay out of the page");
    }

    [Fact]
    public async Task A_read_only_caller_cannot_snapshot_and_nothing_is_written()
    {
        var sprocket = await new Sprocket { OwnerId = "audit-alice-5", Spec = "public" }.Save(Ct);

        // Sprocket reads are public and writes need an authenticated caller: the anonymous caller may read, not write.
        using var scope = fx.Services.CreateScope();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()), RequestServices = scope.ServiceProvider };
        var controller = new SprocketAuditProbeController { ControllerContext = new ControllerContext { HttpContext = http } };

        var denied = await controller.Snapshot(sprocket.Id, Ct);

        denied.Should().NotBeOfType<NoContentResult>("snapshot is a write into the audit set");
        var listed = await controller.ListSnapshots(sprocket.Id, Ct);
        listed.Should().BeOfType<JsonResult>().Which.Value.Should().BeAssignableTo<IReadOnlyCollection<Sprocket>>().Subject.Count.Should().Be(0);
    }
}

[Route("api/sprocket-audit-probe")]
public sealed class SprocketAuditProbeController : EntityAuditController<Sprocket>;
