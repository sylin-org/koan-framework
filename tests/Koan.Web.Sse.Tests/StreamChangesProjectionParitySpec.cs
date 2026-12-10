using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Mcp.TestKit;
using Koan.Tenancy;
using Koan.Testing.Integration;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Koan.Web.Sse.Tests;

/// <summary>An Entity only an administrator reaches, projected as REST and as a change stream.</summary>
[StreamChanges(Route = "/sse/parity-streamed")]
[StorageName("sse_parity_streamed")]
[HostScoped]
[Access(all: "is:admin")]
public sealed class ParityStreamed : Entity
{
    public string Secret { get; set; } = "";
}

[Route("api/parity-streamed")]
public sealed class ParityStreamedController : EntityController<ParityStreamed>;

/// <summary>
/// ARCH-0155 for the change stream: the stream is the one projection the MCP conformance host does not reference, so it is proven
/// here, next to the REST route of the same Entity. Still uncovered by any single host: search and analytics routes. Analytics is
/// proven by AnalyticsEntityAccessParitySpec in its own suite; its routes take a recipe name the kit cannot supply.
/// </summary>
public sealed class StreamChangesProjectionParitySpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_change_stream_refuses_an_anonymous_caller_and_a_caller_with_no_roles()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);

        await host.ProveEveryProjectionRefuses(secret => new ParityStreamed { Secret = secret }, Ct);
    }
}
