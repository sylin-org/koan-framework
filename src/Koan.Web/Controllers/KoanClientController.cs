using Koan.Web.Client;
using Koan.Web.Infrastructure;
using Koan.Web.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Controllers;

/// <summary>
/// WEB-0094: serves the zero-build live ES module client (<c>/_koan/client.mjs</c>) and
/// TypeScript declarations (<c>/_koan/client.d.ts</c>) synthesized from the live MVC surface.
/// Deliberately binds only <c>client.mjs</c> and <c>client.d.ts</c> so <c>GET /_koan</c> remains
/// uncontested for <c>Koan.Web.Admin</c>.
/// </summary>
[ApiController]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
[Route("_koan")]
public sealed class KoanClientController(
    IHostEnvironment env,
    IOptions<KoanWebOptions> webOptions,
    KoanClientSurfaceBuilder surfaceBuilder) : ControllerBase
{
    private bool CanExpose() => TypedClientExposure.Allowed(env, webOptions?.Value);

    [HttpGet("client.mjs")]
    public IActionResult ClientScript()
    {
        if (!CanExpose()) return NotFound();

        Response.Headers.CacheControl = KoanWebConstants.Policies.NoStore;
        return Content(surfaceBuilder.Build().Script, "application/javascript; charset=utf-8");
    }

    [HttpGet("client.d.ts")]
    public IActionResult ClientDeclarations()
    {
        if (!CanExpose()) return NotFound();

        Response.Headers.CacheControl = KoanWebConstants.Policies.NoStore;
        return Content(surfaceBuilder.Build().Declarations, "application/typescript; charset=utf-8");
    }
}
