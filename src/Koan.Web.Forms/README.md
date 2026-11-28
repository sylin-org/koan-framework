# Sylin.Koan.Web.Forms

Opt-in HTML `<form>` binding, `_method` override middleware, and Post/Redirect/Get (`303 See Other`) support for Koan Web controllers.

## Install

```powershell
dotnet add package Sylin.Koan.Web.Forms
```

The package composes automatically through the application's existing `AddKoan()` call.

## What it adds

When `Sylin.Koan.Web.Forms` is referenced:

- **Form binding (`EntityFormInputFormatter`)**: declared entity writes (`Upsert`, `Patch`, `Delete`) accept `application/x-www-form-urlencoded` and `multipart/form-data` bodies using the same wire-member coercion and `[Access]` / `[Writes]` rules as JSON.
- **`_method` override (`FormMethod`)**: urlencoded browser `<form>` `POST` requests carrying `_method=PATCH` or `_method=DELETE` are routed to the corresponding declared entity operation within the strictest body/form limits of matching endpoints.
- **PRG `303 See Other` (`this.Written(...)`, `this.Kept(...)`)**: browser form submissions redirect with `303 See Other` to a safe under-base `return` field or the written resource address; JSON callers continue to receive `200`/`201` JSON with `Location` and `Cache-Control: no-store`.
- **Form refusal preservation**: refused form submissions populate `Problem.Sent` so application error pages can re-render what the user filled.

## Guarantees and limits

- Only safe relative `return` destinations under `PathBase` (without `//`, `\`, control characters, or `.`/`..` segments) are honored by PRG `303 See Other` redirects; non-ASCII `Location` values are percent-encoded.
- `_method` overrides activate only for `application/x-www-form-urlencoded` `POST` requests targeting declared entity change or delete routes, enforcing the strictest request/form size limits across matching endpoints.
- JSON API callers continue receiving `200`/`201` JSON responses with `Location` and `Cache-Control: no-store`.
- This package does not provide client-side form scaffolding, CSRF token generation, or HTML template rendering; applications own their markup and antiforgery posture.

See [TECHNICAL.md](TECHNICAL.md) for pipeline ordering and integration contracts, and the generated [product surface](../../docs/reference/product-surface.md) for capability posture.
