---
type: GUIDE
domain: tenancy
title: "Multi-Tenancy How-To"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: verified
  scope: Koan.Tenancy.Tests + Koan.Identity.Tests 85/85 + SnapVault 33/33
related_guides:
  - jobs-howto.md
  - framework-utilities.md
---

# Multi-Tenancy How-To

Think of tenancy in Koan as a single dial you turn on once. You don't thread a `tenantId` through every method,
add a `WHERE tenant = ?` to every query, or prefix every blob path by hand. You **reference `Koan.Tenancy`**, and
every entity that isn't explicitly global becomes isolated — its reads filter, its writes stamp, its blobs and
cache entries partition — all by the *ambient* tenant. The framework does this as a **registered contributor** over
the data-axis model (ARCH-0101): one invisible discriminator, applied at the data chokepoint, the blob chokepoint,
and the cache key, with the data core never naming "tenant". This guide shows the surface that exists **today** and
flags what is designed-but-not-yet-built at the end.

---

## 0. Prerequisites

Tenancy is **Reference = Intent**. Add the package; its `KoanModule` contributes the discriminator,
fail-closed guard, read-filter, blob-key particle, cache-key segment, and async-hop carrier, and
`AddKoan()` compiles them.

```powershell
dotnet add package Sylin.Koan.Tenancy
```

Repository samples use the equivalent project reference; application code is identical either way.

Tenancy needs a backing store that **announces isolation** (`DataCaps.Isolation.RowScoped`) — SQLite, PostgreSQL,
SQL Server, Mongo. A non-isolating store (the JSON file adapter) **fails closed** for a tenant-scoped op rather than
leak. (ARCH-0095, ARCH-0099.) Name the layer and configure it once:

```powershell
dotnet add package Sylin.Koan.Data.Connector.Sqlite
```

```json
"Koan": {
  "Data": {
    "Sources": {
      "Default": {
        "Adapter": "sqlite",
        "ConnectionString": "Data Source=app.db"
      }
    }
  }
}
```

A tenant-scoped operation without an isolating store fails closed — if a request with no resolvable tenant returns
rows instead of failing, the feature is inverted.

The whole host reads as the ordinary grammar:

```csharp
using Koan.Core;   // AddKoan()

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();
```

---

## 1. Your first tenant-isolated entity

**Concept.** An ordinary `Entity` is automatically tenant-scoped once `Koan.Tenancy` is referenced. There is no
tenant property on your model — the discriminator (`__koan_tenant`) is *invisible*, injected and filtered by the
framework, so your entity stays a pure description of your domain.

**Recipe.** Write the entity exactly as you would without tenancy.

**Sample.**

```csharp
using Koan.Data.Core.Model;   // Entity

public class Invoice : Entity
{
    public decimal Amount { get; set; }
    public string Customer { get; set; } = "";
}
```

**When to use it.** Every per-customer / per-workspace / per-org row: invoices, documents, photos, settings owned by
a tenant. This is the default — you opt *out*, not in.

---

## 2. Marking global rows `[HostScoped]`

**Concept.** Some rows belong to the *platform*, not a tenant: feature flags, plan definitions, seeded reference
data, system config. Mark them `[HostScoped]` and they are exempt — visible and writable across all tenants, never
stamped, never filtered.

**Recipe.** Add `[HostScoped]`. For framework/infrastructure entities that must not take a `Koan.Tenancy`
dependency (e.g. a job ledger), implement the dependency-free `IAmbientExempt` marker instead — it earns the same
exemption. An exempt Entity served over HTTP or MCP is closed until it declares access with an
`EntityAccess<T>` ([SEC-0046](../decisions/SEC-0046-framework-and-exempt-entities-are-closed-until-declared.md)).

**Sample.**

```csharp
using Koan.Tenancy;           // HostScoped
using Koan.Data.Core.Model;   // Entity

[HostScoped]
public class FeatureFlag : Entity
{
    public string Key { get; set; } = "";
    public bool Enabled { get; set; }
}
```

**When to use it.** Anything genuinely cross-tenant. Be deliberate: `[HostScoped]` is the audited opt-out — a
mislabelled tenant row here is a cross-tenant leak. If you seed reference data at startup (no tenant in scope), it
**must** be `[HostScoped]`, or the seed fails closed under Closed posture.

---

## 3. Scoping an operation

**Concept.** A request, job, test, or admin task establishes the *ambient* tenant for a block of work. Everything
inside the scope — reads, writes, blob ops, cache — is isolated to that tenant. The scope flows across `await`
(it's async-local) and disposing restores the previous ambient.

**Recipe.** Wrap the work in `using (Tenant.Use(id)) { ... }`. Use `Tenant.None()` for explicit host-scope work and
`Tenant.Current` to read the ambient tenant.

**Sample.**

```csharp
using Koan.Tenancy;           // Tenant
using Koan.Data.Core.Model;  // Entity statics: All, Get
using Koan.Data.Core;        // Save

using (Tenant.Use("acme"))
{
    await new Invoice { Amount = 100m, Customer = "Acme Corp" }.Save();  // stamped to "acme"
    var theirs = await Invoice.All();                                    // only "acme" invoices
    var one = await Invoice.Get(someId);                                 // null if it belongs to another tenant (IDOR-safe)
}

using (Tenant.None())                       // explicit host scope — touches only [HostScoped] entities
{
    var flags = await FeatureFlag.All();    // global config
}

var who = Tenant.Current?.Id;               // the ambient tenant id, or null when unscoped
```

**When to use it.** `Tenant.Use` for trusted host work, background jobs, integration tests, and any code path
that establishes the tenant from a trusted signal. `Tenant.None` for platform maintenance. In a web request, set the
scope once per request (§7).

---

## 4. Posture — dev-open, prod-closed

**Concept.** Strictness is a property of the *environment*, not a code flag. **Open** (Development) lets a developer
start immediately: a tenant-scoped operation with no tenant in scope uses the stable local **dev tenant**. **Closed**
(Production / ambiguous) **fails closed**: a tenant-scoped op with no tenant in scope
throws a diagnostic that names the fix, rather than silently writing to a global namespace.

**Recipe.** Do nothing — the posture defaults from `IHostEnvironment` (Development → Open, else → Closed). Override
only to test the strict path locally:

```jsonc
// appsettings.json
"Koan": { "Tenancy": { "Posture": "Closed" } }   // Open | Closed
```

**When to use it.** Leave it on defaults in normal development and production. Set `Closed` in a test to prove
fail-closed behaviour. The local fallback is not carried across an async hop; an explicit tenant is.

Core Tenancy has no HTTP-resolver prerequisite. A closed production worker can use explicit or captured scope without
referencing Web. The optional Identity Tenancy bridge owns inbound carrier resolution.

---

## 5. What gets isolated (and how)

**Concept.** Isolation feels uniform because one `Tenant.Use(...)` scope is interpreted at each pillar's own
chokepoint. The responsibilities stay separate: Data owns row policy, Storage owns blob keys, Cache owns cache
identity, and Core-owned context carriage lets Jobs preserve the scope across a durable hop.

| Plane | What happens | Reference |
|---|---|---|
| **Write** | The invisible `__koan_tenant` field is stamped at the data chokepoint; a cross-tenant upsert-by-id is rejected (no row takeover). | DATA-0105 |
| **Read** | A `__koan_tenant == <ambient>` equality filter is pushed down on every read (including `[Ttl]` expiration filtering, `DATA-0176`); get-by-id returns null across tenants (IDOR-safe). | DATA-0106 |
| **Blob storage** | `StorageEntity`/`MediaEntity` and owned `BlobRef`/`MediaRef` (`STOR-0012`) blob keys gain a leading tenant particle (`acme/photo.jpg`); the chokepoint is the `IStorageService` decorator, and post-commit `StorageBlobGcContributor` restores `StorageScope` before deleting replaced/removed blobs. | STOR-0011 · STOR-0012 |
| **Cache** | A `[Cacheable]` entity's cache key gains a tenant segment, so one tenant's cached row is never served to another; `entity.Cache.Evict()` captures the same tenant context and consumes the repository's policy/key plan. | DATA-0106 §5 + the cache scope-key convergence |
| **Async-hop** | The Core context carrier captures the tenant at job submit and Jobs restores it before loading the work item, so execution stays in the submitter's tenant. | R07-01 amendment to ARCH-0100 |

**Recipe.** Nothing — this is automatic. Just be aware that a non-isolating adapter **fails closed** and that a
**non-equality** axis (a future moderation/visibility predicate) excludes its entity from the cache and refuses a
blob-key (a physical path is equality-by-construction).

**When to use it.** Always on. The single thing to verify per entity is the `[HostScoped]` decision (§2).

---

## 6. Tenancy and background jobs

**Concept.** A job submitted under a tenant must *execute* under that tenant — even though it runs later, on another
thread or node. The tenant module independently registers a Core context carrier: Jobs captures it into the durable
record at submit and restores it before loading the work item or calling `Execute`. A job submitted with **no** tenant carries nothing and is governed by the same
posture (Closed → the handler's first tenant-scoped op fails closed; Open → dev-fallback).

**Recipe.** Submit jobs as usual under `Tenant.Use(...)`. The framework threads the scope; you write no carrier code.

**Sample.**

```csharp
using Koan.Tenancy;   // Tenant
using Koan.Jobs;      // .Job.Submit (IKoanJob work types)

using (Tenant.Use("acme"))
    await new SendInvoiceEmail { InvoiceId = id }.Job.Submit(); // executes later, still scoped to "acme"
```

**When to use it.** Any per-tenant async work (emails, exports, derivations). See the [Jobs how-to](jobs-howto.md).

---

## 7. Resolving an authenticated web request

**Concept.** Reference `Sylin.Koan.Identity.Tenancy` when a signed-in person should select a tenant through durable
membership. The bridge reads claim, header, subdomain, and path carriers after authentication, but treats each value
only as a candidate. It establishes `Tenant.Current` only when the durable `Identity` is active and a current
`Membership` authorizes that exact tenant. The same row supplies tenant roles; forged, anonymous, inactive, or removed
subjects remain unscoped.

**Recipe.** Add the bridge package and keep the ordinary `AddKoan()` bootstrap. Create memberships as business data;
do not add application middleware or re-read raw carrier values inside domain code.

**Sample.**

```powershell
dotnet add package Sylin.Koan.Identity.Tenancy
```

The registry row comes from `Koan.Tenancy` (`TenantRecord`, §8), the durable person from `Koan.Identity`
(`Identity`). Membership connects them and authorizes that person inside that tenant:

```csharp
using Koan.Tenancy;    // TenantRecord, Membership
using Koan.Identity;   // Identity
using Koan.Data.Core;  // Save

var tenant = await new TenantRecord { Name = "Acme Corp", Code = "acme" }.Save();
var person = await new Identity { DisplayName = "Ada" }.Save();

await new Membership
{
    TenantId = tenant.Id,
    IdentityId = person.Id,
    Roles = { "billing:review" }
}.Save();
```

The defaults are claim `tenant`, header `X-Koan-Tenant`, and path `/t/{tenantCode}`. Subdomain routing is inert until
`Koan:Tenancy:Resolution:BaseHosts` lists the application's base hosts. Carrier precedence and effective settings
are reported at startup. Every carrier always uses the same active-membership authorization; there is no bypass flag.

**When to use it.** Use Identity Tenancy for normal authenticated multi-tenant Web APIs. Background workers and
startup tasks have no request and must rely on Koan's captured job context, establish an explicit trusted
`Tenant.Use(...)`, or operate on `[HostScoped]`/`IAmbientExempt` data. Public/anonymous tenant routing is not provided
by weakening this security boundary.

---

## 8. Operating the tenant registry

**Concept.** Reference `Sylin.Koan.Tenancy.Web` when the application should mount a host-authorized operator UI and
API for the supported control plane. It administers tenant registry rows and deterministic membership seats; it does
not imply invitation, suspension, erasure, or act-as.

**Recipe.** Add the package and keep the ordinary `AddKoan()` bootstrap. Open `/tenancy`. In Closed posture, grant
the `koan:tenancy-operator` host role or configure a provider-qualified subject or a verified email under
`Koan:Tenancy:Console:Grant:Operators`.

**When to use it.** Use the projection for internal tenant/seat administration and review of its mutation audit. Use
business-named application workflows when membership grants require additional domain checks.

---

## 9. Proving isolation

**Concept.** Isolation is a security boundary, and its failure mode is silent. Koan ships an **executable proof** —
`DataAxis.AssertNoLeak<T>` (ARCH-0101 §10) — that drives the whole matrix (read · get-by-id IDOR · cross-scope
write-takeover · scoped DeleteMany, batch delete, DeleteAll and RemoveAll · cache-key · async-hop) for any
value-isolation axis and throws on the first leak.

**Recipe.** Call it in an integration test through a real `AddKoan()` boot, passing the scope-enter verb.

**Sample.**

```csharp
using Koan.Tenancy;   // Tenant

await Koan.Data.Core.Axes.DataAxis.AssertNoLeak<Invoice, string>(Tenant.Use, "acme", "globex");   // returns if isolated; throws on a leak
```

**When to use it.** For every tenant-scoped entity family you ship — it is the regression tripwire that a future
change (a new read surface, a new write path) hasn't punched a hole. Blob isolation has its own real-boot proof
(`StorageTenantIsolationSpec`).

---

## Current boundary and deferred work

This guide documents what is **implemented today**: the scoping surface (`Tenant.Use`/`None`/`Current`),
`[HostScoped]`/`IAmbientExempt`, posture + local Development fallback, automatic isolation across active pillars,
durable tenant/membership registry rows, active-member request resolution, and the optional registry/membership
operator projection. Do not assume the following deferred guarantees:

- **Tenant lifecycle and data erasure** — registry rename is supported; provisioning sagas, relocation, suspension,
  product-data deletion, and externally attested erasure are not.
- **Invitations** — V1 has no invitation record, delivery, or distributed single-claim acceptance ceremony. Do not
  hand-roll a check-then-save token flow.
- **Verified custom domains** — configured base hosts enable subdomain parsing; Koan does not prove domain ownership.
- **Data-classification & residency** — `[Pii]`/`[Phi]` posture, externally attested cryptographic erasure, and region
  pinning are not current tenancy guarantees.

---

## Related guides

- [Background Jobs How-To](jobs-howto.md) — the async-hop carrier in action.
- [Framework Utilities Guide](framework-utilities.md) — `[HostScoped]`, guards, and the contributor seams.
- ADRs: [ARCH-0095](../decisions/ARCH-0095-tenancy.md) · [ARCH-0099](../decisions/ARCH-0099-tenancy-realignment.md) ·
  [ARCH-0101](../decisions/ARCH-0101-data-axis-model.md) · [STOR-0011](../decisions/STOR-0011-storage-blob-key-axis-isolation.md) ·
  [ARCH-0100](../decisions/ARCH-0100-durable-ambient-carrier.md).
