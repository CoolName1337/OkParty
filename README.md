# OkParty

Browser-based party games for friends, teams, and communities.

OkParty is a clean rewrite. The legacy **EdParty** repository is treated as a reference for product behavior and reusable ideas only; its architecture and code are not the foundation of this project.

## Product direction

- Fast room creation and joining with short room codes and QR codes.
- Real-time multiplayer sessions with platform roles and game-specific roles.
- Games delivered as isolated modules behind stable platform contracts.
- Shared identity, reconnect, content packs, campaigns, media, and entitlements.

## Architecture

The initial implementation is a **modular monolith**: one deployable backend with explicit module boundaries.

- **PostgreSQL** is the current persistence adapter for rooms and game sessions.
- **Redis** provides distributed room locks, server-side game timers, SignalR backplane, and supporting coordination/outbox infrastructure.
- **SignalR** provides realtime transport.
- Game rules remain independent of transport and persistence.

A room has a stable platform-owned core: identity, room code, QR/join information, host, members, connection state, lifecycle, and selected game setup. Each game contributes its own preset, settings, player limits, participation rules, capabilities, and (where needed) game-specific roles. Those game-specific concerns must not leak into the shared room model.

See:
- [Architecture overview](docs/architecture/overview.md)
- [Room model and game-specific configuration](docs/architecture/room-model.md)
- [Platform foundation](docs/platform-foundation.md)
- [Alias game](docs/games/alias.md)
- [Architecture decisions](docs/adr/0001-modular-monolith.md)
- [Implementation roadmap](docs/roadmap.md)

## Repository layout

```
frontend/             # React + Vite browser client
src/
  backend/
    OkParty.Api/
    OkParty.Contracts/
    OkParty.Domain/
    OkParty.Games.Alias/
docs/
  architecture/
  adr/
  games/
tests/
```

## Current status

The backend includes room creation/joining, game catalog and preset validation, PostgreSQL room/session persistence, versioned idempotent game commands, a launch workflow, Redis-backed distributed coordination and server-side timers, a Redis Streams outbox, and a SignalR Redis backplane. Alias has an initial turn/scoring state machine and automated unit tests.

Important unfinished areas:
- Production CSRF/Origin validation and broader security hardening for cookie-authenticated state-changing requests.
- Full realtime push updates (the first frontend prototype polls room state while SignalR authorization is in place).
- Complete game-specific role assignment, persistence, and permission policies.
- Participant-specific state projection and private game information.
- Alias card/deck content, full round progression, host controls, and complete match flow.
- Full Alias content/deck, round progression, host controls, and complete match-to-results experience.
- Account and content APIs are scaffolded: Google OAuth requires `Authentication__Google__ClientId` and `Authentication__Google__ClientSecret`; content management is account-only and currently supports private `alias.words` drafts.

See the roadmap for sequencing and acceptance criteria.

## Development

Requires Node.js 20+ and Docker Compose. Local configuration is read from the repository-root `.env` file (copy `.env.example` to `.env`). The API runs in Docker together with FFmpeg, so video composition does not require a local FFmpeg installation.

```bash
cp .env.example .env
# Fill in Authentication__Google__ClientId and Authentication__Google__ClientSecret (optional)
docker compose up -d --build
```

In a second terminal, start the browser client:

```bash
cd frontend
npm install
npm run dev
```

Open [http://localhost:5173](http://localhost:5173). Vite proxies `/api` and `/hubs` to the API container at `http://localhost:5000`. The API container includes FFmpeg (with H.264/AAC support) and persists uploaded media in the `okparty-media-data` Docker volume. The Vite proxy reads `OKPARTY_API_TARGET` from the same root `.env` file. Google sign-in is enabled when both Google OAuth values are configured; without them, guest play still works. For a quick multiplayer check, open the app in two separate browsers or an incognito window: create a room in one, copy the invite link, and join from the other. The guest identity is recovered only by the HttpOnly cookie in the same browser profile.

The API exposes `/health/live` and `/health/ready`.


See [Dubbing game module](docs/games/dubbing.md) for its pack format, recording pipeline, and audio composition flow.
