using System.ComponentModel;
using System.Text.Json.Nodes;
using Koan.Data.Core.Commands;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Web.Controllers;

/// <summary>
/// Optional DI hook supplied by <c>Sylin.Koan.Web.Forms</c> to read HTML form bodies into the JSON word object
/// expected by declared entity operations.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IFormWriteReader
{
    Task<(JsonObject? Words, Reason? Unfit)> ReadAsync(HttpContext httpContext, EntityOperation operation, CancellationToken ct);
}

/// <summary>
/// Optional DI hook supplied by <c>Sylin.Koan.Web.Forms</c> to answer committed declared writes with PRG <c>303 See Other</c>
/// redirects when the caller expects HTML rather than JSON.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IWriteAnswerStrategy
{
    IActionResult Answer(ControllerBase controller, string location, object? body, bool created);
}

/// <summary>
/// Optional DI hook supplied by <c>Sylin.Koan.Web.Forms</c> to attach submitted form values onto a <see cref="Problem"/>
/// when a form-encoded write is refused.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IFormRefusalEnricher
{
    Task<Problem> EnrichAsync(HttpContext httpContext, Problem problem, CancellationToken ct);
}
