namespace Koan.AI.Web.Tests.Support;

/// <summary>One server-sent event as a standard reader sees it: the <c>event:</c> field and the joined <c>data:</c>
/// lines (one leading space removed per line, per the SSE specification).</summary>
internal sealed record AiWebSseFrame(string? Event, string Data);
