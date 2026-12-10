using System.Security.Claims;

namespace Koan.Canon.Web.Intake;

/// <summary>
/// The application's mapping from an admitted caller to the Canon source its arrivals carry (SEC-0044): the source a
/// <c>Keep.From</c> rule weighs. A request does not name its own authority, so the HTTP intake ignores any origin a
/// request states and asks this mapping instead; with no mapping registered, an HTTP arrival carries no source.
/// Register one as a singleton: <c>services.AddSingleton&lt;ICanonSourceMapping, MySources&gt;()</c>.
/// </summary>
public interface ICanonSourceMapping
{
    /// <summary>The source <paramref name="caller"/> speaks for, or null when it speaks for none.</summary>
    string? SourceOf(ClaimsPrincipal caller);
}
