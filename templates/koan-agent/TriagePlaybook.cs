using Koan.AI;
using Koan.Mcp;

namespace KoanAgentApp;

[Mcp("Triage a support ticket and propose a resolution")]
public class TriagePlaybook : AiPlaybook<Ticket, string>
{
    public override async Task<string> ExecuteAsync(Ticket input, CancellationToken ct = default)
    {
        var summary = await Step("summarize",
            token => Ai.Chat($"Summarize this support ticket in one sentence:\n{input.Subject}\n{input.Body}", token),
            ct);

        var resolution = await Step("propose-resolution",
            token => Ai.Chat($"Propose a concise next action for:\n{summary}", token),
            ct);

        return resolution;
    }
}
