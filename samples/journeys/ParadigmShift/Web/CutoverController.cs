using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Cutover;
using Microsoft.AspNetCore.Mvc;

namespace ParadigmShift.Web;

/// <summary>
/// Act 3 as two Development-only buttons over the Cutover package's own verbs: GET plans the move to the
/// "Next" source, POST runs it. The Entity, its controller, and its MCP tools are not touched.
/// </summary>
[Route("api/cutover")]
public class CutoverController(IHostEnvironment environment) : ControllerBase
{
    private const string Target = "Next";

    [HttpGet]
    public async Task<IActionResult> Plan(CancellationToken ct)
    {
        if (!KoanEnv.Gate.DevelopmentOnly(environment)) return NotFound();
        return Ok(await Data.Source(Target).PromoteToDefault().Plan(ct));
    }

    [HttpPost]
    public async Task<IActionResult> Run(CancellationToken ct)
    {
        if (!KoanEnv.Gate.DevelopmentOnly(environment)) return NotFound();
        var transition = Data.Source(Target).PromoteToDefault();
        var plan = await transition.Plan(ct);
        if (!plan.CanRun) return Conflict(plan);
        return Ok(await transition.Run(ct));
    }
}
