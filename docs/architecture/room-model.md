# Room model and game-specific configuration

## Design rule

A room is a platform aggregate with a stable common core. It is not a universal container for every game's rules. The selected game declares its capabilities, game rules/settings, game-specific roles, and validation rules through contracts in `OkParty.Contracts`.

## Platform room core

Every game uses the same room foundation:
- stable room ID and short join code;
- host identity and shared member collection;
- platform membership roles (`Host`, `Player`); only the host member owns the `IsBigScreen` presentation flag;
- member display name and connection status;
- room lifecycle and creation timestamp;
- selected game and normalized game rules/settings;
- join URL / QR payload derived from the room code.

Game-specific rules do not become hard-coded platform behavior. The room may persist opaque pre-launch assignment metadata (currently an optional team ID on a member) so a host's lobby configuration survives reconnects and can be passed to the selected game at launch. The game module remains responsible for interpreting and validating those assignments.

## Game definitions and rules

Each game implements `IGameDefinition` and `IGameModule`. There is no preset/profile abstraction: every launch variant is represented by the game's own normalized rules/settings document. A game definition exposes its participant bounds, capabilities, supported content types, default rules, and settings validation. If a game needs distinct launch styles, those are ordinary rule fields validated by the game module.

The platform validates the game's rules when creating or updating a room and validates the actual game participant count at launch. A room's selected game and rules are mutable setup, not the room's identity; the room code and membership remain stable when the host changes the selected activity while waiting. The aggregate exposes one `PlayerCount` calculation for platform capacity: all Player members plus the host only when the host participates and is not in BigScreen mode. Game-specific eligibility (for example, a Jeopardy contestant versus its game host) belongs to the game module and does not change platform membership or capacity. Only the host can switch the room's display mode; a BigScreen is not a separate room member.

Platform roles and game roles are different namespaces. A room host can be a non-playing host at the platform level while a game independently assigns in-game roles to eligible participants.

## Game runtime

The platform owns command transport, room membership checks, host-only lobby management (member removal, match setup changes, and opaque team assignment persistence), optimistic concurrency, idempotency, persistence, and realtime delivery. The game module owns command semantics, game state transitions, interpretation of team assignments, scoring, turns, and hidden information.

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

Alias v1 supports balanced or host-configured manual assignment to two teams, custom team names, host participation settings, player management, and lobby-time match settings. At launch the module validates that both teams are represented and every participant has an assignment in manual mode. Only the active player on the active team can submit player turn commands; the host can use explicit host controls for correct/skip/penalty and pause/resume. The module enforces turn deadlines, rotates turns between teams, tracks scores, and completes at the target score or when the deck is exhausted.

## Persistence and local development

PostgreSQL is the current durable source of truth for room snapshots and game sessions. Redis is used for distributed room locks, SignalR scale-out, server-side timer scheduling, and Streams-based event transport. See [persistence and runtime infrastructure](persistence.md) for transaction boundaries and local setup.

## Current production boundaries

The platform now has trusted guest identity, same-device reconnect, account linking, and identity-authorized SignalR room membership. Continue to harden Origin/CSRF protections, rate limits, and production deployment settings before public launch.

Game-role descriptors and assignments remain game-owned metadata; platform roles are limited to Host and Player. Alias card words and forbidden-word lists are stored in the session snapshot, but viewer-specific projection removes the deck and exposes only the active card to its explaining player. Teammates and Big Screen receive no secret card data.

The API currently registers PostgreSQL repositories and a PostgreSQL launch committer. Redis is an operational coordination layer, not the default room/session database. Room snapshots carry an optimistic version; every update and launch commit compares the expected version in PostgreSQL. Redis room leases are renewed while held, while the database version prevents a stale writer from committing after a lease is lost. SignalR connections are tracked per member, so one disconnected tab does not mark a member offline while another connection remains active.
