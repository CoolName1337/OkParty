import http from "k6/http";
import { check, sleep } from "k6";
import { BASE_URL, REQUEST_TIMEOUT, call } from "./lib.js";

export const options = {
  scenarios: { hot_room_reads: {
    executor: "ramping-arrival-rate", startRate: Number(__ENV.START_RPS || 10), timeUnit: "1s",
    preAllocatedVUs: Number(__ENV.PREALLOCATED_VUS || 50), maxVUs: Number(__ENV.MAX_VUS || 300),
    stages: [
      { duration: __ENV.WARMUP || "30s", target: Number(__ENV.TARGET_RPS || 150) },
      { duration: __ENV.HOLD || "3m", target: Number(__ENV.TARGET_RPS || 150) },
      { duration: "20s", target: 0 },
    ],
  }},
  thresholds: {
    http_req_failed: ["rate<0.01"],
    "http_req_duration{operation:hot_room_read}": ["p(95)<500", "p(99)<1200"],
    "http_req_duration{operation:hot_room_capacity}": ["p(95)<500"],
    dropped_iterations: ["count==0"], checks: ["rate>0.99"],
  },
};
export function setup() {
  const response = http.post(BASE_URL + "/api/v1/rooms", JSON.stringify({
    gameId: "alias", hostDisplayName: "Hot room load target", hostParticipatesAsPlayer: true,
  }), { headers: { "Content-Type": "application/json" }, timeout: REQUEST_TIMEOUT });
  check(response, { "hot room fixture created": r => r.status === 201 });
  if (response.status !== 201) throw new Error("Could not create fixture room: HTTP " + response.status);
  const code = response.json("room.code");
  if (!code) throw new Error("Fixture room response did not contain room.code");
  return { code };
}
export default function (data) {
  const room = call("GET", "/api/v1/rooms/" + data.code, undefined, "hot_room_read", {
    name: "GET /api/v1/rooms/{code}",
  });
  check(room, { "hot room read succeeds": r => r.status === 200 });
  const capacity = call("GET", "/api/v1/rooms/" + data.code + "/capacity", undefined, "hot_room_capacity", {
    name: "GET /api/v1/rooms/{code}/capacity",
  });
  check(capacity, { "hot room capacity succeeds": r => r.status === 200 });
  sleep(0.01);
}
