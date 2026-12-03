namespace Koan.Web.Auth.Connector.Test.Options;

public sealed class TestProviderOptions
{
    public const string SectionPath = "Koan:Web:Auth:TestProvider";
    // Opt-in outside Development, where the simulator is on by default; Production also needs the magic unlocked
    // (TestProviderGate).
    public bool Enabled { get; init; } = false;
    public string ClientId { get; init; } = "test-client";
    public string ClientSecret { get; init; } = "test-secret";
    public string[] AllowedRedirectUris { get; init; } = [];

    // Caps and DX knobs
    public int MaxRoles { get; init; } = 256;
    public int MaxPermissions { get; init; } = 1024;
    public int MaxCustomClaimTypes { get; init; } = 64;
    public int MaxValuesPerClaimType { get; init; } = 32;

    // JWT Token Configuration
    public bool UseJwtTokens { get; set; } = false;
    public string JwtIssuer { get; set; } = "koan-test-provider";
    public string JwtAudience { get; set; } = "koan-test-client";
    public int JwtExpirationMinutes { get; init; } = 60;

    // Client Credentials Support
    public bool EnableClientCredentials { get; set; } = false;
    public Dictionary<string, ClientCredentialsClient> RegisteredClients { get; init; } = new();
    public string[] AllowedScopes { get; set; } = [];
}
