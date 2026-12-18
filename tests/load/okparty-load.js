import http from "k6/http";
import { check, sleep } from "k6";
import { Trend, Rate } from "k6/metrics";

const baseUrl = (__ENV.BASE_URL || "http://localhost:8080").replace(/\/$/, "");
const requestTimeout = __ENV.REQUEST_TIMEOUT || "10s";

export const options = {
  scenarios: {
    room_game_flow: {
      executor: "ramping-vus",
      startVUs: 1,
      stages: [
        { duration: __ENV.WARMUP || "30s", target: Number(__ENV.WARM_VUS || 10) },
        { duration: __ENV.RAMP || "60s", target: Number(__ENV.TARGET_VUS || 200) },
        { duration: __ENV.HOLD || "90s", target: Number(__ENV.TARGET_VUS || 200) },
        { duration: "30s", target: 0 },
      ],
      gracefulRampDown: "15s",
    },
  },
  thresholds: {
    http_req_failed: ["rate<0.01"],
    http_req_duration: ["p(95)<1000", "p(99)<2000"],
    'http_req_duration{operation:room_create}': ["p(95)<1000"],
    'http_req_duration{operation:room_join}': ["p(95)<1000"],
    'http_req_duration{operation:game_start}': ["p(95)<1000"],
    'http_req_duration{operation:room_read}': ["p(95)<1000"],
    'http_req_duration{operation:game_state_read}': ["p(95)<1000"],
    'http_req_duration{operation:game_command}': ["p(95)<1000"],
    checks: ["rate>0.99"],
  },
};

const flowDuration = new Trend("room_game_flow_duration", true);
const flowFailures = new Rate("room_game_flow_failures");

function request(method, path, body, tags = {}) {
  const routeNames = {
    room_create: "POST /api/v1/rooms",
    room_join: "POST /api/v1/rooms/{code}/members",
    game_start: "POST /api/v1/rooms/{code}/start",
    room_read: "GET /api/v1/rooms/{code}",
    game_state_read: "GET /api/v1/rooms/{code}/game",
    game_command: "POST /api/v1/rooms/{code}/commands",
  };
  const params = {
    headers: { "Content-Type": "application/json" },
    timeout: requestTimeout,
    tags: { ...tags, name: routeNames[tags.operation] || path },
  };
  if (method === "GET") return http.get(`${baseUrl}${path}`, params);
  return http.post(`${baseUrl}${path}`, JSON.stringify(body), params);
}

function parseJson(response, label) {
  try {
    return response.json();
  } catch (_) {
    check(response, { [`${label}: valid JSON`]: () => false });
    return null;
  }
}

export default function () {
  const startedAt = Date.now();
  let failed = false;
  const suffix = `${__VU}-${__ITER}-${Date.now()}`;

  const created = request("POST", "/api/v1/rooms", {
    gameId: "alias",
    presetId: "quick",
    hostDisplayName: `Load host ${suffix}`,
    hostParticipatesAsPlayer: true,
    allowSpectators: false,
  }, { operation: "room_create" });

  const createOk = check(created, {
    "create room: HTTP 201": (r) => r.status === 201,
  });
  if (!createOk) {
    flowFailures.add(1);
    flowDuration.add(Date.now() - startedAt);
    return;
  }

  const createBody = parseJson(created, "create room");
  const room = createBody && createBody.room;
  const hostMemberId = createBody && createBody.hostMemberId;
  if (!room || !room.code || !hostMemberId) {
    flowFailures.add(1);
    flowDuration.add(Date.now() - startedAt);
    return;
  }

  const joined = request("POST", `/api/v1/rooms/${room.code}/members`, {
    displayName: `Load player ${suffix}`,
    asSpectator: false,
  }, { operation: "room_join" });
  const joinOk = check(joined, {
    "join room: HTTP 200": (r) => r.status === 200,
  });
  if (!joinOk) failed = true;
  const joinBody = joinOk ? parseJson(joined, "join room") : null;
  const playerMemberId = joinBody && joinBody.memberId;
  if (!playerMemberId) failed = true;

  if (!failed) {
    const started = request("POST", `/api/v1/rooms/${room.code}/start`, {
      memberId: hostMemberId,
    }, { operation: "game_start" });
    if (!check(started, { "start game: HTTP 200": (r) => r.status === 200 })) failed = true;
  }

  if (!failed) {
    const roomRead = request("GET", `/api/v1/rooms/${room.code}`, null, { operation: "room_read" });
    if (!check(roomRead, { "read room: HTTP 200": (r) => r.status === 200 })) failed = true;

    const gameRead = request("GET",
      `/api/v1/rooms/${room.code}/game?memberId=${hostMemberId}`,
      null, { operation: "game_state_read" });
    if (!check(gameRead, { "read game state: HTTP 200": (r) => r.status === 200 })) failed = true;
  }

  if (!failed) {
    const firstCommand = request("POST", `/api/v1/rooms/${room.code}/commands`, {
      memberId: hostMemberId,
      commandId: `load-${suffix}-host`,
      expectedVersion: 1,
      commandType: "alias.skip",
      payload: {},
    }, { operation: "game_command" });
    if (!check(firstCommand, { "host command: HTTP 200": (r) => r.status === 200 })) failed = true;
  }

  if (!failed) {
    const secondCommand = request("POST", `/api/v1/rooms/${room.code}/commands`, {
      memberId: playerMemberId,
      commandId: `load-${suffix}-player`,
      expectedVersion: 2,
      commandType: "alias.skip",
      payload: {},
    }, { operation: "game_command" });
    if (!check(secondCommand, { "player command: HTTP 200": (r) => r.status === 200 })) failed = true;
  }

  flowFailures.add(failed ? 1 : 0);
  flowDuration.add(Date.now() - startedAt);
  sleep(0.1);
}
