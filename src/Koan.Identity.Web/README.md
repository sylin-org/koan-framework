# Sylin.Koan.Identity.Web

Reference this package to mount Identity self-service, operator, and server-role APIs through `AddKoan()`.

## Install

```powershell
dotnet add package Sylin.Koan.Identity.Web
```

## What it adds

Referencing `Sylin.Koan.Identity.Web` projects authenticated HTTP self-service routes (`/api/identity/me/...`),
operator lifecycle endpoints, server-role catalog and membership endpoints under `/api/identity/roles`, and
per-resource overwrite routes under `/api/identity/overwrites` without manual controller registration.

Role routes are under `/api/identity/roles`:

- authenticated: `GET descriptor`, `GET me/bag`;
- operator: role list/search/page, get, put, patch, delete;
- operator: `GET {key}/members?after=&take=`, a page of the role's members in person order; `PUT` and `DELETE
  {key}/members/{personId}` add and remove one.

Role writes accept the stable key in the route and `{ name, permissions, metadata }` in the body. There is no ETag
or version binding. Every mutation goes through `RoleCollection`, so lifecycle events and bag invalidation are the
same for HTTP and headless callers. `metadata` is opaque presentation data, not authorization policy. The descriptor
names the reserved tokens, `global:administrator` among them, and every bound. The role page is the order, the
highest first; a role carries its `position` and a bag its `highest`. A role written here keeps its place, and a new
one is placed at the top.

A member page answers `{ items, next }`: pass `next` as `after` for the following page; the last page has no `next`.
`take` is at most `MaxPageSize`. Adding a member answers the membership; removing one answers 204, or 404 when the
person is not a member. Adding a person who already holds `MaxRolesPerPerson` roles answers 409 with the
configuration key to change.

Overwrite routes are beside them under `/api/identity/overwrites`, operator only. The resource id is the query
parameter `resource`, so any id an application uses fits; the subject kind is `role` or `person`:

- `GET ?resource={id}&after=&take=`: a page of the resource's overwrites, roles first by key, then people by id;
- `PUT {role|person}/{subjectId}?resource={id}` with `{ allow, deny, expiresAt }`: set the subject's overwrite;
- `DELETE {role|person}/{subjectId}?resource={id}`: remove it.

A malformed overwrite or cursor answers 400, an unknown role 404, and a vetoing lifecycle handler 403. Only a bound
(`RoleBoundException`) answers 409; any other failure keeps its own answer.

The role hierarchy applies to every write above and to the access console's role grant and revoke: an operator
manages only roles below their highest role (administrators manage every role), acts only on people whose current roles
they manage, and places a role they define directly below their highest. Anything else answers 403 with the rule.

While the caller impersonates (an actor claim, SEC-0007 D8), every role write, every overwrite write and the access
console's role revoke answer 403 with the guard's answer.

## Guarantees and limits

- Every HTTP role and overwrite mutation delegates through `RoleCollection` so lifecycle hooks, bounds (`MaxPageSize`,
  `MaxRolesPerPerson`), and bag invalidation match headless callers.
- Operator routes require `IdentityRoles.Operator`; self-service routes require an authenticated stable subject and
  never project another person's bag.
- Impersonation sessions are refused (`403`) on role, overwrite, and access-console revocation writes.
- Routes carry no ETag/version binding or storage-specific row identifiers beyond the stable role key, subject,
  resource id, and opaque page cursor.

See [TECHNICAL.md](TECHNICAL.md) and the generated [product surface](../../docs/reference/product-surface.md) for
current capability posture.
