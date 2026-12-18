# OkParty

Browser-based party games for friends, teams, and communities.

OkParty is a clean rewrite. The legacy **EdParty** repository is treated as a reference for product behavior and reusable ideas only; its architecture and code are not the foundation of this project.

## Product direction

- Fast room creation and joining with short room codes.
- Real-time multiplayer sessions with role-aware views.
- Games delivered as isolated modules behind stable platform contracts.
- Campaigns, content packs, media, identity, and entitlements built on shared platform capabilities.

## Architecture

The initial implementation is a **modular monolith**: one deployable backend with explicit module boundaries. Redis currently backs room snapshots, game sessions, distributed room leases, and atomic command commits; SignalR provides realtime transport. PostgreSQL integration remains future work. Game rules remain independent of transport and persistence.

See:
- [Architecture overview](docs/architecture/overview.md)
- [Platform foundation](docs/platform-foundation.md)
- [Alias game](docs/games/alias.md)
- [Architecture decisions](docs/adr/0001-modular-monolith.md)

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
```

## Status

The backend includes a Redis-backed room/game runtime, versioned commands with idempotency, and an initial Alias turn/scoring state machine. Authentication, transactional outbox, SQL persistence, card deck/timer workers, and production hardening remain follow-up work.

## Development

Requires the .NET 10 SDK.

```bash
dotnet build src/backend/OkParty.Api/OkParty.Api.csproj
docker compose up -d redis\ndotnet run --project src/backend/OkParty.Api/OkParty.Api.csproj
```

The API exposes `/health/live` and `/health/ready`.
