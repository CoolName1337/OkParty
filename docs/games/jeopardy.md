# Своя игра — game module v1

## Format

A host-led Jeopardy-style party game. The host runs the shared board on a TV/monitor and selects a category/question. Contestants use phones as buzzers. The host hears the spoken answer and adjudicates it; the server awards points. This preserves the social, room-based format while keeping the answer key private.

## Roles and devices

- Platform Host is the game presenter and receives host controls regardless of whether their device is Big Screen or a personal device.
- Player is a contestant and receives the buzzer on a phone/tablet/desktop.
- Big Screen receives the public board, question, timer and scoreboard. It never receives the answer key before reveal.
- A host may be configured to participate as a contestant only in a later extension; v1 keeps the presenter separate.

## Board content

A version-pinned `jeopardy.board` pack contains 2–8 categories, each with 3–6 questions. Questions have a point value, prompt, answer, optional explanation, and up to 10 media references. The media platform owns upload, storage, MIME validation and signed playback URLs; game content stores only asset IDs.

## Session

1. Host selects an unused cell on the board.
2. Big Screen and player devices see the prompt and media. The answer is withheld from players until reveal.
3. Players buzz from their controllers. The first accepted server command wins; later buzzes are rejected.
4. The host adjudicates the spoken answer. Correct answers add the question value. Wrong answers optionally subtract it and reopen the buzzer for players who have not already answered.
5. When the answer window expires, the player is treated as wrong. If no eligible player remains, the host reveals the answer.
6. Host advances to the board. When all cells are used, the result screen ranks contestants by score.

## Rules

- Buzz and answer deadlines are based on server receipt time, not client clocks.
- Command idempotency, optimistic version checks, room authorization, persistence and realtime delivery remain platform responsibilities.
- The module owns the game state machine, scoring, lockouts and viewer-specific answer projection.
- Media binaries are never embedded in the session snapshot. They are resolved by the shared media projector.

## Device layout

- TV/monitor: category board, large point values, question presentation, countdown and standings; D-pad/keyboard focus.
- Phone: large buzzer, current score, lockout/waiting feedback.
- Desktop: responsive host console or contestant buzzer depending on room role.
- The game supports the shared Big Screen + Controllers flow. The standard single-device room mode uses the same role projections and responsive UI.
