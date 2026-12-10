using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Web.WellKnown.Tests;

/// <summary>
/// SEC-0047: one inheritance law, strictest wins, for member access metadata and for type-level access declarations. An
/// override never reopens what the property it overrides closed, a derived <c>[Access]</c> never opens what its base
/// closed, and an Entity family has one gate, its root's.
/// </summary>
public sealed class InheritedAccessSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_override_that_restates_privileged_keeps_the_redaction_its_base_declared()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);
        var note = await new RestatedNote { Title = "kept", Internal = "vip-tier" }.Save(Ct);

        var response = await host.Client.GetAsync($"/inherited-spec/notes/{note.Id}", Ct);

        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var json = JsonNode.Parse(body)!.AsObject();
        json["title"]!.GetValue<string>().Should().Be("kept");
        json.ContainsKey("internal").Should().BeFalse("the base declared it Redact and a restated [Privileged] does not reopen it");
        body.Should().NotContain("vip-tier");
    }

    [Fact]
    public async Task A_derived_access_declaration_cannot_open_what_its_base_closed()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);
        await new ReopenedRecord { Text = "admins only" }.Save(Ct);

        using var reader = host.AsUser("bob");
        using var admin = host.AsUser("ada", ["admin"]);

        (await host.Client.GetAsync("/inherited-spec/records", Ct)).StatusCode
            .Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        (await reader.GetAsync("/inherited-spec/records", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var allowed = await admin.GetAsync("/inherited-spec/records", Ct);
        allowed.IsSuccessStatusCode.Should().BeTrue(await allowed.Content.ReadAsStringAsync(Ct));

        var gate = AccessGateCache.Compile(typeof(ReopenedRecord));
        AccessGateEvaluator.Describe(gate.For(EntityAuthorizeActions.Read))
            .Should().Be(AccessGateEvaluator.Describe(AccessGateCache.Compile(typeof(AdminOnlyRecord)).For(EntityAuthorizeActions.Read)));
    }

    [Fact]
    public async Task A_root_allow_anonymous_cannot_open_what_its_base_authorize_closed()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);
        await new AnonymousMemo { Text = "admins only" }.Save(Ct);

        using var reader = host.AsUser("bob");
        using var admin = host.AsUser("ada", ["admin"]);

        (await host.Client.GetAsync("/inherited-spec/memos", Ct)).StatusCode
            .Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        (await reader.GetAsync("/inherited-spec/memos", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var allowed = await admin.GetAsync("/inherited-spec/memos", Ct);
        allowed.IsSuccessStatusCode.Should().BeTrue(await allowed.Content.ReadAsStringAsync(Ct));

        foreach (var action in new[] { EntityAuthorizeActions.Read, EntityAuthorizeActions.Write, EntityAuthorizeActions.Remove })
        {
            AccessGateEvaluator.Describe(AccessGateCache.Compile(typeof(AnonymousMemo)).For(action))
                .Should().Be(AccessGateEvaluator.Describe(AccessGateCache.Compile(typeof(AdminFloorDoc)).For(action)),
                    $"the base's [Authorize] holds for {action} whatever the root's floor says");
        }
    }

    [Fact]
    public void A_root_access_declaration_cannot_open_what_its_base_floor_closed()
    {
        var gate = AccessGateCache.Compile(typeof(AccessOverFloorMemo));

        AccessGateEvaluator.Describe(gate.For(EntityAuthorizeActions.Read))
            .Should().Be(AccessGateEvaluator.Describe(AccessGateCache.Compile(typeof(AdminFloorDoc)).For(EntityAuthorizeActions.Read)),
                "a type's own [Access] decides over its own floor, never over a base type's");
    }

    [Fact]
    public void A_family_has_one_gate_so_a_variant_declaring_its_own_access_is_refused_at_boot()
    {
        AccessGateEvaluator.Describe(AccessGateCache.Compile(typeof(QuietFamilyMember)).For(EntityAuthorizeActions.Write))
            .Should().Be(AccessGateEvaluator.Describe(AccessGateCache.Compile(typeof(GatedFamily)).For(EntityAuthorizeActions.Write)),
                "a variant that declares nothing is judged by its root");

        Action boot = () => AccessGateRegistrar.Validate([new DeclaredAssembly(typeof(LoudFamilyMember<int>))]);

        boot.Should().Throw<AccessGateException>().WithMessage("*[Access]*LoudFamilyMember*below its Entity family root GatedFamily*");
    }

    private sealed class DeclaredAssembly(params Type[] types) : Assembly
    {
        public override AssemblyName[] GetReferencedAssemblies() => [typeof(AccessAttribute).Assembly.GetName()];
        public override Type[] GetTypes() => types;
    }
}

public abstract class RedactedNoteBase : Entity
{
    [Privileged(Wire = WirePolicy.Redact)]
    public virtual string Internal { get; set; } = "";
}

[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class RestatedNote : RedactedNoteBase
{
    public string Title { get; set; } = "";

    [Privileged]
    public override string Internal { get; set; } = "";
}

[Route("inherited-spec/notes")]
public sealed class RestatedNoteController : EntityController<RestatedNote>;

[Access(read: "is:admin")]
public abstract class AdminOnlyRecord : Entity
{
    public string Text { get; set; } = "";
}

/// <summary>Its own read says anyone; its base's says admin, and both hold.</summary>
[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class ReopenedRecord : AdminOnlyRecord;

[Route("inherited-spec/records")]
public sealed class ReopenedRecordController : EntityController<ReopenedRecord>;

[Microsoft.AspNetCore.Authorization.Authorize(Roles = "admin")]
public abstract class AdminFloorDoc : Entity
{
    public string Text { get; set; } = "";
}

/// <summary>Its own floor says anyone; its base's floor says admin, and both hold.</summary>
[Microsoft.AspNetCore.Authorization.AllowAnonymous]
public sealed class AnonymousMemo : AdminFloorDoc;

[Route("inherited-spec/memos")]
public sealed class AnonymousMemoController : EntityController<AnonymousMemo>;

/// <summary>Its own [Access] says anyone; its base's floor says admin, and both hold.</summary>
[Access(read: Access.Anyone)]
public sealed class AccessOverFloorMemo : AdminFloorDoc;

[Access(write: "is:admin")]
public class GatedFamily : Entity
{
    public string Text { get; set; } = "";
}

public sealed class QuietFamilyMember : GatedFamily;

/// <summary>
/// A variant that declares its own <c>[Access]</c>. Generic so that only a spec closes it: the open definition every host
/// scans is not an Entity the gate compiles below a root, so the refusal stays this spec's.
/// </summary>
[Access(write: Access.Anyone)]
public sealed class LoudFamilyMember<TMarker> : GatedFamily;
