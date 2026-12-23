param(
  [ValidateSet("smoke", "baseline", "hot-room", "command-race", "churn", "realtime")]
  [string]$Test = "baseline",
  [int]$Vus = 100,
  [string]$Duration = "3m"
)
$ErrorActionPreference = "Stop"
$script = switch ($Test) {
  "smoke" { "okparty-smoke.js" }
  "baseline" { "okparty-load.js" }
  "hot-room" { "okparty-hot-room.js" }
  "command-race" { "okparty-command-race.js" }
  "churn" { "okparty-room-churn.js" }
  "realtime" { "okparty-realtime.js" }
}
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$result = "/results/$Test-$stamp.json"
$testId = "$Test-$stamp"
Write-Host "OkParty load profile: $Test | load: $Vus | duration: $Duration" -ForegroundColor Cyan
Write-Host "Grafana: http://localhost:3000 | Prometheus: http://localhost:9090"
docker compose run --rm -e BASE_URL=http://host.docker.internal:8080 -e TARGET_VUS=$Vus -e TARGET_RPS=$Vus -e HOLD=$Duration k6 run --out experimental-prometheus-rw --tag testid=$testId --summary-export=$result /scripts/$script
if ($LASTEXITCODE -ne 0) { throw "k6 failed. Inspect terminal output and Grafana dashboards." }
Write-Host "Summary saved to tests/load/results/$([System.IO.Path]::GetFileName($result))" -ForegroundColor Green
