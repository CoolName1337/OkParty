# OkParty

Browser-based party games for friends, teams, and communities.

OkParty is a clean rewrite. The legacy **EdParty** repository is treated as a reference for product behavior and reusable ideas only; its architecture and code are not the foundation of this project.

## Product direction

- Fast room creation and joining with short room codes.
- Real-time multiplayer sessions with role-aware views.
- Games delivered as isolated modules behind stable platform contracts.
- Campaigns, content packs, media, identity, and entitlements built on shared platform capabilities.

## Architecture

The initial implementation is a **modular monolith**: one deployable backend with explicit module boundaries. PostgreSQL is the durable system of record; Redis is an optional coordination/cache layer; SignalR provides realtime transport. Game rules remain independent of transport and persistence.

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

Foundation and Alias are at the initial implementation baseline. Production hardening, persistence adapters, authentication providers, observability, and deployment automation are incremental follow-up work.

## Development

Requires the .NET 10 SDK.

```bash
dotnet build src/backend/OkParty.Api/OkParty.Api.csproj
dotnet run --project src/backend/OkParty.Api/OkParty.Api.csproj
```

The API exposes `/health/live` and `/health/ready`.
