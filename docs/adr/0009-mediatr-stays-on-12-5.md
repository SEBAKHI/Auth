# ADR 0009: MediatR stays on 12.5.0, its last release under Apache-2.0

## Status

Accepted — 2026-12-24 (OI-282).

## Context

MediatR carries every command, query and event of the API from the caller to its handler. Up to 12.5.0 (April 2025) it is licensed under Apache-2.0. Since 13.0.0 (July 2025) it comes under one of two licences: the Reciprocal Public License 1.5, for those who release the source of the software they build with it, or a commercial licence with a key.

This repository is MIT. Whoever uses it should not have to accept either condition because of one library inside it. It referenced 14.2.0, and used nothing that 12.5.0 does not have: the same code compiles against both. `MediatR.Contracts` 2.0.1, which the Domain references, is Apache-2.0 and is the version 12.5.0 asks for.

## Decision

- `Auth.Application` and `Auth_API` reference MediatR 12.5.0.
- `.github/dependabot.yml` ignores 13.0.0 and later. A fix inside 12.x would still be proposed.
- An event handler is registered once. Since 14.1 the library calls a handler that is registered twice only once; 12.5.0 calls it twice. `IsolatingNotificationPublisherTests` keeps the API to one scan and no registration by hand.

## Consequences

**Positive**

- The library asks nobody for a key, nor for the source of what they build with it.
- The API no longer writes the library's licence notice in its log, and the library no longer brings `Microsoft.IdentityModel.JsonWebTokens` with it.

**Negative**

- No update has come to 12.x since April 2025, and none is expected. Each .NET upgrade is ours to test against it.
- The ignored versions include a security fix that exists only in 13 or later. The scheduled dependency audit still reports the vulnerability itself.

## What opens this again

- A vulnerability in 12.5.0 with no fix inside 12.x.
- A .NET release that 12.5.0 does not run on.

The choice is then between the commercial licence and code of our own for the few parts in use: sending a request, publishing an event, and the pipeline behaviors.

## Alternatives considered

- **A commercial licence now.** It would buy updates this code has no use for, and pass a condition on to everybody who runs it.
- **Another library, or our own dispatcher, now.** It would touch every handler, to gain nothing that 12.5.0 does not give.

## References

- [MediatR 12.5.0](https://github.com/LuckyPennySoftware/MediatR/releases/tag/v12.5.0) and [13.0.0](https://github.com/LuckyPennySoftware/MediatR/releases/tag/v13.0.0), where the licence changes
- [MediatR 14.1.0](https://github.com/LuckyPennySoftware/MediatR/releases/tag/v14.1.0), which calls a doubled handler once
