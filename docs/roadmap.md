# OkParty implementation roadmap

This roadmap is the delivery order for the platform. It deliberately separates the shared room platform from game-specific behavior so that adding a game does not require redesigning rooms.

## Non-negotiable architecture rules

1. Every room has one shared platform core: stable room ID and short code, join/QR payload, host, members, platform membership role, connection state, lifecycle, timestamps, selected game, preset, and normalized game setup.
2. Games own their differences: game roles, teams, settings, player-count constraints, host participation, spectator policy, setup validation, and game rules.
3. Platform roles (host/player/spectator) are not game roles (for example, spy/doctor/captain). They have separate contracts and authorization semantics.
4. The platform owns identity, room membership, transport, persistence, concurrency, and delivery. A game module owns game state transitions and game-specific permissions.
5. Every client-visible game state and event must be projected for its authenticated viewer. Private data must never be broadcast through a shared room projection.
6. Game modules remain transport- and persistence-agnostic.

## Delivery stages

### Stage 1 — Shared room and game contracts

- Keep the common room aggregate small and game-neutral.
- Make game definitions and presets the source of truth for player bounds, host participation, spectator policy, capabilities, roles, and settings schema.
- Validate settings when a room is created/configured; validate the actual participant count again when launching.
- Expose enough catalog metadata for a client to render game and preset setup without hardcoding game-specific rules.
- Keep join code and QR payload semantics explicit; a join URL is not itself a QR image.
- Keep API and architecture documentation aligned with the actual persistence adapters.

**Acceptance:** a new game can declare a different minimum/maximum player count, settings, spectator policy, and role metadata without changing the shared Room aggregate.

### Stage 2 — Identity, membership, and security

- Introduce a trusted guest identity/session mechanism suitable for frictionless party-game joining.
- Stop treating a client-supplied MemberId as proof of identity.
- Bind room membership and host privileges to the trusted identity.
- Recover the guest only on the same device through an HttpOnly, Secure cookie; use a random opaque token, store only its hash, and enforce expiry/revocation. Cross-device guest transfer is intentionally out of scope.
- Authorize every room mutation and game command server-side.
- Authorize SignalR group membership; never allow a client to join a member/private group by arbitrary ID.
- Add rate limits and abuse controls for room creation, joining, and commands.

**Acceptance:** changing MemberId in a request cannot impersonate another participant or host; reconnect restores only the caller's own membership.

### Stage 3 — Game runtime and privacy

- Add explicit game-role assignment contracts and persistence, distinct from platform membership roles.
- Add per-viewer state projections and recipient-aware event delivery as mandatory runtime boundaries.
- Define lifecycle operations: start, pause/resume where supported, finish, close, and restart/rematch.
- Define disconnect/reconnect behavior and timer recovery consistently.
- Test that hidden information is absent from every unauthorized projection and event.

**Acceptance:** a game can assign custom roles and reveal different state to different players without adding game-specific columns or branches to the shared room model.

### Stage 4 — Complete Alias

- Add a real card/deck source and deterministic card selection.
- Implement team setup, including balanced and manual assignment.
- Implement complete turn/round progression, timeout, scoring, target-score completion, and results.
- Add host controls and clear behavior for player disconnects.
- Project only the active player's secret word/card; other participants and spectators receive safe views.
- Add unit tests for normal flow, invalid commands, timeouts, scoring, completion, and information leaks.

**Acceptance:** a full Alias match can be played from setup through results by multiple clients, with private information visible only to its intended player.

### Stage 5 — Frontend and end-to-end journey

- [x] Add a separate React + TypeScript + Vite frontend with room creation, invite joining, lobby, member list, and an initial Alias interaction screen.
- [x] Add a same-origin Vite proxy for API and SignalR paths and a frontend production build in CI.
- Build room creation and game/preset configuration from catalog metadata.
- Show short code and a real QR code that resolves to the join route.
- Build join, lobby, member list, host controls, and connection status.
- Build the complete game UI from safe per-viewer projections and realtime events; the current prototype uses polling and Alias still exposes its initial state model.
- Handle reconnect, version gaps, errors, results, and rematch.
- Add browser-level tests for create → join → configure → launch → play → results.

**Acceptance:** a group can complete the whole journey in a browser without API tooling or manual database setup.

### Stage 6 — More games and product capabilities

- Add the next game as a separate module to validate the extension model.
- Add content packs, localization, accessibility, profiles, campaigns, and entitlements as product needs become concrete.
- Add operational dashboards, load testing, retention policies, backups, and deployment automation.

**Acceptance:** a second/third game reuses the platform and runtime contracts rather than introducing game-specific logic into room infrastructure.

## Immediate engineering priorities

1. Close identity/authorization and private-state exposure before public multiplayer release.
2. Complete and test the game-role and viewer-projection contracts.
3. Finish Alias as the first end-to-end reference game.
4. Deliver the frontend journey.
5. Validate extensibility by adding another game.

Do not treat all stages as one migration. Each stage should land in small, buildable changes with tests and documentation updates.
