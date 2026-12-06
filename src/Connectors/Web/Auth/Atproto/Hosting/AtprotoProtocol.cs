using System.Web;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.Data.Core;
using Koan.Web.Auth.Connector.Atproto.Infrastructure;
using Koan.Web.Auth.Connector.Atproto.Options;
using Koan.Web.Auth.Connector.Atproto.Protocol;
using Koan.Web.Auth.Connector.Atproto.Storage;
using Koan.Web.Auth.Options;
using Koan.Web.Auth.Providers;
using Koan.Web.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Auth.Connector.Atproto.Hosting;

internal sealed class AtprotoProtocol(IOptions<AtprotoOptions> settings, IHostEnvironment environment, KoanWebBaseUrl baseUrl)
    : IAuthProtocol, IAuthProtocolReadiness
{
    public string Protocol => Constants.Protocol;

    public IReadOnlyList<string> Validate(string providerId, ProviderOptions options)
    {
        var errors = new List<string>();
        if (providerId != Constants.Provider) errors.Add($"AT Protocol currently owns provider '{Constants.Provider}'; use {Constants.ProviderSection}.");
        if (!string.IsNullOrEmpty(options.ClientSecret) || !string.IsNullOrEmpty(options.Authority) ||
            !string.IsNullOrEmpty(options.AuthorizationEndpoint) || !string.IsNullOrEmpty(options.TokenEndpoint) || !string.IsNullOrEmpty(options.UserInfoEndpoint))
            errors.Add($"Remove fixed issuer, endpoint and secret settings from {Constants.ProviderSection}; AT identity discovers its issuer and this connector is a public client.");
        var configured = settings.Value;
        var development = KoanEnv.Gate.DevelopmentOnly(environment);
        if ((!development) && (configured.DevelopmentAllowedOrigins.Length > 0 || configured.DevelopmentHandles.Count > 0 || configured.DevelopmentPlcDirectory is not null || configured.DevelopmentConnectHost is not null))
            errors.Add($"{Constants.Section}:DevelopmentAllowedOrigins and DevelopmentHandles require Development; remove them outside that environment.");
        if (configured.MaximumProtocolResponseBytes is < 1024 or > 64 * 1024 * 1024 || configured.RequestTimeoutSeconds is < 1 or > 120)
            errors.Add($"{Constants.Section}:MaximumProtocolResponseBytes must be 1024..67108864 and RequestTimeoutSeconds 1..120.");
        if (configured.CachedClients < 1) errors.Add($"{Constants.Section}:CachedClients must be at least 1.");
        foreach (var origin in configured.DevelopmentAllowedOrigins)
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var parsed) || parsed.GetLeftPart(UriPartial.Authority) != origin ||
                parsed.UserInfo.Length > 0 || parsed.Scheme is not ("http" or "https"))
                errors.Add($"{Constants.Section}:DevelopmentAllowedOrigins entries must be exact HTTP(S) origins without paths or credentials.");
        var scopes = options.Scopes ?? [Constants.BaseScope];
        if (configured.DevelopmentConnectHost is { } connectHost && Uri.CheckHostName(connectHost) == UriHostNameType.Unknown)
            errors.Add($"{Constants.Section}:DevelopmentConnectHost must be a hostname or IP address without a scheme, path or port.");
        if (configured.DevelopmentPlcDirectory is { } fixturePlc &&
            (!Uri.TryCreate(fixturePlc, UriKind.Absolute, out var fixtureUri) || fixtureUri.UserInfo.Length > 0 || fixtureUri.Query.Length > 0 || fixtureUri.Fragment.Length > 0 ||
             !configured.DevelopmentAllowedOrigins.Contains(fixtureUri.GetLeftPart(UriPartial.Authority), StringComparer.Ordinal)))
            errors.Add($"{Constants.Section}:DevelopmentPlcDirectory must use an exact allowed Development origin.");
        if (!scopes.Contains(Constants.BaseScope, StringComparer.Ordinal) || scopes.Any(x => string.IsNullOrWhiteSpace(x) || x.Any(char.IsWhiteSpace)))
            errors.Add($"{Constants.ProviderSection}:Scopes must include atproto and contain one scope token per array entry.");
        if (ClientIdentityCorrection(options.ClientId, scopes, development, storeRead: false) is { } correction) errors.Add(correction);
        if (!Uri.TryCreate(configured.PlcDirectory, UriKind.Absolute, out var plc) || plc.UserInfo.Length > 0 || plc.Query.Length > 0 || plc.Fragment.Length > 0 ||
            (plc.Scheme != "https" && !(development && configured.DevelopmentAllowedOrigins.Contains(plc.GetLeftPart(UriPartial.Authority), StringComparer.Ordinal))))
            errors.Add($"{Constants.Section}:PlcDirectory must be HTTPS, or an explicitly allowed Development origin.");
        return errors;
    }

    /// <summary>
    /// WEB-0081: the client-identity check again, once the application's store has been read. Composition cannot see an
    /// accepted URL, so the check it defers for a store is decided here, after the host has started (Koan.Web reads the
    /// store as it starts), with the correction it would have given: the provider's node is misconfigured until a URL
    /// that names a client is accepted, and retried, since an accept needs no restart.
    /// </summary>
    public async ValueTask<StepVerdict?> Ready(string providerId, ProviderOptions options, IServiceProvider services)
    {
        using (AppHost.PushScope(services))
        {
            if (!Data<AtprotoSession, string>.Capabilities.ConditionalReplace)
                return StepVerdict.CouldNot(
                    AdapterReason.MissingDependency,
                    $"Koan Web Auth provider '{providerId}' keeps each AT session as a row that changes only by a conditional write, and the store elected for {nameof(AtprotoSession)} cannot replace a row conditionally.",
                    "Reference a data connector that supports conditional replacement (SQLite, PostgreSQL, SQL Server, and MongoDB do), or route AtprotoSession to one.",
                    untilChanged: true);
        }
        if (options.ClientId is null && baseUrl.CanAccept && !baseUrl.IsConfigured) await Started(services);
        var scopes = options.Scopes ?? [Constants.BaseScope];
        if (ClientIdentityCorrection(options.ClientId, scopes, KoanEnv.Gate.DevelopmentOnly(environment), storeRead: true) is not { } correction)
            return null;
        return StepVerdict.CouldNot(AdapterReason.Misconfigured,
            $"Koan Web Auth provider '{providerId}' has no client identity it can publish.", correction);
    }

    // Returns once the host has started, or is stopping without having started.
    private static async Task Started(IServiceProvider services)
    {
        if (services.GetService<IHostApplicationLifetime>() is not { } lifetime || lifetime.ApplicationStarted.IsCancellationRequested) return;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        using (lifetime.ApplicationStopping.Register(() => started.TrySetResult()))
            await started.Task.ConfigureAwait(false);
    }

    // WEB-0078: ClientId is an explicit override; without it the client-metadata URL derives from the application's base
    // URL. A configured base URL is checked here as it always was. With nothing configured, the identity derives at use
    // from the request where Koan derives the base URL; and where the application keeps an accepted URL in a store, which
    // is read after the host composes, the check waits for the store (storeRead) and then runs on what it holds.
    private string? ClientIdentityCorrection(string? configuredClientId, IReadOnlyList<string> scopes, bool development, bool storeRead)
    {
        var clientIdValue = configuredClientId ?? AtprotoClientIdentity.Derive(baseUrl.Current, scopes, development);
        if (clientIdValue is null && !baseUrl.IsConfigured && (baseUrl.DerivesFromRequests || (baseUrl.CanAccept && !storeRead))) return null;

        if (!Uri.TryCreate(clientIdValue, UriKind.Absolute, out var clientId) || clientId.UserInfo.Length != 0 || clientId.Fragment.Length != 0)
            return AtprotoClientIdentity.Correction(baseUrl.Current, baseUrl.CanAccept && !baseUrl.IsConfigured);
        if (clientId.Scheme == "https")
        {
            return !clientId.IsDefaultPort || clientId.Query.Length > 0 || !clientId.AbsolutePath.EndsWith(Constants.Metadata, StringComparison.Ordinal)
                ? $"{Constants.ProviderSection}:ClientId must be HTTPS on the default port at {Constants.Metadata} under the application's path, without a query."
                : null;
        }

        var query = HttpUtility.ParseQueryString(clientId.Query);
        return !development || clientId.Scheme != "http" || clientId.Host != "localhost" || !clientId.IsDefaultPort || clientId.AbsolutePath != "/" ||
               query.GetValues("redirect_uri")?.Length != 1 || !Uri.TryCreate(query["redirect_uri"], UriKind.Absolute, out var redirect) ||
               redirect.Scheme != "http" || !redirect.IsLoopback || redirect.Host == "localhost" || !redirect.AbsolutePath.EndsWith(Constants.Callback, StringComparison.Ordinal) ||
               redirect.Query.Length > 0 || redirect.Fragment.Length > 0 || redirect.UserInfo.Length > 0 ||
               query.GetValues("scope")?.Length != 1 || query["scope"] != string.Join(' ', scopes)
            ? $"{Constants.ProviderSection}:ClientId may use the special localhost profile only in Development, with one IP-loopback redirect_uri at {Constants.Callback} under the application's path and scope equal to the declared Scopes."
            : null;
    }
}
