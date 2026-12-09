# Auth-provider playbook

Authority: [adapter standards](../../../../docs/engineering/adapter-standards.md), the auth page (`docs/initiatives/adapter-convergence/specs/auth.md`, a design record) and the code in `Koan.Web.Auth` and `src/Connectors/Web/Auth/`. Package mechanics and gates are in [data.md](data.md) and `docs/engineering/adding-a-connector.md`. Exemplars: **Google** and **Discord** (a definition and nothing else), **Microsoft** (a definition and one issuer rule), **Test** (a local simulator) and **Atproto** (a custom protocol with its own handler).

## Auth is not an adapter family

There is no backend election, no capability negotiation and no store whose mechanics Koan owns. A provider is an ASP.NET authentication scheme the user picks at sign-in. So a provider is data, not a class hierarchy, and it consumes core parts rather than defining new ones.

## What a provider is

An `AuthProviderDefinition` (`src/Koan.Web.Auth.Abstractions/Providers/AuthProviderDefinition.cs`): an id and its `ProviderOptions` defaults, built for the common case with `AuthProviderDefinition.Oidc(id, displayName, icon, authority, scopes, ...)` (or the OAuth 2 form), plus an optional `HttpProfile` and the node `Dependencies` it declares. A module registers it. `AuthSchemeSeeder` and the plan turn the definition into the ASP.NET `OpenIdConnectHandler` or `OAuthHandler<OAuthOptions>` options; the provider writes no handler. Add at most one extension point where the provider genuinely differs (Microsoft's tenant-to-issuer rule is an `IIssuerRule`); a provider with its own protocol (Atproto) implements `IAuthProtocol` with its own handler and keeps the protocol work (identity and handle resolution, pushed authorization with DPoP, client metadata, scope ceiling) in the provider.

## What a provider consumes

| Core part | Use |
|---|---|
| `AdapterNode` `auth:{id}` | one node per provider; **not** a required node, so its state shows in facts and health detail and never makes the host unready; no probe, so reach is skipped |
| `CredentialResolver`, `Secret` | client id and secret per provider; fixed-time comparison wherever a secret or verifier is checked; a secret appears in no log, fact or exception |
| `Pkce` (`Koan.Web.Auth.Infrastructure`, public) | PKCE challenge and verification, constant-time with a verifier length check; never re-implement it (the Test provider calls `Pkce.Verify`) |
| `AdapterHttp` handler, `HttpProfile` | the back-channel handler for token, userinfo and discovery calls, set as `BackchannelHttpHandler`; Atproto's user-directed fetches use the no-redirect, no-private-address profile |
| `KoanEnv.Gate` | a provider that must not exist outside development (the Test simulator, Atproto's dev origins) is gated by a `KoanMagic` or `DevelopmentOnly`, never a raw environment read |
| `BoundedMemo` | discovery documents per authority and Atproto clients per DID, leased while a request uses them |
| `AdapterFailureKind` | protocol failures (an OAuth `invalid_grant`, an SDK code) classify by code into one sign-in failure landing; never by message text |
| `AdapterWorker`, `TimeProvider` | expired pending-state and session sweeps; token and JWT time checks |

## Oracle

Derive `ProviderConformance(provider)` (`tests/Koan.Web.Auth.Tests/ProviderConformance.cs`), which is an `AdapterConformance` on the node `auth:{provider}`: `Configure` sets the provider's `ClientId` and `ClientSecret` (`Koan:Web:Auth:Providers:{provider}:...`), and `Settings` adds whatever else it needs. Because a provider reaches its identity provider only at sign-in, its node has no probe and passes the probe specs; `SecretRedaction` holds it to the secret it was handed. Add the provider's own tests for its definition, any extension point, and the sign-in flow against a deterministic server (`Koan.Web.Auth.Integration.Tests` for the pattern).
