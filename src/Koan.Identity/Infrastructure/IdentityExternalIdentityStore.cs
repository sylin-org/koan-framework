using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Koan.Core.Security;
using Koan.Identity.Impersonation;
using Koan.Identity.Management;
using Koan.Web.Auth.Domain;

namespace Koan.Identity.Infrastructure;

/// <summary>
/// SEC-0007, SEC-0040 — the durable <see cref="IExternalIdentityStore"/> backed by <see cref="ExternalIdentityLink"/>.
/// Web Auth hands it every verified login at the callback, before the cookie is signed in: <see cref="Link"/> makes the
/// login arrive as the person it is bound to, made on first sight, with the email the userinfo carries; <see cref="Bind"/>
/// binds it to the signed-in person instead. So the sign-in that follows finds its person, and no stray person is made.
/// </summary>
internal sealed class IdentityExternalIdentityStore : IExternalIdentityStore
{
    internal const string ReconciledItemKey = "koan.identity.reconciled";

    internal sealed record ReconciledExternalLogin(string? Provider, string PersonId);

    private readonly IIdentityReconciler _reconciler;
    private readonly IdentityLinkService _links;
    private readonly IHttpContextAccessor? _httpContextAccessor;

    public IdentityExternalIdentityStore(
        IIdentityReconciler reconciler,
        IdentityLinkService links,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        _reconciler = reconciler;
        _links = links;
        _httpContextAccessor = httpContextAccessor;
    }

    public async Task<IReadOnlyList<ExternalIdentity>> GetByUser(string userId, CancellationToken ct = default)
        => (await _links.ForPerson(userId, ct).ConfigureAwait(false)).Select(Map).ToList();

    public async Task Link(ExternalIdentity identity, CancellationToken ct = default)
    {
        // On one OAuth/OIDC sign-in this fires before IdentityAuthFlowHandler.OnSignIn — both reconcile the same login,
        // sequentially within the request, so we memoize the resolved person on HttpContext.Items for OnSignIn to reuse
        // without running a duplicate ReconcileAsync round-trip. This path carries the full userinfo JSON (incl. email),
        // so on OAuth2 — where the cookie identity does NOT carry an email claim — Link() is the de-facto email source;
        // the handler covers OIDC and email-stamping providers.
        var person = await _reconciler.ReconcileAsync(ClaimsFrom(identity), ct).ConfigureAwait(false);
        if (_httpContextAccessor?.HttpContext is { } httpContext)
        {
            httpContext.Items[ReconciledItemKey] = new ReconciledExternalLogin(identity.Provider, person.Id);
        }
    }

    public async Task<BindOutcome> Bind(ClaimsPrincipal signedIn, ExternalIdentity identity, CancellationToken ct = default)
    {
        // SEC-0007 D8: an operator acting as the person never binds a login of their own to them.
        if (ImpersonationClaims.IsImpersonating(signedIn)) return BindOutcome.NotThePerson;
        var person = AuthSubject.Id(signedIn);
        if (string.IsNullOrEmpty(person)) return BindOutcome.NotThePerson;
        var outcome = await _links.Bind(person, identity.Provider, SubjectOf(identity), identity.ClaimsJson, ct).ConfigureAwait(false);
        // The bound login now arrives as the person, carrying what its userinfo says, as a sign-in with it would.
        if (outcome == BindOutcome.Bound)
            await _reconciler.ReconcileAsync(ClaimsFrom(identity), ct).ConfigureAwait(false);
        return outcome;
    }

    private static ExternalIdentity Map(ExternalIdentityLink l) => new()
    {
        Provider = l.Provider,
        ProviderKeyHash = l.ProviderKeyHash,
        ClaimsJson = l.ClaimsJson,
        CreatedUtc = l.CreatedAt,
    };

    private static string SubjectOf(ExternalIdentity identity)
        => string.IsNullOrEmpty(identity.Subject)
            ? throw new ArgumentException("A login arriving from a sign-in carries its provider's subject.", nameof(identity))
            : identity.Subject;

    private static IdentityClaims ClaimsFrom(ExternalIdentity identity)
    {
        string? name = null, picture = null, email = null;
        var emailVerified = false;
        if (!string.IsNullOrWhiteSpace(identity.ClaimsJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(identity.ClaimsJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = doc.RootElement;
                    name = GetOptionalString(root, "name") ?? GetOptionalString(root, "username");
                    picture = GetOptionalString(root, "picture") ?? GetOptionalString(root, "avatar");
                    email = GetOptionalString(root, "email");
                    emailVerified = GetOptionalBool(root, "email_verified");
                }
            }
            catch
            {
                // Best-effort claims parse — a malformed userinfo blob still links the identity.
            }
        }
        return new IdentityClaims(SubjectOf(identity), name, picture, email, emailVerified, identity.Provider, identity.ClaimsJson);
    }

    private static string? GetOptionalString(JsonElement obj, string propertyName)
        => obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool GetOptionalBool(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop))
            return false;

        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(prop.GetString(), out var parsed) && parsed,
            _ => false,
        };
    }
}
