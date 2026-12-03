using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Web.Auth.Infrastructure;
using Microsoft.AspNetCore.WebUtilities;
using Xunit;

namespace Koan.Web.Auth.Integration.Tests;

/// <summary>
/// The Test provider's authorization code is bound to the redirect_uri it was issued for (RFC 6749 4.1.3) and is
/// redeemed once: a redemption at another redirect_uri, or a second redemption, is <c>invalid_grant</c>.
/// </summary>
public sealed class TestProviderCodeSpec
{
    private const string Verifier = "a-pkce-verifier-of-forty-three-or-more-characters-0123";

    [Fact]
    public async Task A_code_redeemed_at_another_redirect_uri_is_invalid_grant()
    {
        await using var app = await FailureLandingSpec.Start(new());
        using var client = app.NewClient();
        var redirect = $"{client.BaseAddress!.GetLeftPart(UriPartial.Authority)}/auth/test/callback";

        var code = await Code(client, redirect);

        using var other = await Redeem(client, code, redirect.Replace("/auth/test/", "/auth/other/", StringComparison.Ordinal));
        other.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await other.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("invalid_grant");
    }

    [Fact]
    public async Task A_code_is_redeemed_once()
    {
        await using var app = await FailureLandingSpec.Start(new());
        using var client = app.NewClient();
        var redirect = $"{client.BaseAddress!.GetLeftPart(UriPartial.Authority)}/auth/test/callback";

        var code = await Code(client, redirect);

        using var first = await Redeem(client, code, redirect);
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        using var second = await Redeem(client, code, redirect);
        second.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("invalid_grant");
    }

    private static async Task<string> Code(HttpClient client, string redirect)
    {
        var url = QueryHelpers.AddQueryString("/.testoauth/authorize", new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["client_id"] = "test-client", ["redirect_uri"] = redirect, ["state"] = "s",
            ["code_challenge"] = Pkce.Challenge(Verifier), ["code_challenge_method"] = Pkce.MethodS256,
        });
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", "_tp_user=" + Uri.EscapeDataString("alice|alice@example.com"));
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var location = response.Headers.Location!.OriginalString;
        return QueryHelpers.ParseQuery(location[location.IndexOf('?')..])["code"].ToString();
    }

    private static Task<HttpResponseMessage> Redeem(HttpClient client, string code, string redirect)
        => client.PostAsync("/.testoauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirect,
            ["client_id"] = "test-client", ["client_secret"] = "test-secret", ["code_verifier"] = Verifier,
        }), TestContext.Current.CancellationToken);
}
