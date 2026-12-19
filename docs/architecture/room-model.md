# Room model and game-specific configuration

## Design rule

A room is a platform aggregate with a stable common core. It is not a universal container for every game's rules. The selected game declares its capabilities, launch presets, game-specific settings, roles, and validation rules through contracts in `OkParty.Contracts`.

## Platform room core

Every game uses the same room foundation:
- stable room ID and short join code;
- host identity and shared member collection;
- platform membership roles (`Host`, `Player`, `Spectator`) plus a per-device `IsBigScreen` presentation mode;
- member display name and connection status;
- room lifecycle and creation timestamp;
- selected game, selected preset, and normalized game setup;
- join URL / QR payload derived from the room code.

Game-specific rules do not become hard-coded platform behavior. The room may persist opaque pre-launch assignment metadata (currently an optional team ID on a member) so a host's lobby configuration survives reconnects and can be passed to the selected game at launch. The game module remains responsible for interpreting and validating those assignments.

## Game definitions and presets

Each game can implement `IGameDefinition`, `IGamePresetProvider`, and `IGameModule`. The catalog exposes definitions and presets to clients. Presets declare player bounds, host participation, spectator policy, default settings, and a settings schema. Game definitions may also describe capabilities and game-specific roles.

The platform validates the selected preset and normalized settings when creating a room. A room's selected game/preset is mutable setup, not the room's identity; the room code and membership remain stable when the host changes the selected activity while waiting. It validates the actual participant count again at launch, because the room's membership can change after creation. The host is counted as a participant only when the preset/setup says the host participates as a player and the host device is in Player mode. Any member device in Big Screen mode is excluded from player limits and game participant lists. Big Screen receives the shared projection and never the active secret word; host authority remains independent from presentation mode.

Platform roles and game roles are different namespaces. A room host can be a non-playing host at the platform level while a game independently assigns in-game roles to eligible participants.

## Game runtime

The platform owns command transport, room membership checks, host-only lobby management (member removal, player/spectator role changes, match setup changes, and opaque team assignment persistence), optimistic concurrency, idempotency, persistence, and realtime delivery. The game module owns command semantics, game state transitions, interpretation of team assignments, scoring, turns, and hidden information.

Every state response must be projected for the requesting viewer. Every private event must be routed only to its intended authenticated recipient. Returning the full internal game state from a projection is safe only while the game has no hidden information; it must not become the default pattern for games with secret words, cards, or roles.

### Command protocol

The current command request shape is:

```json
{
  "commandId": "client-generated-stable-id",
  "expectedVersion": 4,
  "commandType": "alias.correct",
  "payload": {}
}
```

The server resolves the caller from the verified guest/user cookie and ignores client-supplied member IDs for authorization. Game command execution re-resolves the member from that identity before applying role and game-specific checks.

The runtime acquires a room lease, checks room lifecycle and membership, returns a stored response for a repeated command ID, rejects stale expected versions, invokes the selected module, and commits the next session version, idempotency record, and outbox entries. Clients must deduplicate at-least-once event delivery by room/version/event identity and refresh projected state after a version gap.

Content packs are stored in room snapshots as version-pinned, opaque JSON payloads with content type and schema version. A game definition declares the content types it accepts; the platform verifies ownership, draft status, registered schema validation, and game compatibility without parsing game-specific payloads. Alias v1 declares support for alias.words and interprets that payload inside its own module.

Alias v1 supports balanced or host-configured manual assignment to two teams, custom team names, host participation settings, player/spectator management, and lobby-time match settings. At launch the module validates that both teams are represented and every participant has an assignment in manual mode. Only the active player on the active team can submit player turn commands; the host can use explicit host controls for correct/skip/penalty and pause/resume. The module enforces turn deadlines, rotates turns between teams, tracks scores, and completes at the target score or when the deck is exhausted.

## Persistence and local development

PostgreSQL is the current durable source of truth for room snapshots and game sessions. Redis is used for distributed room locks, SignalR scale-out, server-side timer scheduling, and Streams-based event transport. See [persistence and runtime infrastructure](persistence.md) for transaction boundaries and local setup.

## Current production boundaries

The platform now has trusted guest identity, same-device reconnect, account linking, and identity-authorized SignalR room membership. Continue to harden Origin/CSRF protections, rate limits, and production deployment settings before public launch.

The game-role descriptors are metadata only; a complete universal game-role workflow is still required. Alias card words and forbidden-word lists are stored in the session snapshot, but viewer-specific projection removes the deck and exposes only the active card to its explaining player. Teammates and Big Screen receive no secret card data.

The API currently registers PostgreSQL repositories and a PostgreSQL launch committer. Redis is an operational coordination layer, not the default room/session database. Big Screen device mode is stored in the room snapshot and can be changed while the room is waiting; it is excluded from player counts and receives a secret-free projection.
