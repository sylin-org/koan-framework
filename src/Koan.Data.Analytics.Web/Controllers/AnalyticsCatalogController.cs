using System.ComponentModel;
using System.Text.Json;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Analytics;
using Koan.Data.Analytics.Runtime;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;


namespace Koan.Data.Analytics.Web.Controllers;

/// <summary>
/// The catalog and agent door: declared analytics questions served over HTTP and projected to MCP
/// via <see cref="ToolAttribute"/> (ARCH-0141) with zero MCP package coupling.
/// </summary>
[ApiController]
[Route("analytics")]
public sealed class AnalyticsCatalogController : ControllerBase
{
    [HttpGet("catalog")]
    [Tool(Name = "analytics_list_questions")]
    [Description("List the analytics questions this application has declared, with each question's measure, grouping, and bounds.")]
    public async Task<IActionResult> Catalog(CancellationToken cancellationToken = default)
    {
        // A question whose Entity the gate refuses to this caller is absent from the catalog.
        var admitted = new List<AnalyticsQuestion>();
        foreach (var question in AnalyticsCatalog.All())
            if ((await AnalyticsAdmission.Admit(HttpContext, question.EntityType, EntityAuthorizeActions.Read, cancellationToken)).Refused is null)
                admitted.Add(question);

        var entries = admitted
            .Select(static question => new
            {
                question.Name,
                Entity = question.EntityType.Name,
                question.MeasureKind,
                MeasureMember = question.MeasureMember,
                GroupMember = question.GroupMember,
                Materialized = question.Projection is not null,
                question.RowCap,
                Links = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["recipes"] = $"/analytics/{question.EntityType.Name}/recipes",
                    ["results"] = $"/analytics/{question.EntityType.Name}/{question.Name}"
                }
            }).ToArray();
        return Ok(new { Count = entries.Length, Questions = entries });
    }

    [HttpGet("ask/{name}")]
    [Tool(Name = "analytics_ask")]
    [Description("Run a declared analytics question by name and receive the answer with its provenance (engine, age, bounds).")]
    public async Task<IActionResult> Ask(
        string name,
        [FromQuery] int? rowCap = null,
        [FromQuery] string? parametersJson = null,
        CancellationToken cancellationToken = default)
    {
        if (!AnalyticsCatalog.TryGet(name, out var question))
        {
            AnalyticsGapLog.Record(name);
            return NotFound(UnknownQuestion(name));
        }

        var read = await AnalyticsAdmission.Admit(HttpContext, question.EntityType, EntityAuthorizeActions.Read, cancellationToken);
        if (read.Refused is { } refused) return this.Refused(refused);
        var scopeFilter = read.Rows;

        var (error, bound) = BindParameters(parametersJson);
        if (error is not null)
            return BadRequest(new { Error = "invalid-parameters", Message = error });

        // A declared CapRowsAt bound is a ceiling a caller may only tighten, never widen or disable. A question that
        // declares none (RowCap 0) has the configured option ceiling, which a caller may also only tighten.
        var optionCeiling = Math.Min(
            HttpContext.RequestServices.GetRequiredService<IOptions<AnalyticsOptions>>().Value.RowCap,
            global::Koan.Data.Analytics.Infrastructure.Constants.MaximumRowCap);
        var ceiling = question.RowCap > 0 ? question.RowCap : optionCeiling;
        var effectiveCap = rowCap is > 0 ? Math.Min(rowCap.Value, ceiling) : question.RowCap;

        var answer = await question.Execute(
            HttpContext.RequestServices,
            effectiveCap,
            bound ?? new Dictionary<string, object?>(StringComparer.Ordinal),
            scopeFilter is null ? null : new AnalyticsAskOptions { Filter = scopeFilter },
            cancellationToken);
        return Ok(answer);
    }

    [HttpGet("facets/{name}")]
    [Tool(Name = "analytics_facets")]
    [Description("Distinct values of one materialized analytics column with counts, or movement since a watermark.")]
    public async Task<IActionResult> Facets(
        string name,
        [FromQuery] string by,
        [FromQuery] string? since = null,
        [FromQuery] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (!AnalyticsCatalog.TryGet(name, out var question))
        {
            AnalyticsGapLog.Record(name);
            return NotFound(UnknownQuestion(name));
        }

        var read = await AnalyticsAdmission.Admit(HttpContext, question.EntityType, EntityAuthorizeActions.Read, cancellationToken);
        if (read.Refused is { } refused) return this.Refused(refused);
        var scopeFilter = read.Rows;

        try
        {
            return Ok(await AnalyticsExecution.ReadFacets(name, by, since, limit, cancellationToken, scopeFilter));
        }
        catch (NotSupportedException refusal)
        {
            return BadRequest(new { Error = "facets-refused", Message = refusal.Message });
        }
    }

    [HttpGet("delta/{name}")]
    [Tool(Name = "analytics_delta")]
    [Description("Rows a materialization wrote after a watermark, plus the next watermark for incremental consumption.")]
    public async Task<IActionResult> Delta(
        string name,
        [FromQuery] string? since = null,
        [FromQuery] int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (!AnalyticsCatalog.TryGet(name, out var question))
        {
            AnalyticsGapLog.Record(name);
            return NotFound(UnknownQuestion(name));
        }

        var read = await AnalyticsAdmission.Admit(HttpContext, question.EntityType, EntityAuthorizeActions.Read, cancellationToken);
        if (read.Refused is { } refused) return this.Refused(refused);
        var scopeFilter = read.Rows;

        try
        {
            return Ok(await AnalyticsExecution.ReadDelta(name, since, limit, cancellationToken, scopeFilter));
        }
        catch (NotSupportedException refusal)
        {
            return BadRequest(new { Error = "delta-refused", Message = refusal.Message });
        }
    }

    [HttpGet("explain/{name}")]
    [Tool(Name = "analytics_explain")]
    [Description("Explain what a declared analytics question would do — serve, compute, or refuse — without executing it.")]
    public async Task<IActionResult> Explain(
        string name,
        [FromQuery] string? parametersJson = null,
        CancellationToken cancellationToken = default)
    {
        if (!AnalyticsCatalog.TryGet(name, out var question))
        {
            AnalyticsGapLog.Record(name);
            return NotFound(UnknownQuestion(name));
        }

        var read = await AnalyticsAdmission.Admit(HttpContext, question.EntityType, EntityAuthorizeActions.Read, cancellationToken);
        if (read.Refused is { } refused) return this.Refused(refused);
        var scopeFilter = read.Rows;

        var (error, values) = BindParameters(parametersJson);
        if (error is not null)
            return BadRequest(new { Error = "invalid-parameters", Message = error });

        return Ok(await question.Explain(HttpContext.RequestServices, values, scopeFilter, cancellationToken));
    }

    [HttpGet("history/{name}")]
    [Tool(Name = "analytics_history")]
    [Description("A materialized question's refresh ledger, newest first.")]
    public async Task<IActionResult> History(
        string name,
        [FromQuery] int take = 20,
        CancellationToken cancellationToken = default)
    {
        if (!AnalyticsCatalog.TryGet(name, out var question))
        {
            AnalyticsGapLog.Record(name);
            return NotFound(UnknownQuestion(name));
        }

        var read = await AnalyticsAdmission.Admit(HttpContext, question.EntityType, EntityAuthorizeActions.Read, cancellationToken);
        if (read.Refused is { } refused) return this.Refused(refused);
        var scopeFilter = read.Rows;

        if (question.Projection is null)
            return BadRequest(new { Error = "not-materialized", Message = $"Question '{name}' is an on-demand question; it has never refreshed and never will." });

        try
        {
            return Ok(await AnalyticsExecution.ReadHistory(name, take, cancellationToken, scopeFilter));
        }
        catch (NotSupportedException refusal)
        {
            return BadRequest(new { Error = "history-refused", Message = refusal.Message });
        }
    }

    [HttpGet("shape/{name}")]
    [Tool(Name = "analytics_shape")]
    [Description("A declared analytics question's answer shape — output columns, parameters, bounds, and materialization posture.")]
    public async Task<IActionResult> Shape(string name, CancellationToken cancellationToken = default)
    {
        if (!AnalyticsCatalog.TryGet(name, out var question))
        {
            AnalyticsGapLog.Record(name);
            return NotFound(UnknownQuestion(name));
        }

        var read = await AnalyticsAdmission.Admit(HttpContext, question.EntityType, EntityAuthorizeActions.Read, cancellationToken);
        if (read.Refused is { } refused) return this.Refused(refused);

        return Ok(Analytics.Shape(name));
    }

    private static object UnknownQuestion(string name) => new
    {
        Error = "unknown-question",
        Message = $"No analytics question named '{name}' is declared. This tool only answers declared questions.",
        Catalog = AnalyticsCatalog.Names()
    };

    private static (string? Error, IReadOnlyDictionary<string, object?>? Values) BindParameters(string? parametersJson)
    {
        if (string.IsNullOrWhiteSpace(parametersJson))
            return (null, null);
        try
        {
            using var document = JsonDocument.Parse(parametersJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return ("parameters must be a JSON object of { name: value }.", null);
            var bound = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                bound[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => property.Value.GetDouble(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null => null,
                    _ => property.Value.GetRawText()
                };
            }
            return (null, bound);
        }
        catch (JsonException error)
        {
            return (error.Message, null);
        }
    }
}
