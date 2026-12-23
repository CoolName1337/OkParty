import { check } from "k6";
import { call, createAliasRoom, startAliasRoom, readGame, hostSkip, closeRoom, json } from "./lib.js";

export const options = { vus: 1, iterations: 1, thresholds: { http_req_failed: ["rate==0"], checks: ["rate==1"] } };
export default function () {
  check(call("GET", "/health/live", undefined, "health_live"), { "liveness endpoint returns 200": r => r.status === 200 });
  check(call("GET", "/health/ready", undefined, "health_ready"), { "readiness endpoint returns 200": r => r.status === 200 });
  const games = call("GET", "/api/v1/games", undefined, "game_catalog");
  check(games, { "game catalog returns 200": r => r.status === 200 && Array.isArray(r.json()) });
  const room = createAliasRoom(true);
  check(room, { "room and two distinct guest identities created": r => !r.error && !!r.playerMemberId });
  if (room.error) return;
  const started = startAliasRoom(room);
  check(started, { "Alias game starts": r => r.status === 200 });
  if (started.status !== 200) return;
  const game = readGame(room);
  const state = json(game, "game state");
  check(game, { "game state is readable": r => r.status === 200 && typeof state?.version === "number" });
  if (game.status !== 200 || typeof state?.version !== "number") return;
  const command = hostSkip(room, state.version, "smoke-" + Date.now());
  const commandBody = json(command, "command");
  check(command, { "real game command is committed": r => r.status === 200 && commandBody?.accepted === true });
  check(closeRoom(room), { "room closes cleanly": r => r.status === 200 });
}
