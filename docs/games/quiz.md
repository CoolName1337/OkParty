# Quiz — game module v2

Quiz is a player-versus-player multiple-choice game using the shared room, session, content-pack, and media-platform contracts.

## Setup and rules

Quiz has no player-facing presets, categories, or difficulty levels. The host selects question packs and configures all gameplay rules in the room lobby:

- Question duration: 10–180 seconds.
- Base points per correct answer: 100–10,000.
- Shuffle question order.
- Speed bonus: enable/disable and maximum bonus points.
- Correct-answer streak bonus: enable/disable, interval, and points per streak milestone.
- Progression: host confirmation, or automatic progression after a configurable delay (1–30 seconds). The host can still advance early.

The platform currently retains one neutral internal launch profile for backwards-compatible room contracts; it is not a selectable game mode or preset.

## Gameplay

1. BigScreen shows the question, media attachments, answer options, timer, and scoreboard.
2. Phones act as controllers and submit one answer.
3. The server records the answer receipt time. A question is revealed after all players answer or the authoritative timer expires.
4. Correct answers update the player's streak. Incorrect answers and timeouts reset it.
5. Speed bonus is calculated from server-measured elapsed time. Streak bonuses are awarded at the configured streak interval.
6. The host advances manually, or the platform timer advances automatically according to the selected rule.
7. The final question transitions to results.

## Privacy and authority

The module owns question order, answer acceptance, server-time scoring, streaks, reveal transitions, and viewer projection. The platform owns room membership, host authorization, command idempotency, timers, persistence, media access, and realtime fan-out. Correct option IDs and explanations are omitted from projections until reveal. A player's pending answer and answer timing are projected only to that player before reveal.

## Content constructor

Content Studio registers `quiz.questions` with schema version 2 (with backward validation for version 1). A pack contains 1–500 questions; each question has a prompt, 2–6 options with unique IDs, a correct option ID, an optional explanation, and up to 10 reusable media asset references. Media binaries are not embedded in content JSON.
