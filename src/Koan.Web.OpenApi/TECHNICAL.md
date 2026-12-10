# Sylin.Koan.Web.OpenApi technical contract

## Responsibility

`OpenApiModule` owns the complete package lifecycle: typed options, Microsoft OpenAPI 3.1 registration, document and
operation transformers, Newtonsoft schema mirroring, one startup filter, and provenance. There is no second Swagger
bootstrap, option model, startup filter, or public `Add`/`Use` path.

## Runtime

The module binds `KoanOpenApiOptions` from `Koan:OpenApi`. `KoanOpenApiStartupFilter` resolves the options once per host,
adds the optional Swagger UI middleware, lets the application/Koan web pipeline compose, and maps the OpenAPI document
through ASP.NET endpoint routing. Its `ShouldInclude` leaves out every `HEAD` description, since every read answers `HEAD` as its
`GET` (WEB-0091), so the document lists each read once, and omits entity write and projected state-transition actions
refused by `EntityWriteSurface.IsRefused` (read-only Entities per `EntityStoragePolicies.For`, without activating routes).

The document and the UI both default enabled only when `IHostEnvironment.IsDevelopment()` is true. Explicit document disablement dominates UI enablement.

Outside Development, an enabled UI installs a path-scoped authentication gate by default. It accepts an already
authenticated principal or invokes the default ASP.NET authentication scheme. No principal or no usable default scheme
returns `401` with a correction; it never falls through to static UI content. Applications can explicitly turn that gate
off through the same option family.

## Schema fidelity

`NewtonsoftSchemaMirror` projects Koan REST's Newtonsoft naming, ignored-member, and string-enum conventions onto the
System.Text.Json metadata consumed by `Microsoft.AspNetCore.OpenApi`. Document and operation transformers then add
application identity, pagination headers, Koan headers, and registered transformer media types.

## Deliberate non-guarantees

- the document endpoint is not authenticated automatically;
- no API versioning or multi-document registry;
- no generated clients;
- no Swagger OAuth-client configuration; and
- no XML documentation aggregation.

## Member access metadata

The schema and operation transformers read a member's wire policy and unstored fact from `MemberFacts.Of(member)`
(SEC-0047), so an override keeps the redaction, write-only posture and storage exclusion its base declared.
