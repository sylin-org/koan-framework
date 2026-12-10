---
id: AI-0050
slug: a-prompt-carries-its-author-and-a-source-declares-its-reach
domain: AI
status: Accepted
date: 2026-12-09
title: A prompt carries who authored it, a source declares what it can reach, and the route is not a wire field
related:
  - AI-0035
  - ARCH-0128
  - ARCH-0148
  - SEC-0039
---

# AI-0050: A prompt carries who authored it, a source declares what it can reach, and the route is not a wire field

Supersedes the wire exposure in AI-0035 (still Proposed). The in-process override it describes is
kept.

## Context

Three facts about AI routing do not meet.

1. **The route is a field on the request.** `OverrideUrl` and `OverrideProvider` are public members
   of `AiChatRequest`, `AiEmbeddingsRequest` and `EmbedOptions`. AI-0035 meant them as an
   in-process escape hatch, and the only in-process callers are `AiConversationBuilder.WithUrl` and
   `Ai.Embed`. `Koan.AI.Web` binds the whole request type from the body, so the same members are a
   wire input. The override path skips election, the source gate and the per-source concurrency cap.

2. **A source does not say what it is.** A subscription CLI and a model endpoint are both an
   `IChatStream` behind an `AiProfile`. The profile records the login class (`Transport`) and output
   limits. Whether the source is a program that can read files and run tools on the host appears
   only as argv literals in each adapter, and those differ: one chat path passes a sandbox and an
   empty tool list, another passes neither.

3. **A request does not say who wrote it.** `AiChatRequest` and `AiConversationContext` carry no
   caller and no origin. The router cannot tell a prompt the application composed from one a remote
   caller typed. `Koan.Web` already stamps an unforgeable origin tier on a principal; `Koan.AI`
   references only `Koan.Core` and cannot see it.

**The business sentence:** an application can expose chat to its users without also handing them the
host, the network, or the bill.

## Decision

1. **The route leaves the wire contract.** `OverrideUrl` and `OverrideProvider` are removed from the
   request and options types. The in-process override becomes a route hint held by
   `AiConversationBuilder` and passed to the router beside the request, not inside it. A request
   that arrives over HTTP or MCP has no member that names a URL.

2. **A source declares its reach.** `AiProfile` gains `Reach`: `Model` (answers from weights; no
   access to the host) or `HostAgent` (a program that can act on the machine it runs on). The four
   subscription CLI adapters declare `HostAgent`. This is a declaration by the adapter about itself,
   in the capability vocabulary adapters already own.

3. **A prompt carries its author.** `AiConversationContext` gains `Author`: `Application` (default)
   or `Caller`. `Koan.AI.Web` and the MCP AI-work executor set `Caller` on what they bind. The type
   lives in `Koan.AI`; no reference to `Koan.Web` is added.

4. **Eligibility is decided where election is.** `AiCategoryRouter` does not elect a `HostAgent`
   source for a `Caller` prompt unless that source's options say so (`AllowCallerPrompts`, a
   `KoanMagic` with consent, off by default in every environment). An explicit route hint to such a
   source is refused the same way, with a refusal that names the option.

5. **A `HostAgent` adapter runs each verb in its narrowest mode.** Chat passes the CLI's sandbox and
   no-tools flags where the CLI has them. A verb that needs write access or disabled prompts
   (image generation on some CLIs) is a separate consent on that adapter's options and is never
   reachable from a `Caller` prompt. The child process receives a declared environment, not the
   parent's.

6. **An agent runs only tools it was offered.** `AiAgent` checks a model-returned tool name against
   the list it advertised before executing it.

7. **Deferred, named:** a per-caller budget. `AiProviderGate` caps concurrency per source and
   `Koan.Web` has an opt-in rate limiter; neither is a cost ceiling. One limiter owner for AI, MCP,
   media rendering and the auth endpoints is a decision of its own and is listed in the hardening
   plan.

## Consequences

- **Positive:** the SSRF path is removed by shape: there is no field to set. The override keeps
  working for the application code that uses it.
- **Positive:** an application that adds a subscription CLI for its own batch work does not thereby
  expose it to chat users.
- **Limit, stated plainly:** `Author` defaults to `Application`. An application that passes a user's
  text to `Ai.Chat` from its own controller is the author as far as the framework can tell. The
  guarantee covers the surfaces Koan projects. The guide must say this.
- **Breaking:** `OverrideUrl` and `OverrideProvider` disappear from three public types. A host that
  routes chat users to a subscription CLI must opt in.

## Coalescence

- **Owner:** `Koan.AI` (`AiProfile`, `AiConversationContext`, `AiCategoryRouter`,
  `AiSourceComposition`); adapters declare `Reach`.
- **Closest pattern:** `AiProfile.Gate` as a `KoanMagic` evaluated at composition; `AiTransport`.
  `Reach` is not folded into `Transport` because a login class and host access are different facts.
- **Deletes:** the override branch in `ResolveChat` and its embeddings twin as request-driven paths.

## References

- AI-0035; ARCH-0148.
