using System.Text.Json.Nodes;
using Koan.Data.Core.Commands;
using Koan.Web.Controllers;
using Koan.Web.Forms.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Web.Forms.Services;

internal sealed class SentFormWriteReader : IFormWriteReader
{
    public async Task<(JsonObject? Words, Reason? Unfit)> ReadAsync(HttpContext httpContext, EntityOperation operation, CancellationToken ct)
    {
        var form = await httpContext.Request.ReadFormAsync(ct).ConfigureAwait(false);
        var options = httpContext.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        return SentForm.Words(form, operation, options);
    }
}
