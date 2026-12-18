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

The runtime acquires the same Redis room lease used by join/start/close, checks room lifecycle and player membership, returns the stored response for a repeated command ID scoped to its submitting member, rejects stale expected versions, invokes the selected module, then atomically commits the next session version, idempotency record, and outbox entries. Redis uses a Lua compare-and-swap script so two API instances cannot both advance the same version. Public events are appended to a Redis Stream in the same Lua transaction as the state/version/idempotency commit. A hosted consumer-group worker delivers them to SignalR and acknowledges entries only after successful sends; unacknowledged entries remain pending for retry. The SignalR Redis backplane distributes sends across API instances. This is at-least-once delivery, so clients must deduplicate by room/version/event identity. Recipient-addressed private events are routed to member groups, but authenticated member-group joining is not implemented yet. Clients should apply events only when their version is the next expected version and refresh projected state after a gap.

Alias v1 now validates that only the active player on the active team can submit `alias.correct` or `alias.skip`, enforces the configured turn deadline, alternates turns between teams, tracks scores, and marks the session complete at the target score. A server-side timer worker reads Redis sorted-set deadlines and submits a system-only `alias.timeout` transition; the game module exposes generic scheduled actions (action ID, deadline, command type, payload) through an optional runtime contract, so the platform does not hardcode Alias-specific timer behavior. Timer schedule/cancel instructions are emitted through the durable outbox, so they recover after process restarts. Card content/deck distribution and full round progression are not implemented yet.

## Redis and local development

Redis is the default adapter for both room snapshots and game sessions. Start it with:

```bash
docker compose up -d redis
```

The Redis volume enables AOF persistence. Configure `ConnectionStrings:Redis` to point at the Redis endpoint. Room join/start/close operations share a Redis lease lock across API instances. In-memory repositories remain available as development/test adapters but are no longer registered by default.

## Current production boundaries

Redis persistence and atomic session command commits are implemented, but Redis is not a substitute for a relational system of record for future platform data. Room state and initial game session are still written as two separate operations, so a process/storage failure between them can leave a partially completed launch. Redis room snapshots use distributed leases for current mutation endpoints; new mutation endpoints must use the same lock. Authentication is not implemented: member IDs remain request values, and room SignalR joining is not yet authorized. Member-group joining is deliberately not exposed until identity verification exists. Command-event delivery now has a Redis Streams outbox and SignalR Redis backplane. The worker retries pending entries owned by its stable instance name (`OKPARTY_INSTANCE_ID`, defaulting to machine name); operational recovery/reclaim for entries owned by a permanently lost instance still needs an XAUTOCLAIM-based sweeper. Launch-time events are committed through the same Redis Streams outbox. Authentication and a transactional SQL source of record remain future work.
