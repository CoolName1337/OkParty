import http from "k6/http";
import ws from "k6/ws";
import { check, sleep } from "k6";
import { Counter, Rate } from "k6/metrics";
import { BASE_URL, COOKIE_NAME, REQUEST_TIMEOUT, createAliasRoom, setIdentityToken, call, closeRoom } from "./lib.js";

const sessions = new Counter("okparty_signalr_sessions");
const failures = new Rate("okparty_signalr_session_failures");

export const options = {
  scenarios: {
    signalr_room_connections: {
      executor: "ramping-vus",
      startVUs: 1,
      stages: [
        { duration: "20s", target: Number(__ENV.WARM_VUS || 10) },
        { duration: __ENV.RAMP || "1m", target: Number(__ENV.TARGET_VUS || 100) },
        { duration: __ENV.HOLD || "2m", target: Number(__ENV.TARGET_VUS || 100) },
        { duration: "20s", target: 0 },
      ],
      gracefulRampDown: "10s",
    },
  },
  thresholds: {
    http_req_failed: ["rate<0.01"],
    ws_connecting: ["p(95)<1000"],
    okparty_signalr_session_failures: ["rate<0.02"],
    checks: ["rate>0.98"],
  },
};

export default function () {
  const room = createAliasRoom(true);
  if (room.error) {
    failures.add(1);
    return;
  }

  setIdentityToken(room.hostToken);
  const negotiateUrl = BASE_URL + "/hubs/rooms/negotiate?negotiateVersion=1";
  const negotiated = http.post(negotiateUrl, null, {
    headers: { Cookie: COOKIE_NAME + "=" + room.hostToken },
    timeout: REQUEST_TIMEOUT,
    tags: { operation: "signalr_negotiate", name: "POST /hubs/rooms/negotiate" },
  });
  const negotiateBody = negotiated.status === 200 ? negotiated.json() : null;
  const token = negotiateBody && negotiateBody.connectionToken;
  if (!check(negotiated, { "SignalR negotiate returns a connection token": r => r.status === 200 && !!token })) {
    failures.add(1);
    closeRoom(room);
    return;
  }

  const wsBase = BASE_URL.replace(/^http/, "ws");
  const url = wsBase + "/hubs/rooms?id=" + encodeURIComponent(token);
  let handshake = false;
  let joined = false;
  let receivedRoomChanged = false;

  const response = ws.connect(url, {
    headers: { Cookie: COOKIE_NAME + "=" + room.hostToken },
    tags: { operation: "signalr_connect", name: "WS /hubs/rooms" },
  }, socket => {
    socket.on("open", () => {
      socket.send(JSON.stringify({ protocol: "json", version: 1 }) + "\x1e");
    });
    socket.on("message", raw => {
      const frames = String(raw).split("\x1e");
      for (const frame of frames) {
        if (!frame) continue;
        if (frame === "{}") {
          handshake = true;
          socket.send(JSON.stringify({
            type: 1, invocationId: "join-1", target: "JoinRoom", arguments: [room.code],
          }) + "\x1e");
          continue;
        }
        try {
          const message = JSON.parse(frame);
          if (message.type === 3 && message.invocationId === "join-1" && !message.error) joined = true;
          if (message.type === 1 && message.target === "RoomChanged") receivedRoomChanged = true;
        } catch (_) {
          // SignalR keepalive and non-JSON frames are ignored by this workload.
        }
      }
    });
    socket.setTimeout(() => socket.close(), Number(__ENV.WS_SESSION_MS || 3000));
  });

  let roomAfterDisconnect = null;
  let disconnectedCleanly = false;
  for (let attempt = 0; attempt < 6 && !disconnectedCleanly; attempt++) {
    setIdentityToken(room.hostToken);
    roomAfterDisconnect = call("GET", "/api/v1/rooms/" + room.code, undefined, "signalr_disconnect_check", {
      name: "GET /api/v1/rooms/{code}",
    });
    const roomBody = roomAfterDisconnect.status === 200 ? roomAfterDisconnect.json() : null;
    const hostAfterDisconnect = roomBody && roomBody.members
      ? roomBody.members.find(member => member.memberId === room.hostMemberId)
      : null;
    disconnectedCleanly = !!hostAfterDisconnect && hostAfterDisconnect.isConnected === false;
    if (!disconnectedCleanly) sleep(0.2);
  }

  const ok = response && response.status === 101 && handshake && joined && receivedRoomChanged && disconnectedCleanly;
  check(response, { "SignalR WebSocket upgraded": r => r && r.status === 101 });
  check(null, { "SignalR JSON handshake completed": () => handshake });
  check(null, { "JoinRoom invocation completed": () => joined });
  check(null, { "room change notification is delivered": () => receivedRoomChanged });
  check(roomAfterDisconnect, { "SignalR disconnect clears persisted member connection": r => r.status === 200 && disconnectedCleanly });
  // RoomChanged is emitted to the room group; count it as an additional fan-out signal when received.
  if (ok) sessions.add(1);
  failures.add(ok ? 0 : 1);
  check(closeRoom(room), { "realtime fixture room closes": r => r.status === 200 });
}
