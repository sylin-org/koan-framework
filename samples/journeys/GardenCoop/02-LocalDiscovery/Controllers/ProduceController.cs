using GardenCoop.Infrastructure;
using GardenCoop.Models;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace GardenCoop.Controllers;

/// <summary>The cooperative harvest is available through the conventional Entity HTTP surface.</summary>
[Route(GardenApiRoutes.Produce)]
public sealed class ProduceController : EntityController<Produce>
{
    // ProduceSearchController owns /api/garden/produce/search with the chapter's flat Hit contract.
    [NonAction]
    public override Task<IActionResult> Search(string? q, int topK = 10, double? minScore = null, CancellationToken ct = default)
        => base.Search(q, topK, minScore, ct);
}
