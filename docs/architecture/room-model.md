# Room model and game-specific configuration

## Design rule

A room is a platform aggregate with a stable common core. It is not a universal container for every game's rules. The selected game declares its capabilities, launch presets, game-specific settings, and validation rules through contracts in `OkParty.Contracts`.

## Platform room core

Rooms own their common identity, join code, host and members, platform roles (host/player/spectator), lifecycle, selected game/preset, and normalized setup. Game-specific roles and rules remain inside each game module. A host may participate as a player or manage a room without playing.

## Game definitions and presets

Each game implements `IGameDefinition`, `IGamePresetProvider`, and `IGameModule`. The catalog exposes definitions and presets to clients. Presets declare player bounds, host participation, spectator policy, defaults, and settings schema. The platform validates the actual participant count again at launch.

## Game runtime

The platform owns command transport, room membership checks, optimistic concurrency, idempotency, persistence, and SignalR delivery. The game module owns command semantics, game state transitions, game-specific authorization, event generation, teams, scoring, turns, and hidden information. Room roles must never be confused with game-defined roles.

### Command protocol

`POST /api/v1/rooms/{code}/commands` accepts:

```json
{
  "memberId": "member-id",
  "commandId": "client-generated-stable-id",
  "expectedVersion": 4,
  "commandType": "alias.correct",
  "payload": {}
}
```

The runtime checks room lifecycle and player membership, returns the stored response for a repeated command ID, rejects stale expected versions, invokes the selected module, then atomically commits the next session version and idempotency record. Redis uses a Lua compare-and-swap script so two API instances cannot both advance the same version. Public events are broadcast to the room group; recipient-addressed private events are routed to member groups once authenticated member-group joining is implemented. Clients should apply events only when their version is the next expected version and refresh projected state after a gap.

Alias v1 now validates that only the active player on the active team can submit `alias.correct` or `alias.skip`, enforces the configured turn deadline, alternates turns between teams, tracks scores, and marks the session complete at the target score. Card content/deck distribution is not implemented yet.

## Redis and local development

Redis is the default adapter for both room snapshots and game sessions. Start it with:

```bash
docker compose up -d redis
```

The Redis volume enables AOF persistence. Configure `ConnectionStrings:Redis` to point at the Redis endpoint. Room join/start/close operations share a Redis lease lock across API instances. In-memory repositories remain available as development/test adapters but are no longer registered by default.

## Current production boundaries

Redis persistence and atomic session command commits are implemented, but Redis is not a substitute for a relational system of record for future platform data. Room state and initial game session are still written as two separate operations, so a process/storage failure between them can leave a partially completed launch. Redis room snapshots use distributed leases for current mutation endpoints; new mutation endpoints must use the same lock. Authentication is not implemented: member IDs remain request values, and room SignalR joining is not yet authorized. Member-group joining is deliberately not exposed until identity verification exists. Realtime delivery is best-effort; a durable transactional outbox is the next production-hardening step.
