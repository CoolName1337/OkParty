# OkParty load tests

The k6 scenario drives the real HTTP API and both persistence/coordination services. Each VU repeatedly creates an Alias room, joins a second player, starts the game, reads the room and game state, then submits two valid alternating-turn commands.

This intentionally measures the end-to-end path rather than a synthetic SQL-only benchmark:

- room create and join writes;
- room and session reads;
- Redis room lock acquisition;
- game command validation and versioned PostgreSQL commit;
- PostgreSQL outbox writes and Redis Streams relay;
- concurrent independent rooms.

## Prerequisites

- Docker Compose dependencies running: `docker compose up -d postgres redis`
- OkParty API running and healthy at `http://localhost:8080` (start it with `ASPNETCORE_URLS=http://localhost:8080 dotnet run --project src/backend/OkParty.Api/OkParty.Api.csproj`)
- k6 installed: https://grafana.com/docs/k6/latest/set-up/install-k6/

The API must use the same PostgreSQL and Redis instances started by Compose.

## Baseline run

```bash
k6 run tests/load/okparty-load.js
```

## Controlled concurrency

```bash
BASE_URL=http://localhost:8080 \
WARM_VUS=25 TARGET_VUS=200 \
WARMUP=30s RAMP=2m HOLD=3m \
k6 run tests/load/okparty-load.js
```

## Stress run

Only run this against a dedicated test environment, never production. Increase concurrency gradually:

```bash
WARM_VUS=25 TARGET_VUS=200 WARMUP=30s RAMP=2m HOLD=3m \
k6 run tests/load/okparty-load.js
```

## Initial guardrails

The script starts with these provisional thresholds:

- HTTP error rate below 1%;
- HTTP request p95 below 1,000 ms;
- HTTP request p99 below 2,000 ms;
- check success rate above 99%.

These are starting targets, not measured OkParty SLOs. Record results alongside API/DB/Redis CPU, memory, PostgreSQL active connections, connection-pool waits, slow queries, Redis command latency, outbox backlog and timer lag. Repeat each profile at least three times after warming up the environment.

## How to interpret results

1. Compare request latency by the `operation` tag: room creation, join, room read, game state read, start and command. Stable `name` tags group dynamic room-code URLs under route templates and avoid high-cardinality URL time series.
2. If reads degrade while command writes remain healthy, investigate query/index/cache strategy separately.
3. If PostgreSQL connections or CPU saturate, inspect query plans, pool waits and transaction duration before increasing pool size.
4. If command latency rises with Redis lock wait, inspect lock contention and lease duration.
5. If HTTP stays healthy but outbox backlog grows, the relay/SignalR delivery path is the bottleneck.
6. Repeat with multiple API instances against the same Postgres and Redis pair to test horizontal scale.

## Important limitations

- The current API has no authentication, so run this only in a private development/staging environment.
- This workload creates rooms and game sessions on every iteration. Use a disposable database and clear/reset it between runs.
- The load generator itself can become the bottleneck. Run k6 from a separate machine/container for higher concurrency.
- This test measures one representative Alias flow. It is not proof of capacity for every future game module or client network.
