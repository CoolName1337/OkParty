import http from "k6/http";
import { check } from "k6";

export const BASE_URL = (__ENV.BASE_URL || "http://localhost:8080").replace(/\/$/, "");
export const COOKIE_NAME = __ENV.COOKIE_NAME || "okparty_guest_dev";
export const REQUEST_TIMEOUT = __ENV.REQUEST_TIMEOUT || "15s";
let activeToken = null;

export function setIdentityToken(token) {
  activeToken = token || null;
}
export function identityToken(response) {
  const cookies = response && response.cookies && response.cookies[COOKIE_NAME];
  if (cookies && cookies.length && cookies[0].value) return cookies[0].value;
  const header = response && response.headers
    ? (response.headers["Set-Cookie"] || response.headers["set-cookie"] || "")
    : "";
  const match = String(header).match(new RegExp(COOKIE_NAME.replace(/[.*+?^${}()|[\]\\]/g, "\\export function setIdentityToken(token) {
  jar.clear(BASE_URL);
  if (token) jar.set(BASE_URL, COOKIE_NAME, token, {
    path: "/", secure: BASE_URL.startsWith("https://"), httpOnly: true,
  });
}
export function identityToken() {
  const values = jar.cookiesForURL(BASE_URL)[COOKIE_NAME] || [];
  return values.length ? values[0] : null;
}") + "=([^;]+)"));
  return match ? match[1] : null;
}
export function call(method, path, body, operation, extra = {}) {
  const headers = { ...(extra.headers || {}), "Content-Type": "application/json" };
  if (activeToken) headers.Cookie = COOKIE_NAME + "=" + activeToken;
  const params = {
    ...extra, headers, timeout: REQUEST_TIMEOUT,
    tags: { operation, name: extra.name || method + " " + path },
  };
  const url = BASE_URL + path;
  if (method === "GET") return http.get(url, params);
  if (method === "DELETE") return http.del(url, null, params);
  return http.request(method, url, body === undefined ? null : JSON.stringify(body), params);
}
export function json(response, label) {
  try { return response.json(); }
  catch (_) { check(response, { [label + ": response is JSON"]: () => false }); return null; }
}
export function createAliasRoom(withPlayer = true) {
  setIdentityToken(null);
  const created = call("POST", "/api/v1/rooms", {
    gameId: "alias", hostDisplayName: "Load host " + Date.now(),
    hostParticipatesAsPlayer: true,
  }, "room_create", { name: "POST /api/v1/rooms" });
  if (created.status !== 201) return { error: "create returned " + created.status };
  const createBody = json(created, "create room");
  const code = createBody && createBody.room && createBody.room.code;
  const hostToken = identityToken(created);
  if (!code || !hostToken) return { error: "create response missing room code or guest cookie" };
  const me = call("GET", "/api/v1/rooms/" + code + "/me", undefined, "room_me");
  const meBody = json(me, "host me");
  const hostMemberId = meBody && meBody.member && meBody.member.memberId;
  if (me.status !== 200 || !hostMemberId) return { error: "host identity lookup returned " + me.status };
  let playerMemberId = null, playerToken = null;
  if (withPlayer) {
    setIdentityToken(null);
    const joined = call("POST", "/api/v1/rooms/" + code + "/members", {
      displayName: "Load player " + Date.now(),
    }, "room_join", { name: "POST /api/v1/rooms/{code}/members" });
    const joinBody = json(joined, "join room");
    playerMemberId = joinBody && joinBody.member && joinBody.member.memberId;
    playerToken = identityToken(joined);
    if (joined.status !== 200 || !playerMemberId || !playerToken) return { error: "join returned " + joined.status };
  }
  return { code, hostMemberId, hostToken, playerMemberId, playerToken };
}
export function startAliasRoom(room) {
  setIdentityToken(room.hostToken);
  return call("POST", "/api/v1/rooms/" + room.code + "/start", {}, "game_start", {
    name: "POST /api/v1/rooms/{code}/start",
  });
}
export function readGame(room) {
  setIdentityToken(room.hostToken);
  return call("GET", "/api/v1/rooms/" + room.code + "/game", undefined, "game_state_read", {
    name: "GET /api/v1/rooms/{code}/game",
  });
}
export function hostSkip(room, expectedVersion, commandId) {
  setIdentityToken(room.hostToken);
  return call("POST", "/api/v1/rooms/" + room.code + "/commands", {
    commandId, expectedVersion, commandType: "alias.host.skip", payload: {},
  }, "game_command", { name: "POST /api/v1/rooms/{code}/commands" });
}
export function closeRoom(room) {
  setIdentityToken(room.hostToken);
  return call("POST", "/api/v1/rooms/" + room.code + "/close", {}, "room_close", {
    name: "POST /api/v1/rooms/{code}/close",
  });
}
export function requireStatus(response, expected, label) {
  return check(response, { [label + ": HTTP " + expected]: r => r.status === expected });
}
