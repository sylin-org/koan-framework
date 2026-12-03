# AT Protocol connector mechanics

Web Auth owns provider election, return URL policy, sign-in contributors, cookies
and external identity management. This connector implements `IAuthProtocol` and
registers the ordinary named ASP.NET scheme `atproto` plus its metadata controller
through one `AtprotoAuthModule`. No AT branch is added to the generic controller.

The native dependency is CarpaNet.OAuth/CarpaNet 1.1.0-alpha.5, whose package NuSpec
names source commit `a24d54bf6a9ce3bbf7c1961d37ab099abe1d1a65`. The SDK supplies
identity parsing/resolution, PKCE, PAR, token exchange, DPoP key generation/proofs,
nonce storage and token refresh. The adapter adds the checks
and lifecycle required to fit the AT profile to ASP.NET sign-in.

DNS TXT resolution uses maintained DnsClient 1.8.0 over TCP via the SDK resolver
hook, with matching answer names; the SDK's raw UDP parser is not used. Revocation
uses SDK DPoP proof generation and nonce state, includes the required client_id,
checks the provider response and retains local state on failure. This corrects
the pinned SDK's best-effort revoke method, which otherwise hides rejection.
The adapter rejects SDK non-PAR fallback and enforces the configured permission
ceiling on both staged token responses and restored/refreshed sessions. Callback
grants must additionally contain every exact scope in the protected request;
downscoped grants are rejected before either durable or cached session replacement.
An ordinary default challenge reuses an existing broader durable scope set only
after the same DID/PDS/issuer/client and current declared ceiling validate;
explicit scope challenges retain their exact requested set.

The client identity is `Providers:atproto:ClientId` when configured, else it is
derived at use from the application's base URL (WEB-0078, WEB-0081):
`Koan:Web:ApplicationUrl` when set, else the URL the application accepted, else,
where Koan derives the base URL from requests (Development, Staging/Test with a
notice, Production under the application's `DerivesUntilAccepted`), the current
request's. An https base on the default port yields
`{base}/auth/atproto/client-metadata.json`; on another port it yields no identity, because
the AT Protocol's `client_id` carries no port and a provider's fetch of it refuses one. A
loopback http base yields the localhost profile in Development only. A challenge,
handle-first or server-first, reads the identity once and uses it for the pushed
request, its `redirect_uri` and the authorization URL. The callback reads the
identity current at the callback and uses it for the code exchange and the session
it saves, so a sign-in in flight across an accept fails closed at its callback (the
code was issued to the previous identity) and the person signs in again. Restored clients are cached per DID together
with the identity they were built for; a cached client built for another identity is disposed and rebuilt.

The identity is checked at composition. A configured base URL is checked there as
it always was. With nothing configured, the check passes when Koan derives the base
URL from requests, and, when the application registers an `IApplicationUrlStore`,
it waits for the store: the provider node's readiness (`AtprotoProtocol.Ready`, an
`IAuthProtocolReadiness` the `auth.scheme` step asks) runs it once the host has started,
on the URL the store held, and a provider with no identity it can publish is
unavailable as misconfigured, with the same correction, and retried, so a later accept
brings it up with no restart. The host starts either way. A stored value Koan.Web does
not use here (http loopback kept from Development, started in Production) is nothing
held: without `DerivesUntilAccepted` the provider is misconfigured as for an empty
store, with it the identity derives from the request until the application accepts a URL.

`AtprotoApplicationUrlRule` (`IApplicationUrlRule`) tells Koan.Web what the eligible
provider cannot use when the identity derives from the base URL: an origin that names no
client. `Accept` refuses one before the store and a stored one is the same nothing held, so
after a restart it leaves the provider misconfigured only as an empty store does, in Production
without `DerivesUntilAccepted`. A configured `ClientId` does not derive from the base URL, so the
rule passes; its redirect takes the client id's authority, so whatever answers that host on
the default port must also answer the callback. With the base URL derived from a request on
another port, a step that publishes the identity is refused with the correction
(`AtprotoClientIdentityException`): a challenge answers `SignInFailure.Failed` and logs the
correction. `GetSessionMetadata` and `Disconnect` publish nothing, so there a stored session
is simply not current: the first answers null and the second removes it.

A stored session saved under another client identity — the application accepted a
new URL since — is gone. Requests and `GetSessionMetadata` treat it as absent; a
default challenge does not reuse its scopes and a server-first callback does not
preserve it, so the new grant replaces it; `Disconnect` revokes it in the old
identity's name as a best effort (a provider that authenticates public clients by
their metadata document may refuse, since the application no longer publishes that
identity) and removes it either way. It stays stored until one of those happens, so
accepting the previous URL again restores it.

1. The standard challenge receives a handle/DID and AuthenticationProperties.
   The remote handler creates its browser correlation cookie and protects those
   properties separately from SDK state.
2. Guarded discovery resolves the DID/PDS/authorization issuer. A local handle map
   is used only under the explicit development gate and requires the reverse DID
   binding. A public handle uses normal SDK resolution.
3. SDK state contains the expected DID, PDS, issuer, requested scope and protected
   browser properties. SDK PKCE/PAR creates the authorization URL.
4. Callback processing validates browser correlation before exchanging a code.
   It requires one state and issuer, exact issuer equality, expected token subject,
   and a fresh subject/PDS/issuer resolution.
5. SDK session writes go to a `SessionCapture`, which persists nothing, until those
   checks and exact requested-scope coverage pass. A missing requested permission
   produces a sanitized HTTP 400 correction without touching the previous session.
   Only then is the grant committed to the DID's row, conditional on the row's
   version as read, and its client admitted to the cache. An identity-only sign-in
   that finds a validated broader grant keeps it; a row that changed between the
   read and the commit is read and decided again, a bounded number of times, so an
   in-flight refresh never overwrites a newly authorized session and a sign-in never
   overwrites a grant it did not see.
6. The principal carries protocol DID/optional verified handle claims, hands the
   login to `LoginArrival.Arrive` — the person it is bound to, or, on a binding
   challenge, the signed-in person who asked (SEC-0040) — and enters Koan's cookie
   lifecycle. No OAuth credential is placed in AuthenticationProperties tokens. A
   binding challenge is a form POST, so the account comes from its `identifier`
   field, and a sign-in's from the query. A refused binding answers through
   `SignInFailureReturn.Refuse`: its failure landing, or a Problem naming its code.
7. A step that fails throws `AtprotoSignInException` carrying the Web Auth
   `SignInFailure` for its phase (WEB-0080): identity resolution is
   `HandleUnresolved`; discovery, metadata and the pushed request are
   `ProviderUnreachable`; an unknown state, a failed correlation or an issuer
   mismatch is `CallbackMismatch`; a callback answering our state with
   `error=access_denied` is `AccessDenied`. Both the challenge and the callback ask
   `SignInFailureReturn` first and send the person to the application's landing
   with the code when one is named; otherwise the connector's own 400 answers.

## Sessions and pending authorizations

`AtprotoSessionStore` owns two Entity rows in the application's store, both host-wide
(`IAmbientExempt`), so an anonymous callback reads them under any tenancy. Nothing is held in
the process, so every process over one store and key ring behaves alike (WEB-0082); the specs
stand two connector instances over one Koan host for two processes, since Koan's Entity statics
are per process.

- **`AtprotoAuthorizationState`** — one row per pending authorization. Its id is the SHA-256
  of the state, so the state itself is never stored; `Pending` is the protected PKCE verifier,
  DPoP key and binding; `ExpiresAt` is indexed. `Peek` is one keyed read and answers only a live
  row. `ConsumeAsync` reads the row and deletes it by id: of concurrent consumers, the one whose
  delete removed the row receives it. A state that is not well-formed UTF-16 names no row.
- **`AtprotoSession`** — one row per DID, its id the SHA-256 of the DID and `Did` checked
  ordinally on read. `Grant` is the protected `OAuthSessionData`; `ExpiresAt`, indexed, is the
  last grant write plus 14 days, the longest a public client's refresh token lives;
  `ClaimedUntil` marks a grant one process holds to refresh or revoke. `Version` is a fresh random
  value on every write, never reused. A commit, a claim, a release, an end and the sweep are
  conditional on the version read or written. A refresh's result is conditional on the protected
  `Grant` it refreshed from, which only a sign-in, a result or an end writes anew, and clears
  whatever claim holds the row. A store that cannot replace conditionally is refused at start for
  an eligible provider. Ending a session is a conditional delete where the store declares one, and
  otherwise a conditional replace that empties the row to its DID and expires it at once.
- **Reading.** `Read` is one keyed read. A grant that cannot be unprotected or deserialized, or
  that names another subject, is logged and read as no grant for that DID alone; the next
  sign-in commits over its version. A grant past `ExpiresAt` reads as none.
- **Claims.** A claim is one conditional write on `Version` that sets `ClaimedUntil` to now plus
  a fixed lease: two request timeouts, for a refresh or revocation and its nonce retry, and ten
  seconds for the write that settles it, 70 s with the defaults. Nothing renews it. `SessionClaim`
  keeps the row as it wrote it; a claim disposed unsettled is released, conditional on that
  version, so a release never lands on a row anyone wrote since. An expired claim is simply taken.
- **Refresh.** A request whose stored access token is due within 30 seconds claims the row and
  makes its one refresh, which, once sent, runs to its answer whatever the caller's cancellation,
  since the provider rotates the refresh token as it answers. Its result is stored while the row
  holds the grant it refreshed from, and clears the claim in the same write. A result refused means
  the row holds another grant: the row is read again and the client retired. A provider that answers
  `invalid_grant` has ended the grant: the row ends and the person signs in again. Any other failure
  releases the claim and keeps the session. A store that fails the result fails the request with
  `TimeoutException`, logged at Warning with the row id; the client stays in the cache holding the
  rotated tokens, and the next request in that process stores them. Others read the row again every
  250 ms for the stored grant or for the lease to end, for one request timeout at most; then the
  request fails with `TimeoutException`, having written nothing. A session that must be signed in
  again throws `InvalidOperationException`.
- **Disconnect.** The client and the issuer's revocation endpoint are read before the claim, so
  the claim covers the revocation request and its nonce retry alone. The row ends, on the claim's
  version, only after revocation is confirmed, and a disconnect whose end is refused throws rather
  than reporting success.
- **Accepted.** WEB-0082 §3 names what this design leaves open: a double refresh after a holder
  stopped mid-request or outlasted its lease, a rotated token no process can store, and an answer
  lost after the provider rotated.
- **Sweep.** `AtprotoSessionSweep`, an `AdapterWorker` on the provider's node (`auth:atproto`) that
  the host starts and drains, runs `Sweep` once the node serves and then every ten minutes, on the
  host's `TimeProvider`, while it does: expired pending authorizations and expired session rows —
  ended or not refreshed in time — are deleted, 100 rows per read, each pass stopping at a short
  page or a page that removed nothing. A session row is deleted conditionally on its version
  where the store allows it; elsewhere it is read again by its key and deleted only if it is
  still that version, which leaves the window WEB-0082 names. Every process may sweep.

## Service-auth tokens

`AtprotoServiceAuth` verifies an inbound service-auth token (SEC-0034) with no session, no grant and no row. `Read` takes the token
apart with no network: at most 8192 characters, three base64url parts, JSON objects with no duplicate names, `typ` of
`JWT`, no `crit`, a `kid` if any of `#atproto`; `alg` of ES256 or ES256K; `iss` exactly `did:plc:` and 24 base32 characters,
or `did:web:` and a plain lowercase host with no path, with `%3A` and a port only for an exact development origin the
transport allows; `aud` and `lxm` ordinally what the caller asked; `exp` in the future and at most five minutes away, `iat` before
it, no more than five minutes before and at most 30 seconds ahead, `nbf` passed. Every wrong kind of value throws from its
JSON accessor and reads as `Malformed`. Only then does `AtprotoSessions.ResolveDid` read the issuer's document, through the
guarded transport. An `IdentityResolutionException` wraps what the resolver met: a directory that answered 4xx makes the
issuer `IssuerUnknown`, and a connection, a timeout or a 5xx or 429 makes it `IssuerUnreachable`.

`AtprotoSigningKey` takes the one `#atproto` verification method the document controls, as a Multikey (`e7 01` secp256k1,
`80 24` P-256, a compressed point) or a 2019 key type (a raw point), bounded base58btc, and checks a compact 64-byte low-S
ECDSA signature over the SHA-256 of the ASCII `header.payload` through BouncyCastle. The key's curve must be what `alg`
says. `exp` is read again after resolving. `SignIn` is what the callback of a browser's sign-in does once it has a verified
identity, through the same `AtprotoSessions.Principal` and `External`: the login arrives at `LoginArrival.Arrive`, as the
person it is bound to or, the first time, a new one (SEC-0040), and `SignInAsync` on the cookie scheme names `atproto` in
`AuthConstants.Items.Provider`, so the cookie's `OnSigningIn` runs every sign-in contributor as a sign-in of this provider.
A proof binds nothing: binding takes the browser's challenge. `VerifiedHandle` is the check a sign-in makes: the handle the document names, when it resolves back to
the DID. `WebDid` derives a did:web from a base URL: its host, every loopback address as `localhost`, a port other than the
default as `%3A<port>`, and each path segment after a colon.

## Clients

A restored or signed-in SDK client is kept per DID in core's `BoundedMemo` of `CachedClients`
entries, created once however many requests of the DID ask at once. Past capacity the client
used least recently is evicted and disposed; the memo never refuses. An operation rents a client
and returns it; one evicted, forgotten or replaced while rented is disposed when its last renter
returns it. A client is reused only while the row still holds the protected grant it was built
from and the client identity it was built for, checked on every rent; otherwise it is forgotten
and rebuilt from the row, resolving and checking the identity again. Two requests that read the
row on either side of a change may each rebuild once; one that keeps finding the other's client
gives up after five rents, to be tried again. A send that fails forgets its client. Whether an
access token is due is read on the host's `TimeProvider`, from the grant's expiry. Requests of one DID run
concurrently on one client: the SDK's nonce cache is concurrent, a DPoP proof signs with a key
nothing changes, and a refresh is serialized by the row's claim.

Restoration checks subject, PDS, issuer and the current client identity again. PDS origin
comparison permits the SDK's equivalent trailing slash after refresh; callback
issuer comparison remains exact.

## Transport

`AtprotoHttp` checks scheme and origin on every outgoing request, then sends it through
core's handler (`AdapterHttp.Handler`), chosen by the request's exact origin. Every
destination is user-directed (`HttpProfile.UserDirected`): no redirect, no ambient proxy,
and the host's addresses resolved and vetted at connection, refusing any that is not
public (`AdapterFailureException`, `Forbidden`), while the standard handler keeps TLS
hostname verification. Public destinations require HTTPS/default port. An exact
`DevelopmentAllowedOrigins` origin, in Development only, was configured by the developer
and goes through the ordinary handler instead. No call is retried, since a refresh
rotates its token as the provider answers. The protocol client the SDK and the connector
read discovery, identity, pushed-request, token and revocation documents through bounds
a successful body to `MaximumProtocolResponseBytes` (the profile's `MaxResponseBytes`)
and buffers any response no longer than that, within `RequestTimeoutSeconds`. `Send`, for XRPC and for a
caller's own request, returns once headers arrive within `RequestTimeoutSeconds` and streams
the body under the caller's cancellation: with a limit, a declared `Content-Length` over it is
refused before reading and a body that runs past it fails the read that crosses it, after at
most one byte beyond the limit; without one, the caller streams it.
The initial conservative address policy is not a general networking framework.
Exact development origins are allowed only by the named environment gate.

The development PLC selector applies only to explicit `DevelopmentHandles` keys
or DID values and is used consistently for challenge, callback, restore and DID
document lookup. Unknown/public identities use `PlcDirectory`; lookup failure
never triggers a fallback to another directory. `DevelopmentConnectHost` rewrites the
request's host only for an exact allowed development origin, keeping the origin's Host
header; public destinations keep their original host and address checks. Production configuration
rejects both settings. These hooks let one container use disposable loopback
fixtures while continuing to resolve public identities normally.

The SDK's raw `ATProtoOAuthClient.HttpClient` is not exposed: it bypasses this
transport. Guarded XRPC composes SDK DPoP requests and sends them through the same
connection owner. Namespace syntax cannot supply a separate URL; destination
comes from the verified session. A server action still owns whether it may use a
particular DID's grant. This service is not an HTTP impersonation endpoint.

## Evidence

Evidence boundaries:

- S01 outside this module proved real OAuth, callback replay denial, native
  cross-PDS Spaces transport, and real refresh after a process restart.
- This module's focused tests exercise address guards, configuration corrections,
  development exceptions, protected state consumption, staging, permission ceilings,
  requested-grant completeness and mandatory PAR, and, over a SQLite store with a loopback
  provider that rotates refresh tokens and ends a grant whose rotated token is replayed, two
  connector instances standing for two processes: signing in at once and reading each other's
  sessions, one refresh of a DID across both, a stopped holder's claim taken once its lease ended,
  a waiter that fails after one request timeout while the holder's result lands, a result landing
  over a taken claim, one result of two holders, a store that fails the refreshed write losing one
  request and no session,
  a row this application cannot read failing only its DID, a sign-in replacing a claimed grant,
  a provider-ended grant, a checked disconnect and one that ended nothing, the paged sweep,
  pruning on DuckDB, which deletes nothing conditionally, the bound on clients held and a failed
  send's client forgotten, a private address refused as user-directed and a development origin
  sent to its connect host, and streamed responses at every limit from 0 to `long.MaxValue` (WEB-0082);
  service-auth tokens signed with real keys on both curves against the official atproto vectors
  and a captured PLC signature, each refusal before any lookup, and the sign-in a verified token
  ends in (SEC-0034). The
  destructive provider lifecycle test is skipped unless explicitly enabled. The generic
  sample additionally passed real correlation/issuer/state/replay, cookie sign-in and actual
  process-restart checks. Redacted receipts are in `evidence/`.
- The opt-in local-provider lifecycle proof opens the stopped sample's own store and key
  ring. It expires the stored access token's metadata to cause a real refresh, verifies
  rotation of both tokens and authenticated `getSession`, then proves checked revocation
  makes the retained refresh token fail with `invalid_grant`. Its receipts in `evidence/`
  predate session rows. It never exports credentials.
- Processes sharing one store are proven as connector instances in one process, against the
  loopback provider, not as separate processes and not against a public provider.
  No production certification, confidential-client lifetime, A2A/MCP/WebMCP support, or
  Spaces repository verification is implied.
- The public repo MST parser in this SDK cannot verify the current experimental
  Spaces commitment/index format. That is a separate protocol data concern.

Follow-up SDK contributions should cover callback issuer/token-subject checks and
binding validation explicitly. This adapter must not remove its guards merely
because a future SDK adds similarly named methods; rerun the negative evidence.

Server-first entry (2026-09-12): a challenge without `identifier` starts at
`https://bsky.social`. This follows https://atproto.com/specs/oauth#identity-authentication:
bind issuer, omit login_hint, then resolve token subject to DID -> PDS -> issuer.
CarpaNet alpha.5 incorrectly adds URL inputs as login hints and retains the entryway
as its token audience. The connector uses its PKCE/DPoP primitives for the initial
mandatory PAR and lets the staged session store resolve/check the subject and set
the actual PDS before SDK client construction. Existing correlation, one-use state,
permission ceilings, callback issuer binding and guarded transport remain in force.
ProtocolGuards includes a real loopback PAR nonce exchange with no login hint and
negative subject/issuer/PDS binding checks. No completed public-provider callback is
claimed by that fixture.
