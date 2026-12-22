# Дубляж — игровой модуль v1

## Product model

A dubbing pack is one scene: one source video, a cast of roles and timestamped dialogue lines. Create a separate pack for every scene. Legacy multi-scene payloads remain readable for sessions and previously published content. Each controller records their own voice performances. The platform room host and the in-game presenter are separate concepts: the host may run on a Big Screen or a personal device, and Big Screen devices are not automatically contestants.

## Setup

- Select exactly one `dubbing.scenes` pack.
- `performanceMode`: `sequential` (players are called in turn) or `parallel` (players record assigned lines independently).
- `participationMode`: `by-line` (the game calls players for dialogue lines) or `by-role` (players select one or more roles in the lobby before recording).
- `allowDuplicateRoles`: permit multiple players to voice the same role.
- `allowPvp`: enables competitive scoring in a future scoring extension; cooperative progress is the v1 default.
- `maxRetakes`: maximum replacement takes per line.

## Session phases and commands

1. `role-selection`: role assignment when `by-role` is selected.
2. `recording`: players submit recordings for their eligible dialogue lines; host advances dialogue lines.
3. `completed`: results and take list are projected to all devices.

The Studio editor uses a two-column layout: the scene preview and cast are on the left; searchable, role-filtered dialogue lines with paired numeric timecodes and range sliders are on the right. Role subtitles are overlaid on the source video according to each line's time range.

Commands: `dubbing.roles.select`, `dubbing.host.begin`, `dubbing.recording.submit`, `dubbing.host.next`, `dubbing.host.finish`, `dubbing.host.pause`, `dubbing.host.resume`.

The server validates the current phase, actor membership, role ownership, line IDs, recording duration, retake limits, and host-only controls. Command idempotency, expected-version checks, room authorization, persistence, timers and realtime delivery are platform responsibilities.

## Device projections

- Big Screen: shared source scene, current line, player completion percentages, and final result.
- Controller: eligible dialogue, role selection, local recording controls and own takes.
- Standard mode: the same responsive controller/result experience can run on one device; no Big Screen is required.

## Media and recording pipeline

The pack stores media asset IDs, never binary data. Source video playback uses the shared media platform. Controller recordings are stored outside the game snapshot in `dubbing_takes`, with room/member/scene/line ownership and a separate object-storage key. Guest users can upload without an OkParty account; upload authorization requires a live Dubbing room membership and recording phase.

The controller uses browser `MediaRecorder` with echo cancellation, noise suppression, local preview, and retake support. The server validates the audio container signature, MIME type, file size (20 MB), duration (100 ms–120 s), current scene/line, role assignment and ownership again when the game command is submitted.

After the session is completed, any room member can request a scene render. The API loads the pinned pack version, source video, and latest take per player/line, then invokes FFmpeg to delay and mix voice tracks against the original video timeline. The resulting MP4 is persisted separately in `dubbing_renders`, can be played in the room and downloaded. Configure `Dubbing:FFmpegPath` if the executable is not available as `ffmpeg` on PATH. The API runtime must have FFmpeg with H.264/AAC support installed.

Raw takes and final mixes are not stored in Redis game state or embedded in PostgreSQL session snapshots.

## Remaining follow-up

- Move synchronous scene rendering to a background job with progress events for long videos.
- Add whole-pack single-file concatenation, waveform editing, and per-line volume controls.
- Add source-audio ducking and configurable track levels.
- Add competitive judging/scoring and detailed performance statistics.
- Add explicit final-render playback controls for pause/seek and persistent links outside the room lifetime.
