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
- Authentication and trusted member identity; current member IDs supplied by API clients are not an authentication boundary.
- Secure reconnect and authorization of realtime room membership.
- Complete game-specific role assignment, persistence, and permission policies.
- Participant-specific state projection and private game information.
- Alias card/deck content, full round progression, host controls, and complete match flow.
- Frontend and end-to-end room-to-results experience.

See the roadmap for sequencing and acceptance criteria.

## Development

Requires the .NET 10 SDK.

```bash
docker compose up -d postgres redis
dotnet build src/backend/OkParty.Api/OkParty.Api.csproj
dotnet run --project src/backend/OkParty.Api/OkParty.Api.csproj
```

The API exposes `/health/live` and `/health/ready`.
