# Sylin.Koan.Classification technical contract

## Composition owner

`ClassificationModule` registers one cipher, a durable local-file key provider as the floor, and one
`IFieldTransformContributor`. Data Core owns the contributor contract and compiles one immutable, type-memoized
transform plan per host. Classification holds no process-static registry, and the hot path resolves nothing
through a service locator.

The package reference is intent: `AddKoan()` discovers the module and compiles it.

## Write and read chokepoints

For an Entity type with classified properties, the compiled plan clones the Entity and applies transforms in
contributor order before Data calls the selected repository. On materialization, it applies transforms in reverse
order. The original write instance remains plaintext.

`ClassifiedPropertyBag` reads the classified members from the Entity descriptor and uses the member table's getters
and setters. A classified property must be a `string` with a setter, of any accessibility (private and `init` included);
the descriptor refuses a get-only one, and plan construction rejects other types. Null values remain null. On writes, every non-null string
is encrypted unconditionally (unless an internal `ClassificationRawTransferScope` explicitly preserves validated
ciphertext), so caller-supplied strings beginning with `kfe1:` are encrypted as literal plaintext and round-trip
without ever decrypting stored envelopes. On reads, a value carrying the reserved `kfe1:` prefix must be a valid
envelope whose AES-GCM tag verifies against the canonical length-prefixed AAD
(`[0x01][RootType][StoragePropertyName][CanonicalScopeKey]`); malformed protected data or AAD/key mismatch fails
closed with `ClassificationIntegrityException`. Plaintext without the prefix remains readable and is encrypted on
its next supported write.

The envelope carries only version marker, opaque key id, nonce, authentication tag, and ciphertext. AES-GCM uses a
96-bit nonce and 128-bit tag with a 256-bit key, bound to the entity root type, storage property name, and compiled
segmentation scope via GCM Associated Authenticated Data (AAD).

## Key scope and custody

The contributor receives Core's host-owned `ScopePlan` and compiles the scope applicable to each Entity type.
When Data passes pre-bound `ScopeBindings` in `FieldTransformContext`, Classification reuses them directly without a
second ambient bind; otherwise it binds active hard dimensions once, length-prefixes dimension ids and values, and
hashes the result to an opaque `seg:` scope (or `host` with no applicable dimensions). Raw segmentation values never
enter the envelope, key id, logs, or runtime facts.

The runtime asks `IClassificationKeyProvider.GetActiveKey(scope)` only when a non-null plaintext field needs
encryption. Reads resolve the envelope's key id with `GetForDecrypt(keyId, scope)`; providers verify that `keyId`
belongs to `scope` and throw `ClassificationKeyUnavailableException(keyId)` identically whether the key is absent or
owned by another scope, preventing cross-tenant key-existence oracles while permitting retained keys to decrypt data
after rotation within the owning scope.

`LocalFileClassificationKeyProvider` is the registered default. It keeps a per-scope active key plus every key it
has ever issued in a JSON keyring at `.koan/keys/classification.json` (owner-only where the filesystem expresses
it), writes through a temporary file so an interrupted save cannot truncate custody, refuses to start over a
corrupt keyring rather than silently re-keying live data, and zeroes retained material on disposal. Historical keys
are never dropped, because discarding one strands every row still encrypted under it.

`EphemeralClassificationKeyProvider` remains available for genuinely disposable runs; it holds the same structure in
process memory only.

Module start treats both as local custody: a warning outside Development, and a refusal in Production unless
`Koan:AllowMagicInProduction` is set. A custom provider registered before `AddKoan()` replaces the default through
standard DI `TryAdd` precedence.

## Cache and observability

Data exposes `IFieldTransformInspector`; Cache consumes that neutral contract and excludes Entity types with active
field transforms. Cache does not reference Classification and Classification does not configure Cache.

The Data axis includes a `field-transform` explanation plane containing contributor ids. Startup logs the selected
provider type without key ids, scopes, or values. Composition facts publish the capability and mechanics, not secret
material.

## Dependencies and exclusions

The functional package depends on `Sylin.Koan.Classification.Contracts`, Core, Data abstractions, and Data Core. The
contracts package has no functional dependency and cannot activate Classification by itself.

Current exclusions are searchable ciphertext, blind indexing, tokenization, caller masking, non-Data redaction,
automatic backfill, erasure/shred workflows, production key custody, and direct-provider interception. Authentication
of stored envelopes detects tampering; it does not protect values that never pass through the supported Data facade.
