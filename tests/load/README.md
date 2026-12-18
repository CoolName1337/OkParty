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

## Local observability stack (Prometheus + Grafana)

The Compose observability profile adds:
- API HTTP request count, in-flight requests and latency via the API `/metrics` endpoint;
- PostgreSQL exporter metrics (connections, transactions, cache and database activity);
- Redis exporter metrics (commands, clients, memory and server health);
- .NET runtime/process metrics exposed by prometheus-net's built-in collectors where supported.

Start dependencies and monitoring (API itself remains a local `dotnet run` process):

```powershell
docker compose up -d postgres redis prometheus grafana
docker compose ps
```

Start the API in another PowerShell window:

```powershell
$env:ASPNETCORE_URLS = "http://0.0.0.0:8080"
dotnet run --project src/backend/OkParty.Api/OkParty.Api.csproj
```

Check that metrics are exposed at `http://localhost:8080/metrics`. Open:
- Grafana: http://localhost:3000 (login: `admin`, password: `okparty-dev`)
- Prometheus: http://localhost:9090/targets

Grafana provisions the **OkParty / OkParty Load Test** dashboard automatically. Confirm all four scrape targets are UP before starting k6. If the API target is DOWN, verify the API is listening on all interfaces on port 8080 (the sample command uses 0.0.0.0) and that Docker Desktop resolves `host.docker.internal`.

Run the controlled 200 VU profile and save a machine-readable k6 summary:

```powershell
$env:BASE_URL = "http://localhost:8080"
$env:WARM_VUS = "25"
$env:TARGET_VUS = "200"
$env:WARMUP = "30s"
$env:RAMP = "2m"
$env:HOLD = "3m"
k6 run --summary-export=tests/load/results-200vu.json tests/load/okparty-load.js
```

The k6 output now includes per-operation latency thresholds for room create/join, game start, room/game reads and commands. Keep Grafana open during the run; inspect the same time window afterwards. The dashboard is intended to show API request rate/latency/errors, PostgreSQL activity, Redis usage and .NET runtime data.

For a quick container resource snapshot, run:

```powershell
docker stats --no-stream
```

Record the API process CPU and memory from Task Manager or Process Explorer as well: the API is launched directly on Windows, outside Docker, so `docker stats` does not include it. Also note the machine's CPU/RAM and whether k6 runs on the same machine as the API.

**Security:** this is a local development-only monitoring stack. The API metrics endpoint and Grafana's development credentials are not intended to be exposed to the public internet. Do not reuse the sample Grafana password outside a disposable local environment.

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
