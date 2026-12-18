# Persistence and runtime infrastructure

## Source of truth

PostgreSQL is the durable source of truth for platform state:
- rooms: room identity, join code and serialized room aggregate snapshot;
- game_sessions: current game state and optimistic concurrency version;
- game_commands: member-scoped idempotency key and original command response;
- outbox_events: durable events produced by room launches and game commands;
- schema_migrations: applied schema migration versions.

The API applies versioned SQL migrations during startup. A PostgreSQL advisory transaction lock prevents multiple API instances from applying the same migration concurrently.

## Redis responsibilities

Redis remains the operational coordination layer: distributed room lifecycle/command locks, SignalR scale-out backplane, sorted-set game timer queue and Streams transport for outbox delivery. Redis is not the durable source of truth for rooms or game sessions.

## Transaction boundaries

A game launch commits the room status, initial game session and initial outbox events in one PostgreSQL transaction.

A game command commits the next session version, member-scoped idempotency result and generated outbox events in one PostgreSQL transaction. Session updates use a version compare-and-swap (`WHERE version = expected_version`) so competing commands cannot both advance the same version.

The PostgreSQL outbox relay forwards pending events into Redis Streams. A crash after publishing to Redis but before marking the PostgreSQL row as dispatched can publish the same event again. Delivery is therefore at-least-once; consumers and client event handlers must tolerate duplicates.

## Local development

Start dependencies with `docker compose up -d postgres redis`.

Default PostgreSQL connection: `Host=localhost;Port=5432;Database=okparty;Username=okparty;Password=okparty`.
Default Redis connection: `localhost:6379,abortConnect=false`.
Override them with `ConnectionStrings__Postgres` and `ConnectionStrings__Redis`.

## Integration tests

`tests/OkParty.Infrastructure.Tests` exercises actual PostgreSQL and Redis services. GitHub Actions provisions both services and runs these tests alongside Alias unit tests.

The suite covers room snapshot persistence, atomic launch persistence, concurrent version commits, command idempotency, transaction rollback and Redis timer scheduling.
