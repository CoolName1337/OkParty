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
- Support the platform's Big Screen device mode without counting display devices as players; keep host authority independent from player participation.
- Add unit tests for normal flow, invalid commands, timeouts, scoring, completion, and information leaks.

**Acceptance:** a full Alias match can be played from setup through results by multiple clients, with private information visible only to its intended player.

### Stage 5 — Frontend and end-to-end journey

- [x] Add a separate React + TypeScript + Vite frontend with room creation, invite joining, lobby, member list, and an initial Alias interaction screen.
- [x] Add a same-origin Vite proxy for API and SignalR paths and a frontend production build in CI.
- Build room creation and game/preset configuration from catalog metadata.
- Show short code and a real QR code that resolves to the join route.
- Build join, lobby, member list, host controls, and connection status.
- Build separate Big Screen and Player Controller experiences from safe per-viewer projections and realtime events; the current prototype uses polling.
- Make Big Screen usable on TVs with large typography, fullscreen, visible focus, D-pad navigation, and host controls.
- Handle reconnect, version gaps, errors, results, and rematch.
- Add browser-level tests for create → join → configure → launch → play → results.

**Acceptance:** a group can complete the whole journey in a browser without API tooling or manual database setup.

### Stage 6 — Accounts and reusable content platform

- [x] Add platform account identity and provider-neutral external login persistence; Google OAuth is configurable and requires deployment credentials.
- [x] Preserve guest identity and link it to an account without changing existing room membership IDs.
- [x] Add shared content contracts, owner-scoped private drafts, immutable versions, and schema validation.
- [x] Add the first content type: alias.words.
- Build the Alias content editor and connect selected content versions to room launch snapshots.
- Add explicit sharing grants, public publishing, catalog discovery, moderation, and import/export.
- Add Quiz and Dubbing content types with their own validators and specialized editors.
- Add localization, accessibility, campaigns, entitlements, observability, load testing, backups, and deployment automation.

**Acceptance:** a second/third game reuses the platform and runtime contracts rather than introducing game-specific logic into room infrastructure.

## Immediate engineering priorities

1. Configure and verify Google OAuth in a real environment; add Origin/CSRF protections and account-management UX.
2. Add automated tests for account linking and content ownership/version concurrency.
3. Build the Alias content editor and pin selected content versions into game sessions.
4. Complete Alias extended rules (forbidden words, penalties, team balancing, host pause/resume), deck delivery, round progression and results.
5. Finish Big Screen + Controllers as the default room experience, including TV remote navigation and browser/device tests.
6. Validate extensibility by adding a Quiz content type without changing platform storage.

Do not treat all stages as one migration. Each stage should land in small, buildable changes with tests and documentation updates.



### Stage 7 — International billing, entitlements, and monetization

- Establish Free / Plus ($4.99 reference) / Pro ($9.99 reference) and $1 / 24h HolidayPass.
- Keep display locale, market, presentment currency, settlement currency and payout account separate.
- Add localized price books and explicit provider routing by approved market, country, payment method and merchant account.
- Add centralized entitlement resolution and server-side enforcement for room capacity, pack quotas, media storage/upload/download quality, room themes, social effects and ad removal.
- Add contextual ad placements for eligible Free surfaces; never interrupt active gameplay.
- Select payment providers only after written confirmation of the actual merchant entity, Belarus settlement account, recurring payments, issuer geography, refunds and chargebacks.
- Process provider webhooks idempotently; browser redirects never fulfill a purchase.
- Preserve guest joining and core gameplay when billing services are unavailable; never delete user content on downgrade.

**Acceptance:** no checkout route is enabled without an approved provider account; local prices are explicit and not derived at request time from FX; a temporary pass expires exactly 24 hours after confirmed payment; room capacity is the minimum of account entitlement and game-specific maximum.

See [Billing and international monetization architecture](billing/architecture.md) for provider and settlement constraints.
