using Koan.Web.Forms.Controllers;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Web.Controllers;

/// <summary>
/// Post/Redirect/Get (WEB-0088) and refused-form page helpers (WEB-0089) provided by <c>Sylin.Koan.Web.Forms</c>.
/// </summary>
public static class FormAnswers
{
    private const string Html = "text/html";

    /// <summary>
    /// The one answer to a write that committed (WEB-0088), at <paramref name="location"/> under the application's base.
    /// Browser forms redirect with <c>303 See Other</c> to a safe <c>return</c> path or <paramref name="location"/>;
    /// JSON callers receive <paramref name="body"/> with <c>201</c>/<c>200</c> and <c>Location</c>.
    /// </summary>
    public static IActionResult Written(this ControllerBase controller, string location, object? body, bool created)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(location);
        var http = controller.HttpContext;
        http.Response.Headers.CacheControl = KoanWebConstants.Policies.NoStore;
        var at = Answers.EncodeLocation(http.Request, location);
        if (!WantsJson(http.Request)) return new SentOn(at);

        http.Response.Headers.Location = at;
        return new ObjectResult(body)
        {
            StatusCode = created ? StatusCodes.Status201Created : StatusCodes.Status200OK,
            ContentTypes = { KoanWebConstants.ContentTypes.ApplicationJson }
        };
    }

    /// <summary>
    /// A refused form's page (WEB-0089): when <paramref name="answer"/> is a non-404 <see cref="Problem"/> on a browser form post,
    /// renders the page composed by <paramref name="page"/> with <see cref="Problem.Sent"/> populated and <c>no-store</c>.
    /// </summary>
    public static async Task<IActionResult> Kept(this ControllerBase controller, IActionResult answer, Func<Problem, Task<object?>> page)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(page);
        var request = controller.Request;
        if (answer is not ObjectResult { Value: Problem refused } || refused.Status == StatusCodes.Status404NotFound
            || !request.HasFormContentType || WantsJson(request)) return answer;
        var form = await request.ReadFormAsync(controller.HttpContext.RequestAborted);
        if (await page(refused with { Sent = SentForm.Fields(form) }) is not { } drawn) return answer;
        controller.Response.Headers.CacheControl = KoanWebConstants.Policies.NoStore;
        return new ObjectResult(drawn) { StatusCode = refused.Status };
    }

    /// <summary>
    /// Whether the sender reads JSON rather than pages: it sent JSON, or its <c>Accept</c> names JSON and not HTML, or it sent no form and
    /// its <c>Accept</c> names no HTML. A browser's form, and a request that asks for HTML, read pages.
    /// </summary>
    public static bool WantsJson(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.HasJsonContentType()) return true;
        var accept = request.GetTypedHeaders().Accept;
        var json = accept.Any(type => type.MediaType.Equals(KoanWebConstants.ContentTypes.ApplicationJson, StringComparison.OrdinalIgnoreCase)
                                      || type.Suffix.Equals("json", StringComparison.OrdinalIgnoreCase));
        var html = accept.Any(type => type.MediaType.Equals(Html, StringComparison.OrdinalIgnoreCase));
        if (json && !html) return true;
        return !html && !request.HasFormContentType;
    }

    private sealed class SentOn(string location) : IActionResult
    {
        public async Task ExecuteResultAsync(ActionContext context)
        {
            var request = context.HttpContext.Request;
            var onward = location;
            if (request.HasFormContentType
                && (await request.ReadFormAsync(context.HttpContext.RequestAborted))[KoanWebConstants.Form.Return].ToString() is { Length: > 0 } path
                && Safe(path))
                onward = Answers.Carried(request.PathBase.ToUriComponent() + path);
            context.HttpContext.Response.Headers.Location = onward;
            context.HttpContext.Response.StatusCode = StatusCodes.Status303SeeOther;
        }

        private static bool Safe(string path)
        {
            if (path[0] != '/' || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\') || path.Any(char.IsControl)) return false;
            var end = path.IndexOfAny(['?', '#']);
            foreach (var segment in (end < 0 ? path : path[..end]).Split('/'))
                if (segment.Replace("%2e", ".", StringComparison.OrdinalIgnoreCase) is "." or "..") return false;
            return true;
        }
    }
}
