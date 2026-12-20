# Quiz — game module v1

Quiz is a player-versus-player multiple-choice game using the shared room and session runtime.

## Setup and presets

- `classic`: 2–24 players.
- `party`: 3–24 players.
- Requires one or more version-pinned `quiz.questions` content packs.
- Settings: question timer (10–90 seconds), points per correct answer (100–5000), and question shuffle.

The host chooses the preset, settings, and question packs in the shared room lobby. Quiz does not use teams.

## Gameplay

1. The shared display shows the question and answer options.
2. Each phone receives the same question as a controller and submits one option.
3. A question is revealed as soon as every participant answers, or when the server timer expires.
4. Correct answers award the configured points. The host advances to the next question from Big Screen or their player device.
5. The final question transitions to the results screen.

## Privacy and authority

The module owns question order, answer acceptance, scoring, reveal transitions, and viewer projection. The platform owns room membership, host authorization, command idempotency, timers, persistence, and realtime fan-out. Correct option IDs and explanations are omitted from every projection until reveal. A player's selected option is projected only to that player before reveal. Full question-pack snapshots never leave the server.

## Content constructor

Content Studio registers `quiz.questions` with schema version 1 and editor kind `quiz-question-editor`. A pack contains 1–500 questions; each question has a prompt, 2–6 options with unique IDs, a correct option ID, and an optional explanation.
