# Platform foundation — baseline

## Scope

This foundation establishes the contracts and hosting shape required by the first game. It does not yet deliver production identity, persistence, distributed room ownership, billing, or media storage.

## Core concepts

- **Room**: a bounded multiplayer space with a code, lifecycle, members, and one active game session.
- **Member**: a user or guest identity attached to a room with a role.
- **Role**: host, player, or spectator. Authorization is enforced server-side.
- **Game module**: a versioned implementation of game rules and role-specific state projection.
- **Command**: a client request with a unique ID and expected session version.
- **Event**: a server-authored fact emitted after a valid state transition.

## Contracts

Game modules implement `IGameModule`. The platform passes a command context and immutable JSON payload; the module returns an explicit result with state and events. A module must not reference ASP.NET Core or SignalR.

## Room and session lifecycle

Room lifecycle: `Waiting` → `InGame` → `Waiting`, or `Closed`.

A game session lifecycle is owned by the game module. The room runtime controls membership and room lifecycle; it does not duplicate game-specific rules.

## Initial implementation boundaries

- API host: ASP.NET Core minimal API and SignalR registration.
- Contracts: module interface, command context, result, event envelope, and player projection.
- Domain: identifiers and role/lifecycle enums.
- Alias: a self-contained first game module.
- Infrastructure: initially in-memory only. Replace adapters without changing game rules.

## Production readiness checklist

- [ ] PostgreSQL repositories and migrations.
- [ ] Redis-backed distributed room ownership and presence.
- [ ] Durable command idempotency and event/outbox transaction.
- [ ] Authentication, guest identity, and token lifecycle.
- [ ] Rate limits and abuse controls.
- [ ] Structured logs, traces, metrics, and dashboards.
- [ ] Load, chaos, reconnect, and concurrency tests.
- [ ] Data retention, deletion, and privacy workflows.
