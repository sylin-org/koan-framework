using Koan.Data.Core;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using SnapVault.Models;
using SnapVault.Services.AI;

namespace SnapVault.Controllers;

/// <summary>
/// Read-only projection of the shared, seeded analysis-style library ordered for the application UI.
/// </summary>
[Route("api/analysis-styles")]
[Pagination(Mode = PaginationMode.Off)]
public sealed class AnalysisStylesController : EntityReadController<AnalysisStyle>
{
    [HttpGet("active")]
    public async Task<ActionResult<IEnumerable<AnalysisStyleDefinition>>> GetActive(CancellationToken ct = default)
    {
        var styles = await AnalysisStyle.Query(s => s.IsActive, ct);
        var definitions = styles
            .OrderBy(static s => s.Priority)
            .Select(static s => new AnalysisStyleDefinition(
                Id: s.Id,
                Label: s.Name,
                Icon: s.Icon,
                Description: s.Description,
                Priority: s.Priority))
            .ToList();
        return Ok(definitions);
    }
}
