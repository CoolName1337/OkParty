#!/usr/bin/env bash
set -euo pipefail
TEST="${1:-baseline}"
LOAD="${2:-100}"
DURATION="${3:-3m}"
case "$TEST" in
  smoke) SCRIPT="okparty-smoke.js" ;;
  baseline) SCRIPT="okparty-load.js" ;;
  hot-room) SCRIPT="okparty-hot-room.js" ;;
  command-race) SCRIPT="okparty-command-race.js" ;;
  churn) SCRIPT="okparty-room-churn.js" ;;
  realtime) SCRIPT="okparty-realtime.js" ;;
  *) echo "Usage: $0 [smoke|baseline|hot-room|command-race|churn|realtime] [vus-or-rps] [duration]"; exit 2 ;;
esac
STAMP="$(date +%Y%m%d-%H%M%S)"
RESULT="/results/${TEST}-${STAMP}.json"
TEST_ID="${TEST}-${STAMP}"
echo "OkParty profile: $TEST | load: $LOAD | duration: $DURATION"
echo "Grafana: http://localhost:3000 | Prometheus: http://localhost:9090"
docker compose run --rm -e BASE_URL=http://host.docker.internal:8080 -e TARGET_VUS="$LOAD" -e TARGET_RPS="$LOAD" -e HOLD="$DURATION" k6 run --out experimental-prometheus-rw --tag "testid=$TEST_ID" --summary-export="$RESULT" "/scripts/$SCRIPT"
echo "Summary saved to tests/load/results/$(basename "$RESULT")"
