# Sylin.Koan.Web.Extensions technical contract

## Responsibility

This package owns optional Entity-oriented HTTP realizations above `Sylin.Koan.Web`:

- `[RestEntity]` discovery and a concrete closure of `EntityController<TEntity,TKey>`;
- generic controller materialization and route conventions;
- `EntityAuditController<T>` bases and request contracts (state-transition and approval workflows live on `Lifecycle.States(...)` on `EntityController<T>`); and
- named capability-policy providers that participate in Koan Web's shared `IAuthorize` ladder when configured.

It does not own MVC hosting, the base Entity CRUD service, authentication, the shared gate/constrain/project access
model, data-provider election, or adapter semantics.

## Activation and host ownership

`WebExtensionsModule` is the sole module activation owner. It adds this assembly as one MVC application part,
contributes one feature provider and route convention, and discovers `[RestEntity]` declarations from Koan's compiled
assembly closure.

`GenericControllerRegistry` is created per `IServiceCollection`. The module, registration extensions, feature provider,
and route convention share that instance. No process-static controller registry exists, so parallel or sequential hosts
cannot inherit each other's projections.

An explicit concrete `EntityController<TEntity,TKey>` found in the same closure suppresses the terse controller for
that Entity. Re-registering the same generic realization and route is idempotent. Registering the same realization at a
different route throws and directs the application to an explicit controller.

## Authorization

`[RestEntity]` adds no access metadata. Base CRUD runs through `Sylin.Koan.Web`'s shared Entity endpoint service and
gate/constrain/project model.

Capability controller actions require ASP.NET authentication and carry a `RequireCapability` action.
`WebExtensionsModule` registers `PolicyAuthorizationProvider` with the reference, so every such action is decided by it:
Entity-specific settings, then defaults, then `DefaultBehavior`, which is `Deny` until the application says otherwise.
An action with no policy therefore never reaches the seam's allow-by-default (WEB-0083), and its 403 names the action,
the Entity and what to map. `AddKoanAuthorization(...)` or `AddCapabilityAuthorization(...)` replaces the options
whichever side of `AddKoan()` it stands. A controller's Entity is the first generic argument of its nearest closed base,
so a concrete subclass maps by the Entity it governs. RBAC and other providers remain ordered participants in the same
`IAuthorize` ladder, and an `EntityAccess<T>` custom gate named for the action decides ahead of policy.

## Data behavior

`EntityAuditController<T>` uses Entity/data partition scopes for audit snapshot sets. Paging limits reuse Koan Web defaults. Backend support, atomicity, and cost remain adapter-specific; the package does not add a transaction coordinator or streaming fallback.

## Deliberate non-guarantees

- no automatic audit exposure from a package reference alone;
- no second soft-delete persistence model; `Sylin.Koan.Data.SoftDelete` owns that Data semantic;
- no multi-route generic controller realization;
- no compliance-grade append-only audit store or retention engine;
- no cross-partition atomic workflow guarantee; and
- no replacement for domain-named workflows when the generic lifecycle is insufficient.
