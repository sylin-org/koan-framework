using System.Text.Encodings.Web;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Mcp.TestKit;
using Koan.Testing.Integration;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Extensions.Controllers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.Conformance.Tests;

/// <summary>An Entity only an administrator reaches, projected as REST, search, audit and MCP tools.</summary>
[McpEntity(Name = "parity_strongbox", Exposure = McpExposureMode.Full)]
[StorageName("conformance_parity_strongboxes")]
[Access(all: "is:admin")]
public sealed class ParityStrongbox : Entity
{
    public string Secret { get; set; } = "";
}

[Route("api/parity-strongboxes")]
public sealed class ParityStrongboxesController : EntityController<ParityStrongbox>;

[Route("api/parity-strongboxes")]
public sealed class ParityStrongboxAuditController : EntityAuditController<ParityStrongbox>;

/// <summary>ARCH-0155: every projection the host exposes for an Entity refuses the caller its gate denies, so a new projection that
/// skips the gate fails here by name. This host covers REST, audit and MCP; the change stream is covered by
/// StreamChangesProjectionParitySpec in Koan.Web.Sse.Tests, analytics by AnalyticsEntityAccessParitySpec, and search has no
/// host that references it.</summary>
public sealed class ProjectionParitySpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_projection_of_an_entity_refuses_an_anonymous_caller_and_a_caller_with_no_roles()
    {
        await using var host = await KoanWebTestHost.Start(
            settings: new Dictionary<string, string?>
            {
                ["Koan:Mcp:EnableStreamableHttpTransport"] = "true",
                ["Koan:Mcp:EnableStdioTransport"] = "false",
                ["Koan:Mcp:Exposure"] = "Full",
            },
            configureServices: services => services
                .AddAuthentication(AnonymousScheme.Name)
                .AddScheme<AuthenticationSchemeOptions, AnonymousScheme>(AnonymousScheme.Name, _ => { }),
            ct: Ct);

        await host.ProveEveryProjectionRefuses(secret => new ParityStrongbox { Secret = secret }, Ct);
    }

    /// <summary>The one scheme an application registers: it never signs a caller in, so an anonymous caller is challenged (401).</summary>
    private sealed class AnonymousScheme(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Name = "Anonymous";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }
}
