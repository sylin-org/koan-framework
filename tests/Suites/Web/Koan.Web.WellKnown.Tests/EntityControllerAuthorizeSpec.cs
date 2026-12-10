using System.Reflection;
using System.Security.Claims;
using AwesomeAssertions;
using Koan.Data.Core.Model;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

/// <summary>
/// SEC-0043 decision 6: an <c>[Authorize]</c> on an entity controller guards only that controller's REST route, so MCP, SSE and search would
/// reach the same Entity without it. A bare one is lowered into the entity's gate; one the gate cannot express stops the host at start.
/// </summary>
public sealed class EntityControllerAuthorizeSpec
{
    [Fact]
    public void A_bare_authorize_on_an_entity_controller_becomes_the_entity_gate_every_projection_sees()
    {
        var floors = AccessGateRegistrar.Validate([new DeclaredAssembly(new AuthorizedController(typeof(PosterController), new AuthorizeAttribute()))]);
        floors.Should().ContainSingle().Which.Should().Be(typeof(Poster));

        var gate = new AccessGateCache(controllerFloors: floors).GetOrCompile(typeof(Poster));
        foreach (var action in new[] { EntityAuthorizeActions.Read, EntityAuthorizeActions.Write, EntityAuthorizeActions.Remove })
            AccessGateEvaluator.Evaluate(gate.For(action), new ClaimsPrincipal(new ClaimsIdentity()), ownerSatisfied: false)
                .Should().NotBeOfType<AuthorizeDecision.Allow>($"an anonymous caller is not authenticated for {action}, on every door");
    }

    [Fact]
    public void An_authenticated_caller_is_still_admitted_and_an_entity_whose_controller_declares_nothing_stays_open()
    {
        var floors = AccessGateRegistrar.Validate([new DeclaredAssembly(new AuthorizedController(typeof(PosterController), new AuthorizeAttribute()))]);
        var signedIn = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "ada")], "Test"));
        var cache = new AccessGateCache(controllerFloors: floors);

        AccessGateEvaluator.Evaluate(cache.GetOrCompile(typeof(Poster)).For(EntityAuthorizeActions.Write), signedIn, ownerSatisfied: false)
            .Should().BeOfType<AuthorizeDecision.Allow>();
        cache.GetOrCompile(typeof(Leaflet)).Should().BeSameAs(AccessGate.Open);
        AccessGateRegistrar.Validate([new DeclaredAssembly(typeof(PosterController))]).Should().BeEmpty();
    }

    [Fact]
    public void An_entitys_own_access_wins_over_the_floor_its_controller_lowers()
    {
        var gate = AccessGateCache.Compile(typeof(Pinned), realizationGate: null, controllerFloor: true);

        gate.For(EntityAuthorizeActions.Write).AnyOf.Single().IsRolesAnyOf.Should().Equal("admin");
        gate.For(EntityAuthorizeActions.Read).AnyOf.Single().Authenticated.Should().BeTrue("the floor fills the action the entity left undeclared");
    }

    [Theory]
    [InlineData("Roles", "Roles = \"admin\"")]
    [InlineData("Policy", "Policy = \"AdminOnly\"")]
    [InlineData("Schemes", "AuthenticationSchemes = \"Bearer\"")]
    public void An_authorize_the_gate_cannot_express_stops_the_host_naming_the_controller_and_the_remedy(string shape, string declared)
    {
        var attribute = shape switch
        {
            "Roles" => new AuthorizeAttribute { Roles = "admin" },
            "Policy" => new AuthorizeAttribute { Policy = "AdminOnly" },
            _ => new AuthorizeAttribute { AuthenticationSchemes = "Bearer" },
        };
        Action validate = () => AccessGateRegistrar.Validate([new DeclaredAssembly(new AuthorizedController(typeof(PosterController), attribute))]);

        validate.Should().Throw<AccessGateException>()
            .WithMessage($"*[Authorize({declared})] on PosterController*[Access(*Poster*");
    }

    [Fact]
    public void An_allow_anonymous_controller_lowers_nothing()
    {
        var anonymous = new AuthorizedController(typeof(PosterController), new AuthorizeAttribute(), new AllowAnonymousAttribute());

        AccessGateRegistrar.Validate([new DeclaredAssembly(anonymous)]).Should().BeEmpty();
    }

    private sealed class Poster : Entity;

    private sealed class Leaflet : Entity;

    [Access(write: "is:admin")]
    private sealed class Pinned : Entity;

    // A real attribute on a real entity controller would refuse every AddKoan host that discovers this assembly, so the
    // controller's [Authorize] exists only in supplied reflection metadata (as in AccessGatePolicyLoweringSpec).
    private sealed class PosterController : EntityController<Poster>;

    private sealed class AuthorizedController(Type controller, params Attribute[] declared) : TypeDelegator(controller)
    {
        public override object[] GetCustomAttributes(bool inherit) => declared.Cast<object>().ToArray();

        public override object[] GetCustomAttributes(Type attributeType, bool inherit)
        {
            var found = declared.Where(attributeType.IsInstanceOfType).ToArray();
            var typed = Array.CreateInstance(attributeType, found.Length);
            Array.Copy(found, typed, found.Length);
            return (object[])typed;
        }

        public override bool IsDefined(Type attributeType, bool inherit) => declared.Any(attributeType.IsInstanceOfType);
    }

    private sealed class DeclaredAssembly(params Type[] types) : Assembly
    {
        public override AssemblyName[] GetReferencedAssemblies()
            => [typeof(AccessAttribute).Assembly.GetName(), typeof(AuthorizeAttribute).Assembly.GetName(), typeof(Koan.Data.Abstractions.IEntity<>).Assembly.GetName()];

        public override Type[] GetTypes() => types;
    }
}
