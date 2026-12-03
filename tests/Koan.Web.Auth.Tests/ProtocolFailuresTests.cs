using AwesomeAssertions;
using Koan.Core.Failures;
using Koan.Web.Auth.Infrastructure;
using Koan.Web.Auth.Options;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Xunit;

namespace Koan.Web.Auth.Tests;

/// <summary>The one protocol failure map: codes and exceptions to kinds, kinds to what the person signing in is told.</summary>
public sealed class ProtocolFailuresTests
{
    [Theory]
    [InlineData("access_denied", AdapterFailureKind.Forbidden, SignInFailure.AccessDenied)]
    [InlineData("invalid_request", AdapterFailureKind.InvalidRequest, SignInFailure.Failed)]
    [InlineData("unauthorized_client", AdapterFailureKind.InvalidRequest, SignInFailure.Failed)]
    [InlineData("invalid_scope", AdapterFailureKind.InvalidRequest, SignInFailure.Failed)]
    [InlineData("invalid_dpop_proof", AdapterFailureKind.InvalidRequest, SignInFailure.Failed)]
    [InlineData("invalid_client", AdapterFailureKind.Unauthenticated, SignInFailure.Failed)]
    [InlineData("invalid_grant", AdapterFailureKind.Unauthenticated, SignInFailure.Failed)]
    [InlineData("server_error", AdapterFailureKind.Overloaded, SignInFailure.ProviderUnreachable)]
    [InlineData(" Temporarily_Unavailable ", AdapterFailureKind.Overloaded, SignInFailure.ProviderUnreachable)]
    [InlineData("made_up", AdapterFailureKind.Unknown, SignInFailure.Failed)]
    public void A_protocol_code_has_one_kind_and_one_sign_in_failure(string code, AdapterFailureKind kind, SignInFailure failure)
    {
        var meaning = ProtocolFailures.Map.Classify(code);

        meaning.Kind.Should().Be(kind);
        ProtocolFailures.SignIn(meaning.Kind).Should().Be(failure);
    }

    [Fact]
    public void A_rejected_grant_is_named_over_its_kind()
        => ProtocolFailures.Map.Classify("invalid_grant").FamilyKind.Should().Be(ProtocolFailureKind.GrantRejected);

    public static TheoryData<Exception, AdapterFailureKind> Exceptions => new()
    {
        { Coded(new AuthenticationFailureException("refused"), "access_denied"), AdapterFailureKind.Forbidden },
        { Coded(new OpenIdConnectProtocolException("busy"), "temporarily_unavailable"), AdapterFailureKind.Overloaded },
        { new HttpRequestException("refused"), AdapterFailureKind.Unreachable },
        { new TaskCanceledException("slow", new TimeoutException()), AdapterFailureKind.Timeout },
        { new InvalidOperationException("wrapped", new AdapterFailureException(AdapterFailureKind.RateLimited, "429", false, "limited")), AdapterFailureKind.RateLimited },
        { new AuthenticationFailureException("Correlation failed."), AdapterFailureKind.Unknown },
        { new InvalidOperationException("other"), AdapterFailureKind.Unknown },
    };

    [Theory]
    [MemberData(nameof(Exceptions))]
    public void A_failed_exchange_is_classified_by_its_code_its_type_or_its_own_meaning(Exception failure, AdapterFailureKind kind)
        => ProtocolFailures.Classify(failure).Kind.Should().Be(kind);

    [Theory]
    [InlineData(AdapterFailureKind.Forbidden, SignInFailure.AccessDenied)]
    [InlineData(AdapterFailureKind.Unreachable, SignInFailure.ProviderUnreachable)]
    [InlineData(AdapterFailureKind.Timeout, SignInFailure.ProviderUnreachable)]
    [InlineData(AdapterFailureKind.RateLimited, SignInFailure.ProviderUnreachable)]
    [InlineData(AdapterFailureKind.Overloaded, SignInFailure.ProviderUnreachable)]
    [InlineData(AdapterFailureKind.InvalidResponse, SignInFailure.ProviderUnreachable)]
    [InlineData(AdapterFailureKind.Transient, SignInFailure.ProviderUnreachable)]
    [InlineData(AdapterFailureKind.Unauthenticated, SignInFailure.Failed)]
    [InlineData(AdapterFailureKind.InvalidRequest, SignInFailure.Failed)]
    [InlineData(AdapterFailureKind.NotFound, SignInFailure.Failed)]
    [InlineData(AdapterFailureKind.Conflict, SignInFailure.Failed)]
    [InlineData(AdapterFailureKind.Unknown, SignInFailure.HandleUnresolved)]
    public void Each_kind_has_one_sign_in_failure(AdapterFailureKind kind, SignInFailure failure)
        => ProtocolFailures.SignIn(kind, unknown: SignInFailure.HandleUnresolved).Should().Be(failure);

    [Fact]
    public void A_connector_adds_its_sdk_codes_as_data_and_keeps_the_protocol_codes()
    {
        var map = ProtocolFailures.With<SdkException>(error => [error.Code], ("metadata_missing", AdapterFailureKind.NotFound));

        ProtocolFailures.Classify(new SdkException("metadata_missing"), map).Kind.Should().Be(AdapterFailureKind.NotFound);
        ProtocolFailures.Classify(new Exception("refresh", new SdkException("invalid_grant")), map).FamilyKind
            .Should().Be(ProtocolFailureKind.GrantRejected);
        ProtocolFailures.Classify(new HttpRequestException("refused"), map).Kind.Should().Be(AdapterFailureKind.Unreachable);
        ProtocolFailures.Classify(new SdkException("metadata_missing")).Kind.Should().Be(AdapterFailureKind.Unknown,
            "the protocol map itself knows no SDK's codes");
    }

    [Theory]
    [InlineData("temporarily_unavailable", "provider_unreachable")]
    [InlineData("invalid_grant", "sign_in_failed")]
    public async Task A_seeded_scheme_s_remote_failure_lands_with_what_the_map_makes_of_it(string code, string landed)
    {
        var services = new ServiceCollection()
            .AddSingleton(Microsoft.Extensions.Options.Options.Create(new AuthOptions { ReturnUrl = new ReturnUrlOptions { FailurePath = "/sign-in" } }))
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var scheme = new AuthenticationScheme("test", null, typeof(OAuthHandler<OAuthOptions>));
        var context = new RemoteFailureContext(http, scheme, new OAuthOptions(), Coded(new AuthenticationFailureException("failed"), code));

        await SignInFailureReturn.Remote(context);

        http.Response.Headers.Location.ToString().Should().Be($"/sign-in?error={landed}");
    }

    private static Exception Coded(Exception failure, string code)
    {
        failure.Data["error"] = code;
        return failure;
    }

    private sealed class SdkException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }
}
