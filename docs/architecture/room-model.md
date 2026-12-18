# Room model and game-specific configuration

## Design rule

A room is a platform aggregate with a stable common core. It is not a universal container for every game's rules. The selected game declares its capabilities, launch presets, game-specific settings, and validation rules through contracts in `OkParty.Contracts`.

## Three layers

### 1. Platform room core

Shared across games: opaque room ID, human-friendly join code, join URL and QR payload, host and member identities, display names, presence and reconnect lifecycle, common platform membership roles (host/player/spectator), room lifecycle, timestamps, region, visibility and access policy, selected game ID and preset ID.

Room codes are discoverable locators, not credentials. Membership must be authorized independently. The platform host role is separate from game participation: a host may participate as a player or manage the room without playing.

### 2. Game definition and presets

Each game implements:

- `IGameDefinition`: stable game metadata, supported capabilities, global player bounds, game-defined roles, and validation/normalization of launch settings.
- `IGamePresetProvider`: the presets offered by that game, each with its own player bounds, host participation default, spectator policy, default settings, and JSON Schema settings description.
- `IGameModule`: the actual game state machine, commands, events, and viewer-specific state projection.

The API's `GameCatalog` combines definitions and preset providers. The client reads `GET /api/v1/games` to render the game catalogue and preset choices. Room creation selects a game and preset; the game validates the configuration and returns normalized settings. The platform stores the resolved preset ID, bounds, host participation, spectator policy, and normalized settings in the room setup.

Presets are game-owned data, not platform enums. New games can define different requirements without changing the room aggregate or adding game-specific conditionals to the platform.

### 3. Game runtime

After start, the game module owns its own state machine, game roles, teams, turn rules, hidden information, scoring, and command authorization. A game role such as spy, judge, captain, or secret team member is not automatically a platform `RoomRole`.

## Alias definition v1

Alias advertises team play, optional host participation, spectator capability, and configurable settings. It exposes three presets:

| Preset | Players | Spectators | Purpose |
|---|---:|---|---|
| `quick` | 2–8 | No | Small, short session |
| `classic` | 4–16 | No | Standard team session |
| `party` | 6–24 | Yes | Larger group |

The Alias settings contract currently describes `roundDurationSeconds`, `targetScore`, and `teamMode`. Alias validates the settings and returns a normalized JSON document.

## Invariants

- The platform host is distinct from game-defined roles and may opt out of player participation.
- Host/player/spectator are platform membership roles; a game can define additional roles without changing the room aggregate.
- Player limits apply to game participants, not spectators or a non-playing host.
- The selected preset is the source of room player bounds and default participation/spectator policies.
- The game validates launch settings before the room is accepted.
- Only the host can start or close a room in this initial implementation.
- Room code and QR payload do not grant membership.
- Game setup is immutable after creation in this initial implementation.

## Current implementation boundary

The API includes a single-process in-memory development repository and basic create/join/start/close operations. The game catalogue and Alias preset validation are wired into room creation. This is not a production multi-instance runtime: there is no authentication, durable persistence, distributed concurrency control, rate limiting, schema-engine-based JSON Schema validation, QR image rendering, or full reconnect/presence expiry. QrPayload carries the join URL; the client renders that URL as a QR code. The current start endpoint changes the room lifecycle status but is not yet wired to the selected game's `IGameModule.Start` method.


## Game launch pipeline

The room start endpoint delegates to `RoomLaunchService` rather than directly changing the room status. The service serializes launch attempts per room in this single-process adapter, verifies that the requester is the host, resolves the selected `IGameModule`, constructs the participant list according to the room's host-participation setting, revalidates the setup against the actual participant count, and calls `IGameModule.Start`.

Only when the module accepts the start does the service transition the room to `InGame`, persist a version-1 `GameSession`, and publish `RoomGameStarted` plus public start events through SignalR. Private events are not broadcast to the room group. `GET /api/v1/rooms/{code}/game?memberId=...` returns the module's viewer-specific projection, not the raw persisted state.

New API services:

- `GameSession` / `IGameSessionRepository`: initial game state and version metadata; currently in-memory.
- `RoomLaunchService`: host authorization, participant assembly, setup revalidation, game module invocation, room transition, and realtime start notifications.

### Launch API

- `POST /api/v1/rooms/{code}/start` with `{ "memberId": "..." }` starts the selected module.
- `GET /api/v1/rooms/{code}/game?memberId=...` returns the member's projected game session.

This is a first vertical slice, not production launch infrastructure. Room locking and session storage are process-local, member IDs are not yet authenticated credentials, there is no distributed transaction/outbox, and command processing/version advancement is not implemented. A production implementation must make room transition and session creation atomic, use durable storage and distributed concurrency, authenticate membership, and dispatch private events through recipient-scoped connections.
