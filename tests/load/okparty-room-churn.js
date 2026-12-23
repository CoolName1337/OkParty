import { check, sleep } from "k6";
import { Rate, Counter } from "k6/metrics";
import { createAliasRoom, call, setIdentityToken, identityToken, closeRoom } from "./lib.js";

const churnFailures = new Rate("okparty_room_churn_failures");
const completedChurns = new Counter("okparty_completed_room_churns");
export const options = {
  scenarios: { room_create_join_leave_close: {
    executor: "ramping-vus", startVUs: 1,
    stages: [
      { duration: "20s", target: Number(__ENV.WARM_VUS || 10) },
      { duration: __ENV.RAMP || "1m", target: Number(__ENV.TARGET_VUS || 75) },
      { duration: __ENV.HOLD || "2m", target: Number(__ENV.TARGET_VUS || 75) },
      { duration: "20s", target: 0 },
    ], gracefulRampDown: "15s",
  }},
  thresholds: { http_req_failed: ["rate<0.01"], okparty_room_churn_failures: ["rate<0.01"], checks: ["rate>0.99"] },
};
export default function () {
  let failed = false;
  const room = createAliasRoom(false);
  if (room.error) { churnFailures.add(1); return; }
  setIdentityToken(null);
  const joined = call("POST", "/api/v1/rooms/" + room.code + "/members", {
    displayName: "Churn player " + __VU + "-" + __ITER,
  }, "churn_join", { name: "POST /api/v1/rooms/{code}/members" });
  const playerToken = identityToken(joined);
  const playerId = joined.json("member.memberId");
  if (joined.status !== 200 || !playerToken || !playerId) failed = true;
  if (!failed) {
    setIdentityToken(playerToken);
    const me = call("GET", "/api/v1/rooms/" + room.code + "/me", undefined, "churn_me");
    if (!check(me, { "joined player identity resolves": r => r.status === 200 })) failed = true;
    const left = call("POST", "/api/v1/rooms/" + room.code + "/leave", {}, "churn_leave", {
      name: "POST /api/v1/rooms/{code}/leave",
    });
    if (!check(left, { "player leaves room": r => r.status === 200 })) failed = true;
  }
  setIdentityToken(room.hostToken);
  if (!check(closeRoom(room), { "host closes churn room": r => r.status === 200 })) failed = true;
  churnFailures.add(failed ? 1 : 0);
  if (!failed) completedChurns.add(1);
  sleep(0.05);
}
