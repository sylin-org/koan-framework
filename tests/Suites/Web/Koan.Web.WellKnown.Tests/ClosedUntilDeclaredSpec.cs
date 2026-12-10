using System.Linq.Expressions;
using System.Net;
using System.Reflection;
using Koan.Core.Composition;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Web.WellKnown.Tests;

/// <summary>
/// SEC-0046: a framework Entity, or one exempt from every ambient axis, is closed on every projection until access is declared
/// for it, and an <c>[Access]</c> naming <c>owner</c> needs the realization that says which rows a caller owns.
/// </summary>
public sealed class ClosedUntilDeclaredSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_exposure_of_a_framework_or_exempt_entity_that_declares_no_access_is_closed()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);

        var exposure = host.Exposure().Entries;

        exposure.Should().Contain(new KoanExposure(KoanExposure.Http, "GET /closed-spec/framework/{id}", nameof(ClosedLedgerEntry), "read", ExposureGate.Closed));
        exposure.Should().Contain(new KoanExposure(KoanExposure.Http, "DELETE /closed-spec/framework/{id}", nameof(ClosedLedgerEntry), "remove", ExposureGate.Closed));
        exposure.Should().Contain(new KoanExposure(KoanExposure.Http, "GET /closed-spec/exempt/{id}", nameof(ClosedHostRow), "read", ExposureGate.Closed));
        exposure.Should().Contain(new KoanExposure(KoanExposure.Http, "GET /closed-spec/opened/{id}", nameof(OpenedHostRow), "read", KoanExposure.OpenGate));
    }

    [Fact]
    public async Task A_closed_entity_refuses_every_caller_and_no_role_or_agent_grant_opens_it()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);
        await new AgentGrant { Subject = "alice", Capability = "is:admin", Resource = "*" }.Save(Ct);

        using var admin = host.AsUser("root", ["admin"]);
        using var granted = host.AsUser("alice");

        (await admin.GetAsync("/closed-spec/framework", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await granted.GetAsync("/closed-spec/framework", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.GetAsync("/closed-spec/exempt", Ct)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await host.Client.GetAsync("/closed-spec/exempt", Ct)).StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.Unauthorized);

        // The application opens an exempt Entity by writing its realization.
        var opened = await host.Client.GetAsync("/closed-spec/opened", Ct);
        opened.IsSuccessStatusCode.Should().BeTrue(await opened.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public void A_closed_gate_is_stated_as_closed_and_forbids_even_a_principal_holding_every_claim()
    {
        var gate = AccessGateCache.Compile(typeof(ClosedLedgerEntry));

        gate.Should().BeSameAs(AccessGate.Closed);
        gate.For("approve").IsClosed.Should().BeTrue("an action no entry names is closed too");
        AccessGateEvaluator.Describe(gate.For(EntityAuthorizeActions.Read)).Should().Be(ExposureGate.Closed);
        var everything = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, "admin"), new System.Security.Claims.Claim("scope", "*")], "spec"));
        AccessGateEvaluator.Evaluate(gate.For(EntityAuthorizeActions.Read), everything, ownerSatisfied: true)
            .Should().BeOfType<Koan.Web.Hooks.AuthorizeDecision.Forbid>();
    }

    [Fact]
    public void A_type_derived_from_a_framework_entity_is_closed_although_the_framework_declaration_is_not_inherited()
    {
        typeof(FrameworkEntityAttribute).GetCustomAttribute<AttributeUsageAttribute>()!.Inherited
            .Should().BeFalse("the storage shield stays the type's own declaration");

        AccessGateCache.ClosedUnlessDeclared(typeof(DerivedLedgerEntry)).Should().BeTrue();
        AccessGateCache.Compile(typeof(DerivedLedgerEntry)).Should().BeSameAs(AccessGate.Closed);
    }

    [Fact]
    public void An_owner_term_without_a_realization_stops_the_host_and_names_the_entity()
    {
        Action unbound = () => AccessGateRegistrar.Validate([new DeclaredAssembly(typeof(OwnedMemo))]);
        Action bound = () => AccessGateRegistrar.Validate(
            [new DeclaredAssembly(typeof(OwnedMemo))],
            EntityAccessRegistry.FromImplementors([typeof(OwnedMemoAccess)]));

        unbound.Should().Throw<AccessGateException>().WithMessage("*OwnedMemo*'owner'*EntityAccess<OwnedMemo>*");
        bound.Should().NotThrow("the realization says which rows a caller owns");
    }

    private sealed class DeclaredAssembly(params Type[] types) : Assembly
    {
        public override AssemblyName[] GetReferencedAssemblies() => [typeof(AccessAttribute).Assembly.GetName()];
        public override Type[] GetTypes() => types;
    }
}

[FrameworkEntity]
public sealed class ClosedLedgerEntry : Entity
{
    public string Text { get; set; } = "";
}

[Route("closed-spec/framework")]
public sealed class ClosedLedgerEntryController : EntityController<ClosedLedgerEntry>;

/// <summary>An unsealed framework Entity that is not ambient-exempt, the shape of <c>EmbeddingState&lt;TEntity&gt;</c>.</summary>
[FrameworkEntity]
public class FrameworkLedgerBase : Entity
{
    public string Text { get; set; } = "";
}

/// <summary>Declares nothing of its own: <c>[FrameworkEntity]</c> on its base does not reach its own declarations.</summary>
public sealed class DerivedLedgerEntry : FrameworkLedgerBase
{
    public string Note { get; set; } = "";
}

public sealed class ClosedHostRow : Entity, IAmbientExempt
{
    public string Text { get; set; } = "";
}

[Route("closed-spec/exempt")]
public sealed class ClosedHostRowController : EntityController<ClosedHostRow>;

public sealed class OpenedHostRow : Entity, IAmbientExempt
{
    public string Text { get; set; } = "";
}

/// <summary>Declares nothing beyond its existence: the application has decided this exempt Entity is open.</summary>
public sealed class OpenedHostRowAccess : EntityAccess<OpenedHostRow>;

[Route("closed-spec/opened")]
public sealed class OpenedHostRowController : EntityController<OpenedHostRow>;

[Access(read: "authenticated", write: "owner", remove: "owner")]
public sealed class OwnedMemo : Entity
{
    public string OwnerId { get; set; } = "";
}

public sealed class OwnedMemoAccess : EntityAccess<OwnedMemo>
{
    protected override Expression<Func<OwnedMemo, bool>>? Owner => memo => memo.OwnerId == CurrentUserId;
}
