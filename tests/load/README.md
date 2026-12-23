# OkParty load & resilience lab

Real k6 workloads against the OkParty HTTP API, PostgreSQL and Redis. Scenarios create rooms, switch between real guest identities, start Alias sessions, commit game commands, race optimistic versions and churn room lifecycles.

Run only against a disposable local or dedicated staging database. Do not expose this unauthenticated development API or the monitoring ports to the public internet.

## Local setup (Windows)

Requirements: Docker Desktop with Compose, Git and the repository's .NET SDK. k6 runs in the Compose load profile; no separate installation is needed.

1. Start dependencies and monitoring:
```powershell
docker compose up -d postgres redis prometheus grafana
```

2. In another PowerShell window, start the API:
```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ASPNETCORE_URLS = "http://0.0.0.0:8080"
dotnet run --project src/backend/OkParty.Api/OkParty.Api.csproj
```

3. Check http://localhost:8080/health/ready and http://localhost:8080/metrics.

4. Open Grafana at http://localhost:3000 (admin / okparty-dev), Prometheus at http://localhost:9090. Verify API, Postgres and Redis targets are UP.

5. Run smoke first:
```powershell
docker compose run --rm k6 run --out experimental-prometheus-rw --tag testid=smoke /scripts/okparty-smoke.js
```

6. Run baseline:
```powershell
./tests/load/run-load-tests.ps1 -Test baseline -Vus 100 -Duration 3m
```

Other profiles: hot-room, command-race, churn and realtime. Example:
```powershell
./tests/load/run-load-tests.ps1 -Test hot-room -Vus 150 -Duration 3m
./tests/load/run-load-tests.ps1 -Test command-race -Vus 100 -Duration 2m
./tests/load/run-load-tests.ps1 -Test churn -Vus 75 -Duration 2m
./tests/load/run-load-tests.ps1 -Test realtime -Vus 100 -Duration 2m
```

Summaries are saved under tests/load/results on the host.

## Linux / macOS

Start the same Compose services, then run the API with ASPNETCORE_URLS=http://0.0.0.0:8080 dotnet run --project src/backend/OkParty.Api/OkParty.Api.csproj. Run:
```bash
docker compose run --rm k6 run --out experimental-prometheus-rw --tag testid=smoke /scripts/okparty-smoke.js
bash tests/load/run-load-tests.sh baseline 100 3m
```

## Scenarios

| Script | Workload |
|---|---|
| okparty-smoke.js | health, catalog, room creation, separate guest identities, Alias start, command commit and close |
| okparty-load.js | end-to-end room/game lifecycle with ramping VUs |
| okparty-hot-room.js | fixed arrival-rate reads against one shared room |
| okparty-command-race.js | same-version command bursts; one winner and 409 conflicts expected |
| okparty-room-churn.js | create, join, identity lookup, leave and close |
| okparty-realtime.js | SignalR negotiate, WebSocket upgrade, JSON handshake, JoinRoom, room event and disconnect cleanup |

## Tuning

Lifecycle profiles accept WARM_VUS (10), TARGET_VUS (100), WARMUP (30s), RAMP (2m), HOLD (3m), REQUEST_TIMEOUT (15s). Hot-room accepts START_RPS (10), TARGET_RPS (150), MAX_VUS (300). Command race accepts COMMANDS_PER_BURST (8).

Start at 10 VUs, then 25, 50, 100, 200. The load generator and API compete for CPU if they run on one laptop. Use a separate machine for capacity testing.

## Grafana

Four dashboards are provisioned automatically: OkParty / Load & API, OkParty / Database & Cache, OkParty / Game Pipeline, and OkParty / Load Generator. They cover HTTP rate, p50/p95/p99, errors, in-flight requests, process CPU/RSS/GC, Postgres connections/transactions/cache/deadlocks, Redis memory/commands/clients/evictions, lock wait, DB connection acquisition, game-command transaction/processing and outbox depth.

k6 streams live client-side metrics into Prometheus through its remote-write receiver. Grafana therefore shows request rate, p95/p99, failed requests, checks, active VUs, iteration throughput, dropped iterations and custom flow metrics alongside API, PostgreSQL and Redis telemetry. Each wrapper tags a run with a unique testid; the k6 output marks its series stale when the run finishes. The terminal summary and JSON result are still saved.

## Interpreting results

- High HTTP p95 and high room-lock p95: same-room serialization.
- High HTTP p95 and high DB connection-open p95: connection pool pressure.
- High command transaction p95: inspect transaction duration, indexes and outbox writes.
- Rising outbox pending depth: event relay/consumer lag.
- High Redis memory or evictions: key growth/persistence.
- High CPU with low DB wait: application CPU, projection or serialization.
- Rising p95 with stable p50: tail contention; compare p99 and dependency panels.

## Important limitations

Tests create real data. Baseline, command-race, churn and realtime close their rooms; hot-room leaves one fixture room for inspection. Use a disposable DB and reset it between long campaigns. Same-version 409s in command-race are expected, not server failures. This suite does not yet benchmark Dubbing media upload/render or high-volume room broadcast fan-out; realtime currently measures negotiate, WebSocket join and disconnect lifecycle. No capacity claim is made until you run the profiles on your hardware.