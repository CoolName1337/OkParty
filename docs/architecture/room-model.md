# Room model and game-specific configuration

## Design rule

A room is a platform aggregate with a stable common core. It is not a universal container for every game's rules. The selected game module owns game-specific validation, role semantics, presets, and runtime state.

## Three layers

### 1. Platform room core

Shared across games: opaque room ID, human-friendly join code, join URL and QR payload, host and member identities, display names, presence and reconnect lifecycle, common platform membership roles (host/player/spectator), room lifecycle, timestamps, region, visibility and access policy, selected game ID and preset ID.

Room codes are discoverable locators, not credentials. Membership must be authorized independently. The platform host role is separate from game participation: a host may participate as a player or manage the room without playing.

### 2. Game setup

A versioned, game-owned configuration document contains the preset identifier, game-specific settings, player-count constraints, host participation choice, spectator support, and game-specific role/team options or launch parameters.

The initial API keeps generic JSON settings and explicit player bounds. Production contracts should add a configuration schema/version and ask the game module to validate and normalize settings before accepting a room.

Presets are definitions owned by a game module/catalog, not hard-coded platform enums. Examples: a three-player preset, team mode, or short-round preset.

### 3. Game runtime

After start, the game module owns its own state machine, roles, teams, turn rules, hidden information, scoring, and command authorization. A game role such as spy, judge, captain, or secret team member is not automatically a platform RoomRole.

## Invariants

- The platform host is distinct from game-defined roles and may opt out of player participation.
- Host/player/spectator are platform membership roles; a game can define additional roles without changing the room aggregate.
- Player limits apply to game participants, not spectators or a non-playing host.
- Only the host can start or close a room in this initial implementation.
- Start is rejected until the configured minimum player count is met.
- Room code and QR payload do not grant membership.
- Game setup is immutable after creation in this initial implementation.

## Current implementation boundary

The API includes a single-process in-memory development repository and basic create/join/start/close operations. It is not a production multi-instance runtime: there is no authentication, durable persistence, distributed concurrency control, rate limiting, game-module preset validation, QR image rendering, or full reconnect/presence expiry. QrPayload currently carries the join URL; the client renders that URL as a QR code. The current start endpoint changes the room lifecycle status; wiring it to the selected game's Start contract is the next integration step.
