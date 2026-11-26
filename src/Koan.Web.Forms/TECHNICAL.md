---
uid: reference.modules.Koan.web.forms
title: Koan.Web.Forms - Technical Reference
description: Opt-in HTML form binding, _method override, PRG redirects, and form-preserving refusals for Koan.Web.
packages: [Sylin.Koan.Web.Forms]
source: src/Koan.Web.Forms/
---

# Sylin.Koan.Web.Forms technical contract

## Responsibility

`FormsModule` registers opt-in HTML form support into `Koan.Web` without coupling JSON-only API hosts to form middleware or PRG redirects:

1. `IFormWriteReader` (`SentFormWriteReader`) reads `IFormCollection` payloads into typed `JsonObject` word bags via `SentForm.Words` and `ScalarValueCoercer`.
2. `IWriteAnswerStrategy` (`FormWriteAnswerStrategy`) delegates declared write answers through `FormAnswers.Written`, issuing `303 See Other` redirects (`SentOn`) for browser form posts and JSON `200`/`201` responses for API clients (`FormAnswers.WantsJson`).
3. `IFormRefusalEnricher` (`FormRefusalEnricher`) populates `Problem.Sent` on refused form submissions within route limits so `FormAnswers.Kept` and custom formatters can re-render submitted form fields.
4. `FormMethodPipelineContributor` runs at `KoanWebPipelineStage.BeforeRouting` to rewrite `_method=PATCH|DELETE` on urlencoded `POST` requests targeting declared entity operations.
5. `EntityFormInputFormatter` and `FormPatchConsumesConvention` enable MVC model binding and `[Consumes("application/x-www-form-urlencoded", "multipart/form-data")]` on declared `Patch` actions.

## Safety boundaries

- Only safe relative paths under `PathBase` (no `//`, `\`, control characters, or `.`/`..` segments) are honored by `return` redirects.
- `_method` overrides only activate for urlencoded `POST` requests matching a declared entity change or delete endpoint, bounded by the strictest `IRequestSizeLimitMetadata` and `IFormOptionsMetadata` across matching routes.
- Non-ASCII characters in `Location` headers are percent-encoded before writing to the response.
