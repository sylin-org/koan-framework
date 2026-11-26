using System.Security.Claims;
using AwesomeAssertions;
using Koan.Core.Security;
using Xunit;

namespace Koan.Security.Trust.Tests;

public sealed class AuthSubjectTests
{
    [Fact]
    public void Id_prefers_sub_claim_over_name_identifier()
    {
        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "cookie-id"),
                new Claim(AuthSubject.SubClaim, "bearer-sub"),
            },
            authenticationType: "test");
        var principal = new ClaimsPrincipal(identity);

        AuthSubject.Id(principal).Should().Be("bearer-sub");
        AuthSubject.Id(identity).Should().Be("bearer-sub");
    }

    [Fact]
    public void Id_falls_back_to_name_identifier_when_sub_is_missing_or_whitespace()
    {
        var identity = new ClaimsIdentity(
            new[]
            {
                new Claim(AuthSubject.SubClaim, "   "),
                new Claim(ClaimTypes.NameIdentifier, "cookie-id"),
            },
            authenticationType: "test");
        var principal = new ClaimsPrincipal(identity);

        AuthSubject.Id(principal).Should().Be("cookie-id");
        AuthSubject.Id(identity).Should().Be("cookie-id");
    }

    [Fact]
    public void Id_returns_null_when_principal_or_claims_are_null_or_whitespace()
    {
        AuthSubject.Id((ClaimsPrincipal?)null).Should().BeNull();
        AuthSubject.Id((ClaimsIdentity?)null).Should().BeNull();

        var blankIdentity = new ClaimsIdentity(
            new[]
            {
                new Claim(AuthSubject.SubClaim, "\t"),
                new Claim(ClaimTypes.NameIdentifier, ""),
            },
            authenticationType: "test");

        AuthSubject.Id(new ClaimsPrincipal(blankIdentity)).Should().BeNull();
        AuthSubject.Id(blankIdentity).Should().BeNull();
    }

    [Fact]
    public void AuthenticatedId_returns_null_when_unauthenticated_and_subject_when_authenticated()
    {
        var unauthenticated = new ClaimsPrincipal(
            new ClaimsIdentity(new[] { new Claim(AuthSubject.SubClaim, "anon-sub") }));

        AuthSubject.AuthenticatedId(null).Should().BeNull();
        AuthSubject.AuthenticatedId(unauthenticated).Should().BeNull();

        var authenticated = new ClaimsPrincipal(
            new ClaimsIdentity(
                new[] { new Claim(AuthSubject.SubClaim, "auth-sub") },
                authenticationType: "Bearer"));

        AuthSubject.AuthenticatedId(authenticated).Should().Be("auth-sub");
    }
}
