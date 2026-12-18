# Architecture overview

## Goals

1. Keep the platform deployable and operable as one service while preserving clear module boundaries.
2. Make game rules deterministic and testable without HTTP, SignalR, Redis, or database dependencies.
3. Treat room state as authoritative server-side state; clients submit commands, never trusted state mutations.
4. Support different projections for host, player, and spectator roles.
5. Make retries safe through command identity and idempotency.
6. Allow infrastructure to evolve without rewriting game modules.

## Runtime boundaries

- **API host** — composition root, HTTP endpoints, SignalR hubs, authentication and middleware.
- **Identity** — users, guests, sessions, and identity linking.
- **Rooms** — room lifecycle, membership, roles, access codes, and room-level settings.
- **Realtime** — connection lifecycle, group routing, fan-out, and reconnect coordination.
- **Games** — game catalog, module contracts, game sessions, commands, events, and player projections.
- **Campaigns** — multi-round and multi-game orchestration.
- **Content** — packs, prompts, localization, and moderation metadata.
- **Media** — upload authorization and object-storage metadata.
- **Entitlements** — feature access and plan checks.

Modules depend on shared contracts and domain primitives. Avoid direct dependencies between module persistence implementations.

## State ownership

PostgreSQL is the durable source of truth for accounts, room metadata, game definitions, and persisted session snapshots/events where required. Redis may be used for ephemeral coordination, presence, distributed locks with bounded leases, and hot room state. Redis is not the only copy of business-critical data.

A room runtime owns the in-memory working state for an active room. It serializes commands per room and emits versioned events. Persistence and realtime delivery are adapters around that runtime.

## Command flow

1. Authenticate the connection and resolve its room membership.
2. Validate command envelope, membership, role, and game phase.
3. Deduplicate by command ID within the defined retention window.
4. Apply the command to the authoritative aggregate.
5. Persist state/event changes and an outbox record atomically when durable storage is enabled.
6. Publish the resulting event to authorized projections.
7. Return an acknowledgement containing the command ID and resulting version.

The initial in-memory implementation is a development adapter, not a multi-instance production guarantee.

## Security invariants

- Never trust client-supplied scores, turn ownership, timers, or phase transitions.
- Validate authorization at command execution, not only at connection time.
- Do not broadcast private answers or hidden role data to a room-wide channel.
- Treat room codes as discoverable identifiers, not authentication credentials.
- Rate-limit room creation, joins, and command submission.
- Keep secrets out of source control and logs.

## Deployment evolution

Start with one API process and PostgreSQL. Add Redis when horizontal scale or distributed coordination requires it. Keep object storage behind a media abstraction. Introduce background workers for outbox delivery, media processing, and scheduled campaign work when operationally justified.
