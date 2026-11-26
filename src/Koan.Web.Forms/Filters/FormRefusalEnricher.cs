using Koan.Web.Controllers;
using Koan.Web.Forms.Controllers;
using Microsoft.AspNetCore.Http;

namespace Koan.Web.Forms.Filters;

internal sealed class FormRefusalEnricher : IFormRefusalEnricher
{
    public async Task<Problem> EnrichAsync(HttpContext httpContext, Problem problem, CancellationToken ct)
    {
        if (!httpContext.Request.HasFormContentType) return problem;
        try
        {
            var form = await httpContext.Request.ReadFormAsync(ct).ConfigureAwait(false);
            return problem with { Sent = SentForm.Fields(form) };
        }
        catch (Exception unread) when (unread is InvalidDataException or BadHttpRequestException)
        {
            return problem;
        }
    }
}
