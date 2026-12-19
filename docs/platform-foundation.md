# Platform foundation — baseline

## Scope

This foundation establishes the contracts and hosting shape required by the first game. The implementation has progressed beyond the original in-memory baseline: PostgreSQL persistence and Redis-backed coordination are now part of the default backend composition. Production identity and complete game-specific role workflows remain unfinished.

## Core concepts

- **Room**: a bounded multiplayer space with a stable code, shared lifecycle, members, and selected game setup.
- **Member**: a user or guest identity attached to a room. The current implementation creates member IDs but does not yet authenticate them.
- **Platform role**: host, player, or spectator; governs access to room-level operations.
- **Game role**: a game-owned role such as a secret role or team assignment; distinct from platform membership roles.
- **Game module**: a versioned implementation of game rules and viewer-specific state projection.
- **Command**: a client request with a unique ID and expected session version.
- **Event**: a server-authored fact emitted after a valid state transition.

## Contracts

Game modules implement `IGameModule`. The platform passes a command context and immutable JSON payload; the module returns an explicit result with state and events. A module must not reference ASP.NET Core or SignalR.

Game definitions and presets describe player limits, host participation, spectator policy, capabilities, settings defaults/schema, and game-role metadata. These are game-owned differences; they must not expand the shared Room aggregate with per-game fields.

## Room and session lifecycle

Room lifecycle: `Waiting` → `InGame` → `Closed` (with any rematch/reset transition explicitly defined by the platform lifecycle contract).

The game module owns game-specific session transitions. The room runtime controls membership and room lifecycle; it does not duplicate game-specific rules.

## Current implementation

- API host: ASP.NET Core minimal API and SignalR.
- Contracts: module interface, command context, result, event envelope, game definitions, presets, and viewer projection.
- Domain: room aggregate, platform membership roles, and lifecycle.
- Alias: a self-contained first game module with an initial turn/scoring state machine.
- Persistence: PostgreSQL room/session repositories and transactional launch/command commits.
- Coordination/realtime: Redis distributed locks, timer queue, Streams transport, and SignalR Redis backplane.
- Tests: Alias unit tests and PostgreSQL/Redis infrastructure integration tests.

## Production readiness checklist

- [ ] Trusted guest identity and token lifecycle; remove client-supplied MemberId as an authorization source.
- [ ] Secure reconnect and authorized SignalR room/member groups.
- [ ] Complete game-role assignment, persistence, and per-command permission policies.
- [ ] Mandatory viewer-specific state projection and private-event tests.
- [ ] Rate limits and abuse controls.
- [ ] Alias deck/card content, complete round flow, host controls, and results.
- [ ] Frontend and browser end-to-end tests.
- [ ] Load, chaos, reconnect, and concurrency tests.
- [ ] Data retention, deletion, and privacy workflows.
