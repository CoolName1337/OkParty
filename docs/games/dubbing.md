# Дубляж — игровой модуль v1

## Product model

A dubbing pack contains scenes, a source video, a cast of roles and timestamped dialogue lines. Each controller records their own voice performances. The platform room host and the in-game presenter are separate concepts: the host may run on a Big Screen or a personal device, and Big Screen devices are not automatically contestants.

## Setup

- Select exactly one `dubbing.scenes` pack.
- `performanceMode`: `sequential` (players are called in turn) or `parallel` (players record assigned lines independently).
- `participationMode`: `by-line` (the game calls players for dialogue lines) or `by-role` (players select one or more roles in the lobby before recording).
- `allowDuplicateRoles`: permit multiple players to voice the same role.
- `allowPvp`: enables competitive scoring in a future scoring extension; cooperative progress is the v1 default.
- `maxRetakes`: maximum replacement takes per line.

## Session phases and commands

1. `role-selection`: role assignment when `by-role` is selected.
2. `recording`: players submit recordings for their eligible dialogue lines; host advances lines/scenes.
3. `completed`: results and take list are projected to all devices.

Commands: `dubbing.roles.select`, `dubbing.host.begin`, `dubbing.recording.submit`, `dubbing.host.next`, `dubbing.host.finish`, `dubbing.host.pause`, `dubbing.host.resume`.

The server validates the current phase, actor membership, role ownership, line IDs, recording duration, retake limits, and host-only controls. Command idempotency, expected-version checks, room authorization, persistence, timers and realtime delivery are platform responsibilities.

## Device projections

- Big Screen: shared source scene, current line, player completion percentages, and final result.
- Controller: eligible dialogue, role selection, local recording controls and own takes.
- Standard mode: the same responsive controller/result experience can run on one device; no Big Screen is required.

## Media and recording pipeline

The pack stores media asset IDs, never binary data. Source video playback uses the shared media platform. Recording upload, guest-scoped temporary assets, waveform preview, synchronized playback/mixing, pause/seek and downloadable final render require a dedicated session-recording pipeline. The initial module contract accepts a media asset ID after upload; it does not yet implement that upload/render pipeline. This separation is intentional: raw takes and final mixes must not be stored in Redis game state or embedded in PostgreSQL session snapshots.

## Follow-up implementation

- Add guest-authorized recording upload with strict MIME/size/duration limits and short-lived session ownership.
- Persist take metadata and storage references independently from game state.
- Add browser MediaRecorder capture, retake/preview, and resumable uploads.
- Build a deterministic render/mix worker (per-line timeline, source audio ducking, player tracks, codec normalization).
- Publish render progress over SignalR; provide host pause/seek/playback controls and authorized download URLs.
- Add competitive judging/scoring and detailed performance statistics.
