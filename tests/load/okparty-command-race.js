import http from "k6/http";
import { check } from "k6";
import { Counter, Rate } from "k6/metrics";
import { BASE_URL, COOKIE_NAME, REQUEST_TIMEOUT, createAliasRoom, startAliasRoom, setIdentityToken, readGame, closeRoom } from "./lib.js";

const acceptedCommands = new Counter("okparty_race_accepted_commands");
const versionConflicts = new Counter("okparty_race_version_conflicts");
const unexpectedResponses = new Rate("okparty_race_unexpected_responses");

export const options = {
  scenarios: { concurrent_same_version_commands: {
    executor: "ramping-vus", startVUs: 1,
    stages: [
      { duration: "20s", target: Number(__ENV.WARM_VUS || 10) },
      { duration: __ENV.RAMP || "1m", target: Number(__ENV.TARGET_VUS || 100) },
      { duration: __ENV.HOLD || "2m", target: Number(__ENV.TARGET_VUS || 100) },
      { duration: "20s", target: 0 },
    ], gracefulRampDown: "10s",
  }},
  thresholds: {
    http_req_failed: ["rate<0.02"],
    "http_req_duration{operation:race_command}": ["p(95)<1500"],
    okparty_race_unexpected_responses: ["rate<0.01"], checks: ["rate>0.98"],
  },
};
export default function () {
  const room = createAliasRoom(true);
  if (room.error) {
    unexpectedResponses.add(1);
    return;
  }
  const started = startAliasRoom(room);
  if (started.status !== 200) {
    unexpectedResponses.add(1);
    closeRoom(room);
    return;
  }

  setIdentityToken(room.hostToken);
  const stateResponse = readGame(room);
  if (stateResponse.status !== 200) {
    unexpectedResponses.add(1);
    check(stateResponse, { "fixture game remains readable": r => r.status === 200 });
    closeRoom(room);
    return;
  }
  const version = stateResponse.json("version");
  if (typeof version !== "number") { unexpectedResponses.add(1); closeRoom(room); return; }
  const burst = Number(__ENV.COMMANDS_PER_BURST || 8);
  const requests = [];
  for (let i = 0; i < burst; i++) requests.push([
    "POST", BASE_URL + "/api/v1/rooms/" + room.code + "/commands",
    JSON.stringify({
      commandId: "race-" + __VU + "-" + __ITER + "-" + i + "-" + Date.now(),
      expectedVersion: version, commandType: "alias.host.skip", payload: {},
    }),
    { headers: { "Content-Type": "application/json", "Cookie": COOKIE_NAME + "=" + room.hostToken }, timeout: REQUEST_TIMEOUT,
      responseCallback: http.expectedStatuses(200, 409),
      tags: { operation: "race_command", name: "POST /api/v1/rooms/{code}/commands" } },
  ]);
  const responses = http.batch(requests);
  let accepted = 0, conflicts = 0, unexpected = 0;
  for (const response of responses) {
    if (response.status === 200) { accepted++; acceptedCommands.add(1); }
    else if (response.status === 409) { conflicts++; versionConflicts.add(1); }
    else unexpected++;
    check(response, { "command accepted or version-conflicted": r => r.status === 200 || r.status === 409 });
  }
  unexpectedResponses.add(unexpected / burst);
  check(null, { "at most one command wins this version": () => accepted <= 1 });
  check(null, { "all commands are either accepted or version-conflicted": () => accepted + conflicts === burst });
  closeRoom(room);
}
