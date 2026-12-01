---
id: WEB-0095
slug: universal-reactive-watch-store-and-spa-client-ergonomics
type: ARCHITECTURE
domain: web
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-01
last_updated: 2026-12-01
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: watch(params?) store emitted by KoanClientSurfaceBuilder into /_koan/client.mjs, KoanWatchSnapshot<T> / KoanWatchStore<T> / KoanWritableWatchStore<T> in /_koan/client.d.ts, LiveTypedWebClientSpec, and docs/recipes/connect-spa-frontends.md
title: Emit a framework-agnostic reactive watch() store (subscribe + getSnapshot) from /_koan/client.mjs for React, Svelte, and Vue single-page frontends
related:
  - WEB-0094
  - WEB-0092
  - WEB-0093
  - DATA-0183
  - ARCH-0128
---

# WEB-0095: Emit a framework-agnostic reactive watch() store (subscribe + getSnapshot) from /_koan/client.mjs for React, Svelte, and Vue single-page frontends

## Context

`WEB-0094` gave every Koan web host a zero-build live typed client: `GET /_koan/client.mjs` and
`GET /_koan/client.d.ts`, synthesized from the compiled MVC surface, with per-entity `list`, `get`,
`where`, `search`, `create`, `update`, `save`, `patch`, `remove`, `transition`, `transitions`, and
`live(onChange, params)` over `[StreamChanges]` SSE. `DATA-0183` (T3a) then made read-only storage
truthful on that surface: a read-only Entity's client omits every mutation member.

`live()` is callback-shaped. It hands the caller one mutable `items` array and expects the caller to
copy it into whatever state container the UI framework uses. Single-page application teams on Vite +
TypeScript + React, Svelte, or Vue therefore still wrote the same adapter in every project: wrap
`live()` in a framework hook or store, copy the array so the framework notices the change, track
loading and error state, open the stream only while something is on screen, close it afterwards,
and roll back an optimistic edit when the server refuses it. Each adapter was a fresh chance to get
React's tearing rules, Svelte's store contract, or EventSource cleanup wrong.

The three frameworks already agree on a small external-store shape:

- React 18/19 `useSyncExternalStore(subscribe, getSnapshot)` needs a `subscribe(onStoreChange)` that
  returns an unsubscribe function and a `getSnapshot()` that returns the **same reference** until the
  state changes. React ignores the argument passed to `onStoreChange` and re-reads `getSnapshot()`.
- Svelte's readable-store contract (Svelte 4 and the `$store` syntax kept in Svelte 5) needs a
  `subscribe(run)` that calls `run(currentValue)` synchronously and returns an unsubscribe function.
- Vue 3 adapts any subscribe function into a `shallowRef` in a few lines.

One object can satisfy all three, so the framework can ship it once instead of every application
writing it.

## Decision

1. **Every listable entity client gains `watch(params?)` (`Koan.Web`, `KoanClientSurfaceBuilder`).**
   Inside `createEntityClient(cfg)`, when `cfg.canList` is true, the generated module emits
   `api.watch = (params) => store`. Every existing member and its emitted text stays unchanged,
   `api.live =` is still emitted, and the T3a read-only gating (`canWrite`, `canPatch`, and
   `canDelete` false for read-only Entities) is untouched.

2. **The store is `subscribe` + `getSnapshot` + `refresh` + `close`.**
   - `subscribe(listener)` calls `listener(currentSnapshot)` synchronously once (the Svelte contract),
     then `listener(nextSnapshot)` on every state change, and returns an idempotent unsubscribe
     function. The synchronous first call is harmless to React: React ignores the argument and
     re-reads `getSnapshot()`, which returns the same reference, so no extra render happens.
   - `getSnapshot()` returns `Object.freeze({ items, loading, error, connected })`, where `items` is a
     shallowly frozen array (item objects are not frozen). The same object reference is returned
     until the state changes; every change publishes a new frozen snapshot and a new frozen `items`
     array. The initial snapshot is `{ items: [], loading: true, error: null, connected: false }`.
   - `refresh()` re-runs `api.list(params)` and publishes `{ items, loading: false, error: null }`;
     on failure it publishes the previous state with `loading: false` and the error, then rejects.
   - `close()` stops permanently: it closes the EventSource and drops every listener. A later
     `subscribe()` delivers the final snapshot once and returns a no-op unsubscribe; `refresh()`
     after `close()` resolves the current items without fetching.
   - Store members are closures, not `this`-based methods, so `store.subscribe` and
     `store.getSnapshot` work when passed detached, as `useSyncExternalStore` passes them.

3. **Activation is lazy and reference-counted.** Nothing is fetched and no EventSource opens until the
   first `subscribe()`. The first subscriber triggers `refresh()` and, when `cfg.hasStream`,
   `cfg.streamRoute`, and `globalThis.EventSource` are all present, opens the same stream URL with
   the same `withCredentials` rule as `live()`. The `open` event publishes `connected: true`; the
   `error` event publishes `connected: false` and leaves reconnection to the browser. `upserted` and
   `deleted` events merge exactly like `live()` (`envelope.data` / `envelope.key`, ids compared with
   `String(id)`). When the last subscriber unsubscribes, the EventSource closes and `connected`
   becomes false; a later subscriber re-activates the store with a fresh `refresh()` and stream.

4. **Without SSE the store degrades, it does not fail.** An Entity without `[StreamChanges]`, or a
   runtime without `EventSource`, gets the initial fetch plus manual `refresh()`; `connected` stays
   false.

5. **`mutateOptimistic(apply, action)` exists only on writable Entities.** It is emitted only when
   `cfg.canWrite || cfg.canPatch || cfg.canDelete`, so a read-only Entity's store never carries it.
   `apply(items)` returns the new items and is published immediately; then `action()` is awaited. On
   rejection the store rolls back to the pre-mutation items (unless a refresh or stream event already
   replaced the optimistic items, which are then kept), publishes the error, and rethrows. On
   success, if no live stream is connected, it awaits `refresh()` so the list reflects the server; a
   failed post-mutation refresh is published on `snapshot.error` and does not reject the mutation.
   It returns the action's result. Overlapping `refresh()` calls publish only the latest request's
   outcome, so a slow, older list response never overwrites a newer one.

6. **`/_koan/client.d.ts` declares the contract.** It exports `KoanWatchSnapshot<T>`,
   `KoanWatchStore<T>`, and `KoanWritableWatchStore<T>`, and each listable entity client declares
   `watch(params?: Record<string, unknown>)` returning `KoanWatchStore<Item>` for a read-only Entity
   or `KoanWritableWatchStore<Item>` for a writable one, with the same list item type `live()` uses.

7. **Framework bindings are documented, not packaged.** [Connect a React, Svelte, or Vue
   frontend](../recipes/connect-spa-frontends.md) shows the Vite proxy, the one-command `.d.ts`
   download, and the React `useSyncExternalStore`, Svelte `$store`, and Vue `shallowRef` bindings.

## Consequences

- **Positive:** React, Svelte, and Vue applications get live, SSE-synced Entity collections with zero
  framework-specific npm packages and no codegen step; the binding is one line in React and Svelte and
  three in Vue.
- **Positive:** Frozen, referentially stable snapshots make React tearing-safe by construction and let
  every framework detect change by reference.
- **Positive:** Lazy, reference-counted activation means a store created at module scope costs
  nothing until a component renders it, and the stream closes when nothing is watching.
- **Positive:** Read-only truth from `DATA-0183` carries through: a read-only Entity's store has no
  mutation helper in JavaScript or in its TypeScript type.
- **Negative / Neutral:** `close()` is permanent. Framework bindings that mount and unmount
  repeatedly (including React Strict Mode's development double-mount) should rely on unsubscribe
  for cleanup and reserve `close()` for a store that will never be used again. The originally
  proposed React binding `useEffect(() => () => todos.close(), [todos])` was intentionally dropped:
  a Strict Mode remount would close the store for good and leave it loading forever.
- **Negative / Neutral:** The store mirrors `list(params)`; it does not page, sort, or filter merged
  SSE events on the client. Paging and server-side filtering stay with `list` parameters.
- **Neutral:** `live()` remains for callback-style callers; `watch()` is additive.

## Alternatives considered

- **Framework packages (`@koan/react`, `@koan/svelte`, `@koan/vue`).** Rejected: three npm packages to
  version, publish, and keep in step with a client that is synthesized per host. The shared
  `subscribe` + `getSnapshot` shape already fits all three frameworks.
- **A codegen CLI that writes hooks into the frontend project.** Rejected: it reintroduces the build
  step `WEB-0094` removed, and generated files drift from the running host. `/_koan/client.d.ts` is
  downloaded on demand instead.
- **Signals (TC39 proposal, Preact, Solid, or Angular signals).** Rejected for now: there is no
  standard runtime signal primitive, and choosing one framework's signals would privilege it. A
  store with `subscribe` adapts to any signal library in a few lines.
- **Mutable `items` with change events (the `live()` shape).** Rejected for `watch()`: mutable arrays
  break reference-based change detection in React and Svelte and are the root of the adapter bugs
  this decision removes.

## Amendment (T6.5, 2026-12-01)

Principal Review of T6 found three coherence gaps between the list fetch and the change stream. The
decision stands; these rules refine items 3 and 5:

- **Stream deltas survive an in-flight refresh.** `upserted` and `deleted` events received while a
  `refresh()` is in flight still apply to the live snapshot, and are also buffered and replayed in
  order onto that refresh's list result before it publishes. An overlapping `GET` can no longer wipe
  a newer upsert or resurrect a deleted item. A failed or superseded refresh drops its buffer.
- **A reconnect resyncs.** The server's change stream has no replay buffer, so an `open` event that
  follows an `error` (the browser reconnected) triggers `refresh()`. The first `open` of an activation
  does not.
- **A superseded or post-`close()` refresh failure is not an error.** It resolves with the current
  items, publishes nothing, and never reaches `params.onError`; only the latest request's failure
  publishes `error` and rejects.
- **`mutateOptimistic` is coherent with the stream and with `close()`.** On a closed store it rejects
  before calling `apply` or `action`, and a late outcome after `close()` publishes nothing. On
  rejection the store restores the pre-mutation items with every stream delta received during the
  action replayed on top; if a refresh published during the action, the server's list wins and only
  the error is published; if another mutation overlapped it, the store publishes the error and
  refreshes rather than guessing. On success while connected it clears a prior `error`.
- **`subscribe()` notifies before it activates.** The listener receives the current snapshot first;
  if that first call closes the store, nothing activates and no stream opens.

## Coalescence

- **Owner:** `Koan.Web` (`KoanClientSurfaceBuilder` emits `watch()` into `/_koan/client.mjs` and its
  declarations into `/_koan/client.d.ts`).
- **Evidence:** `LiveTypedWebClientSpec` proves `watch()` emission in both artifacts, read-only
  omission of `mutateOptimistic`, and the unchanged `live()` contract.
- **Guidance:** [Connect a React, Svelte, or Vue frontend](../recipes/connect-spa-frontends.md).
