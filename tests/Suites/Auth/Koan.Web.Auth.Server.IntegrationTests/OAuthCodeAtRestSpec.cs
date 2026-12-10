using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Web.Auth.Server.Protocol;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;

namespace Koan.Web.Auth.Server.IntegrationTests;

/// <summary>
/// SEC-0033 — what the authorization server keeps and re-reads. A code is stored as its hash, never raw, as a refresh token
/// is; and the client is read again when a code is redeemed and when a refresh token is spent, so removing a client ends
/// what it was issued.
/// </summary>
[Collection(AuthServerHostCollection.Name)]
public sealed class OAuthCodeAtRestSpec : IClassFixture<OAuthFlowFixture>
{
    private readonly OAuthFlowFixture _fx;
    public OAuthCodeAtRestSpec(OAuthFlowFixture fx) => _fx = fx;

    private static CancellationToken Ct => new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token;
    private string Resource => $"{_fx.BaseUrl}/mcp";
    private const string Redirect = "http://127.0.0.1:7788/cb";

    private static string? QueryParam(string url, string key)
    {
        var i = url.IndexOf('?');
        return i < 0 ? null : QueryHelpers.ParseQuery(url[(i + 1)..]).TryGetValue(key, out var v) ? v.ToString() : null;
    }

    private static Task<OAuthClient> RegisterClient(string clientId)
        => new OAuthClient { Id = clientId, ClientName = "At Rest Client", RedirectUris = new() { Redirect }, CreatedUtc = DateTimeOffset.UtcNow }.Save(Ct);

    /// <summary>signin, authorize, approve: answers the raw code the client was handed and its PKCE verifier.</summary>
    private async Task<(string Code, string Verifier)> Approved(HttpClient client, string clientId)
    {
        var verifier = OpaqueToken.New(32);
        (await client.GetAsync("/test/signin", Ct)).EnsureSuccessStatusCode();
        var authorize = await client.GetAsync(QueryHelpers.AddQueryString("/oauth/authorize", new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = Redirect,
            ["code_challenge"] = Koan.Web.Auth.Infrastructure.Pkce.Challenge(verifier),
            ["code_challenge_method"] = "S256",
            ["scope"] = "mcp.read",
            ["resource"] = Resource,
        }), Ct);
        authorize.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var rid = QueryParam(authorize.Headers.Location!.ToString(), "rid");

        using var approve = new HttpRequestMessage(HttpMethod.Post, $"/oauth/request/{rid}/approve");
        approve.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        var approved = await client.SendAsync(approve, Ct);
        using var doc = JsonDocument.Parse(await approved.Content.ReadAsStringAsync(Ct));
        return (QueryParam(doc.RootElement.GetProperty("redirect").GetString()!, "code")!, verifier);
    }

    private Task<HttpResponseMessage> Redeem(HttpClient client, string clientId, string code, string verifier)
        => client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = Redirect,
            ["client_id"] = clientId,
            ["code_verifier"] = verifier,
        }), Ct);

    [Fact(DisplayName = "An authorization code is stored as its hash: the raw code names no row")]
    public async Task Authorization_code_is_stored_hashed()
    {
        await RegisterClient("at-rest-code");
        using var client = _fx.NewClient();
        var (code, verifier) = await Approved(client, "at-rest-code");

        (await AuthorizationCode.Get(code, Ct)).Should().BeNull("the raw code is never a row id");
        (await AuthorizationCode.Get(OAuthGrants.HashToken(code), Ct)).Should().NotBeNull();
        (await Redeem(client, "at-rest-code", code, verifier)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact(DisplayName = "A device code is stored as its hash: the raw code names no row, and still exchanges")]
    public async Task Device_code_is_stored_hashed()
    {
        await new OAuthClient { Id = "at-rest-device", ClientName = "At Rest Device", GrantTypes = [OAuthGrantTypes.DeviceCode], CreatedUtc = DateTimeOffset.UtcNow }.Save(Ct);
        using var device = _fx.NewClient();
        var (deviceCode, userCode) = await OAuthTestFlows.StartDevice(device, "", "at-rest-device", Resource);

        (await DeviceCode.Get(deviceCode, Ct)).Should().BeNull("the raw device_code is never a row id");
        (await DeviceCode.Get(OAuthGrants.HashToken(deviceCode), Ct)).Should().NotBeNull();

        using var user = _fx.NewClient();
        (await user.GetAsync("/test/signin", Ct)).EnsureSuccessStatusCode();
        using var approve = new HttpRequestMessage(HttpMethod.Post, $"/oauth/request/{userCode}/approve");
        approve.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        (await user.SendAsync(approve, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await OAuthTestFlows.PollForToken(device, "", "at-rest-device", deviceCode)).Should().NotBeNullOrEmpty();
    }

    [Fact(DisplayName = "A client removed after approval redeems no code")]
    public async Task Removed_client_redeems_no_code()
    {
        var registered = await RegisterClient("at-rest-gone-code");
        using var client = _fx.NewClient();
        var (code, verifier) = await Approved(client, "at-rest-gone-code");
        (await registered.Remove(Ct)).Should().BeTrue();

        var redeemed = await Redeem(client, "at-rest-gone-code", code, verifier);
        redeemed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await redeemed.Content.ReadAsStringAsync(Ct)).Should().Contain("invalid_client");
        (await AuthorizationCode.Get(OAuthGrants.HashToken(code), Ct)).Should().NotBeNull("a refused redemption does not spend the code");
    }

    [Fact(DisplayName = "A client removed after issue ends its refresh families at the next refresh")]
    public async Task Removed_client_ends_its_refresh_family()
    {
        var registered = await RegisterClient("at-rest-gone-refresh");
        using var client = _fx.NewClient();
        var (code, verifier) = await Approved(client, "at-rest-gone-refresh");
        var redeemed = await Redeem(client, "at-rest-gone-refresh", code, verifier);
        redeemed.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await redeemed.Content.ReadAsStringAsync(Ct));
        var refresh = doc.RootElement.GetProperty("refresh_token").GetString()!;
        (await registered.Remove(Ct)).Should().BeTrue();

        var refreshed = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refresh,
            ["client_id"] = "at-rest-gone-refresh",
        }), Ct);
        refreshed.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refreshed.Content.ReadAsStringAsync(Ct)).Should().Contain("invalid_client");
    }
}
