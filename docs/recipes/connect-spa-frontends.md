---
type: RECIPE
recipe: connect-spa-frontends
title: "Connect a React, Svelte, or Vue frontend"
domain: web
status: current
last_updated: 2026-12-01
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: docs/recipes/connect-spa-frontends.md - verified against KoanClientSurfaceBuilder.cs (watch store and client.d.ts declarations), LiveTypedWebClientSpec.cs, StorageAttribute.cs, StreamChangesAttribute.cs, and WEB-0095
gets_you: "A Vite + TypeScript single-page frontend (React 19, Svelte 5, or Vue 3) with full IntelliSense from /_koan/client.d.ts and live, SSE-synced Entity collections through koan.<entities>.watch() - with zero framework-specific npm packages and no codegen step."
works_if: "Your application already serves HTTP Entities through EntityController<T>, and the UI is a detached Vite project with its own dev server rather than static files in wwwroot."
costs: "A node toolchain for the frontend project only; nothing extra on the server. /_koan/client.mjs is served automatically in Development; a production build that imports it needs Koan:Web:ExposeTypedClient opted in deliberately."
ingredients:
  - "one | EntityController<T>, /_koan/client.mjs, /_koan/client.d.ts, and koan.<entities>.watch() | Sylin.Koan.Web"
  - "one | durable rows behind the API - without it every Entity call fails with \"Koan Data has no provider candidates. Reference a Data connector and call AddKoan().\" | any Koan Data connector (e.g. Sylin.Koan.Data.Connector.Sqlite)"
  - "optional | [StreamChanges] SSE feed that keeps watch() stores live; without it a store degrades to initial fetch plus manual refresh() | Sylin.Koan.Web.Sse"
---

# Connect a React, Svelte, or Vue frontend

Every Koan web host serves a live typed client at `/_koan/client.mjs` with TypeScript declarations
at `/_koan/client.d.ts`. Each listable Entity on it carries `watch(params?)`: a tiny store that React,
Svelte, and Vue all consume natively. A Vite project needs a proxy, one downloaded `.d.ts` file, and
one line per component - no client package, no generator, no adapter library.

## When this is the answer

"Our React app should show the todo list and update when another tab changes it." "We want typed
API calls in our Vite + TypeScript frontend without running an OpenAPI generator." "Svelte should
re-render when the server streams a change." "Toggle a checkbox instantly and undo it if the
server refuses."

If the UI can live as static files inside the API project, start with [give the application a web
frontend](serve-a-web-frontend.md) instead; it imports `/_koan/client.mjs` with no toolchain at all.

## Assembly

### 1. The server: Entities, a controller, and an optional live feed

```powershell
dotnet add package Sylin.Koan.App
dotnet add package Sylin.Koan.Data.Connector.Sqlite
dotnet add package Sylin.Koan.Web.Sse
```

```csharp
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();

var app = builder.Build();
await app.RunAsync();

[StreamChanges]
public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Done { get; set; }
}

[Route("api/todos")]
public class TodosController : EntityController<Todo>;
```

`[StreamChanges]` is what makes a store live. Without it, `watch()` still works: it fetches once and
refreshes when you call `refresh()`.

### 2. The frontend: Vite proxy, types, and one module alias

Run the Koan host on `http://localhost:5000`, then in the Vite project download the declarations
once (and again whenever the server's Entities change):

```bash
curl -s http://localhost:5000/_koan/client.d.ts -o src/koan-client.d.ts
```

Proxy `/api` and `/_koan` to the Koan host so the browser sees one origin (same-origin cookies, no
CORS), and alias the bare specifier `koan-client` to the server-served module. The alias is marked
external, so Vite never bundles it: the browser loads `/_koan/client.mjs` at runtime through the
proxy in development, or from the same origin in production.

```ts
// vite.config.ts
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react"; // or svelte() / vue() - see below

const koanHost = "http://localhost:5000";

export default defineConfig({
  plugins: [
    react(),
    {
      name: "koan-client",
      enforce: "pre",
      resolveId: (id) => (id === "koan-client" ? { id: "/_koan/client.mjs", external: "absolute" } : null),
    },
  ],
  server: {
    proxy: {
      "/api": koanHost,
      "/_koan": koanHost,
    },
  },
});
```

Point TypeScript at the downloaded declarations under the same name (in `tsconfig.app.json` for the
default Vite templates, or `tsconfig.json`):

```json
{
  "compilerOptions": {
    "paths": {
      "koan-client": ["./src/koan-client"]
    }
  }
}
```

Now `import { koan } from "koan-client"` is fully typed in every component. `koan.todos.watch()`
returns a `KoanWritableWatchStore<Todo>`; its snapshot is `KoanWatchSnapshot<Todo>`.

### 3. The store contract

`koan.<entities>.watch(params?)` returns:

| Member | What it does |
|---|---|
| `subscribe(listener)` | Calls `listener(snapshot)` immediately, then on every change; returns an idempotent unsubscribe function. |
| `getSnapshot()` | The current frozen `{ items, loading, error, connected }`. The same object until something changes. |
| `refresh()` | Re-runs `list(params)` and publishes the result; when the latest request fails, rejects and publishes `error`. |
| `close()` | Stops the store permanently. |
| `mutateOptimistic(apply, action)` | Writable Entities only - see step 7 below. |

The first snapshot is `{ items: [], loading: true, error: null, connected: false }`. Nothing is
fetched and no stream opens until the first subscriber arrives; when the last subscriber leaves,
the stream closes, and the next subscriber starts it again with a fresh fetch. A failed fetch on
activation lands in `error` rather than throwing. `params` are passed to `list(params)` and to the
stream query string.

Live changes that arrive while a list request is in flight are replayed onto its result, so a slow
fetch never undoes a newer change. The server keeps no backlog of changes, so when the browser
reconnects a dropped stream the store fetches the list again to catch up.

Because activation is lazy, creating a store at module scope costs nothing until a component
renders it. Store methods are plain closures, so `store.subscribe` and `store.getSnapshot` can be
passed around detached.

### 4. React 19 - `useSyncExternalStore`

```tsx
// TodoList.tsx
import { useSyncExternalStore } from "react";
import { koan } from "koan-client";

const todos = koan.todos.watch();

export function TodoList() {
  const { items, loading, error, connected } = useSyncExternalStore(todos.subscribe, todos.getSnapshot);

  if (loading) return <p>Loading...</p>;
  if (error) return <p>Could not load todos.</p>;
  return (
    <>
      <small>{connected ? "live" : "offline"}</small>
      <ul>
        {items.map((todo) => (
          <li key={todo.id}>{todo.title}</li>
        ))}
      </ul>
    </>
  );
}
```

React unsubscribes when the component unmounts, which closes the stream when nothing else is
watching, so no cleanup code is needed. A store whose `params` depend on props belongs in
`useMemo(() => koan.todos.watch({ ...params }), [deps])`. Avoid calling `close()` from an effect
cleanup: React Strict Mode mounts components twice in development, and a closed store never
reopens.

The same pattern works in React 18.

### 5. Svelte 5 - `$store`

```ts
// vite.config.ts: replace react() with svelte()
import { svelte } from "@sveltejs/vite-plugin-svelte";
```

```svelte
<!-- TodoList.svelte -->
<script lang="ts">
  import { koan } from "koan-client";

  const todos = koan.todos.watch();
</script>

{#if $todos.loading}
  <p>Loading...</p>
{:else}
  <ul>
    {#each $todos.items as todo (todo.id)}
      <li>{todo.title}</li>
    {/each}
  </ul>
{/if}
```

The store meets Svelte's readable-store contract (`subscribe` calls back immediately and returns
an unsubscribe function), so the `$todos` auto-subscription works in Svelte 5 and Svelte 4 and
unsubscribes when the component is destroyed.

### 6. Vue 3 - `shallowRef`

```ts
// vite.config.ts: replace react() with vue()
import vue from "@vitejs/plugin-vue";
```

```vue
<!-- TodoList.vue -->
<script setup lang="ts">
import { onScopeDispose, shallowRef } from "vue";
import { koan } from "koan-client";

const todos = koan.todos.watch();
const snap = shallowRef(todos.getSnapshot());
onScopeDispose(todos.subscribe((s) => { snap.value = s; }));
</script>

<template>
  <p v-if="snap.loading">Loading...</p>
  <ul v-else>
    <li v-for="todo in snap.items" :key="todo.id">{{ todo.title }}</li>
  </ul>
</template>
```

Snapshots are frozen and replaced on every change, so `shallowRef` is the right container: Vue
re-renders on the new reference without deep-proxying the items.

### 7. Optimistic updates with rollback

On a writable Entity the store also carries `mutateOptimistic(apply, action)`. `apply(items)` returns
the new item list and is published immediately; then `action()` runs. If `action()` rejects, the
store restores the previous items, replays any live changes that arrived meanwhile on top of them,
publishes the error, and rethrows. If it succeeds and no live stream is connected, the store
refreshes from the server; if a stream is connected, a previous `error` is cleared. The result of
`action()` is returned. On a closed store `mutateOptimistic` rejects without touching the list.

```ts
import { koan } from "koan-client";

const todos = koan.todos.watch();
type Todo = ReturnType<typeof todos.getSnapshot>["items"][number];

export async function toggle(todo: Todo) {
  await todos.mutateOptimistic(
    (items) => items.map((t) => (t.id === todo.id ? { ...t, done: !t.done } : t)),
    () => koan.todos.save({ ...todo, done: !todo.done }),
  );
}
```

`save` on a listed item upserts by id with no concurrency check: listed items carry no `$etag`. If
the server refuses the write (validation, access, or any other `KoanApiError`) or the network fails,
the store restores the previous items and the checkbox flips back on its own. For optimistic
concurrency, pass `{ ifMatch }` taken from a `get()` response, or call `update(id, entity, { ifMatch })`;
a version mismatch is refused with `412`. A failed follow-up refresh after a successful `action()` is
published on `snapshot.error` and does not reject the mutation.

### 8. Read-only Entities

An Entity declared `[Storage(ReadOnly = true)]` (see [adopt and migrate legacy SQL
databases](adopt-and-migrate-legacy-databases.md)) gets a `watch()` store without
`mutateOptimistic`, typed as `KoanWatchStore<T>` instead of `KoanWritableWatchStore<T>`. Calling a
mutation helper on it is a compile error in TypeScript and an absent member in JavaScript - the same
truth the server enforces with HTTP `405`.

## Prove it

1. **Behavior** - with the host and `npm run dev` running, open the Vite page, create a todo with
   `curl -X POST http://localhost:5000/api/todos -H "Content-Type: application/json" -d '{"title":"Ship it"}'`,
   and watch it appear without a reload; the snapshot reports `connected: true`.
2. **Composition** - fetch `http://localhost:5000/_koan/client.d.ts` and confirm it declares
   `KoanWatchSnapshot<T>`, `KoanWatchStore<T>`, `KoanWritableWatchStore<T>`, and a `watch(...)`
   member on each listable Entity; the TypeScript compiler accepts `koan.todos.watch()` in your
   components.
3. **Correction** - remove `[StreamChanges]` and restart: the page still loads its list,
   `connected` stays `false`, and new rows appear only after `refresh()`. Make an `action()` reject
   inside `mutateOptimistic` and confirm the list rolls back and `error` is set.

## Boundaries

- `/_koan/client.mjs` and `/_koan/client.d.ts` are served automatically in `Development`. A
  production build that loads the module needs `Koan:Web:ExposeTypedClient` enabled on that host, and
  that exposes the API's shape to anyone who can reach it - opt in deliberately (see [publish OpenAPI
  contracts and typed clients](publish-api-contracts-and-clients.md)).
- A store mirrors `list(params)` plus streamed changes. It does not page, sort, or re-filter streamed
  items on the client; use `list` parameters and separate stores for different views.
- `close()` is permanent; unsubscribing is the normal cleanup.
- The downloaded `.d.ts` is a snapshot of the server's surface. Re-run the `curl` command after
  adding or changing Entities.
- Authorization is the server's: `[Access]` and `EntityAccess<T>` rules govern every request a store
  makes.

## Interacts with

**Typed clients and contracts.** `watch()` sits beside `list`, `get`, `save`, `patch`, `remove`,
`transition`, and `live()` on the same generated client - see [publish OpenAPI contracts and typed
clients](publish-api-contracts-and-clients.md).

**Embedded frontends.** Static pages in `wwwroot/` can import `/_koan/client.mjs` and use `watch()`
directly with no toolchain - see [give the application a web frontend](serve-a-web-frontend.md).

**Legacy tables.** Read-only Entities over adopted tables are watchable and never offer mutation
helpers - see [adopt and migrate legacy SQL databases](adopt-and-migrate-legacy-databases.md).
