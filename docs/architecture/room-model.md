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

The runtime checks room lifecycle and player membership, returns the stored response for a repeated command ID, rejects stale expected versions, invokes the selected module, then atomically commits the next session version and idempotency record. Redis uses a Lua compare-and-swap script so two API instances cannot both advance the same version. Public events are broadcast to the room group; recipient-addressed private events go to a member group. Clients should apply events only when their version is the next expected version and refresh the projected state after a gap.

### Persistence and local development

Redis is now the default adapter for both room snapshots and game sessions. Start it with:

```bash
docker compose up -d redis
```

The Redis volume enables AOF persistence. Configure `ConnectionStrings:Redis` to point at the Redis endpoint. In-memory repositories remain available as development/test adapters but are no longer registered by default.

## Current production boundaries

Redis persistence and atomic session command commits are implemented, but Redis is not a substitute for a relational system of record for all future platform data. Room mutations still need a distributed lock or aggregate-level CAS to prevent concurrent join/start lost updates. Room transition and initial session creation are not yet a single atomic transaction. Authentication is not implemented: member IDs are still request values, and SignalR group-join methods need authorization before exposure to untrusted clients. The current Alias module is a minimal vertical slice, not a complete Alias game: card content, timer lifecycle, turn rotation, team setup UX, and full scoring/round completion remain to be implemented. Realtime delivery is best-effort; a durable transactional outbox is the next production-hardening step.
