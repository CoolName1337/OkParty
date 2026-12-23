import { sleep } from "k6";
import { Trend, Rate, Counter } from "k6/metrics";
import { createAliasRoom, startAliasRoom, readGame, hostSkip, closeRoom, json, requireStatus } from "./lib.js";

const flowDuration = new Trend("okparty_room_game_flow_duration", true);
const flowFailures = new Rate("okparty_room_game_flow_failures");
const completedFlows = new Counter("okparty_completed_room_game_flows");

export const options = {
  scenarios: { end_to_end_room_game: {
    executor: "ramping-vus", startVUs: 1,
    stages: [
      { duration: __ENV.WARMUP || "30s", target: Number(__ENV.WARM_VUS || 10) },
      { duration: __ENV.RAMP || "2m", target: Number(__ENV.TARGET_VUS || 100) },
      { duration: __ENV.HOLD || "3m", target: Number(__ENV.TARGET_VUS || 100) },
      { duration: "30s", target: 0 },
    ], gracefulRampDown: "20s",
  }},
  thresholds: {
    http_req_failed: ["rate<0.01"], http_req_duration: ["p(95)<1000", "p(99)<2500"],
    "http_req_duration{operation:room_create}": ["p(95)<1000"],
    "http_req_duration{operation:room_join}": ["p(95)<1000"],
    "http_req_duration{operation:game_start}": ["p(95)<1500"],
    "http_req_duration{operation:game_command}": ["p(95)<1000"],
    okparty_room_game_flow_failures: ["rate<0.01"], checks: ["rate>0.99"],
  },
};
export default function () {
  const startedAt = Date.now();
  let failed = false;
  const room = createAliasRoom(true);
  if (room.error) {
    flowFailures.add(1); flowDuration.add(Date.now() - startedAt); return;
  }
  const started = startAliasRoom(room);
  if (!requireStatus(started, 200, "start game")) failed = true;
  if (!failed) {
    const game = readGame(room);
    if (!requireStatus(game, 200, "read game")) failed = true;
    const state = failed ? null : json(game, "game state");
    if (!state || typeof state.version !== "number") failed = true;
    if (!failed) {
      const command = hostSkip(room, state.version, "load-" + __VU + "-" + __ITER + "-" + Date.now());
      if (!requireStatus(command, 200, "host skip")) failed = true;
      else if (json(command, "game command")?.accepted !== true) failed = true;
    }
  }
  if (!failed && !requireStatus(closeRoom(room), 200, "close room")) failed = true;
  flowFailures.add(failed ? 1 : 0);
  flowDuration.add(Date.now() - startedAt);
  if (!failed) completedFlows.add(1);
  sleep(Number(__ENV.THINK_TIME || 0.1));
}
