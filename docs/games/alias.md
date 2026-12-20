# Alias — game module v1

## Game definition

Alias implements `IGameDefinition`, `IGamePresetProvider`, and `IGameModule`.

Capabilities: teams, host participation, custom settings, and spectator support (only the `party` preset enables spectators). The platform membership role remains host/player/spectator; Alias team membership is game state, not a platform room role.

### Presets

| Preset | Player bounds | Host plays by default | Spectators |
|---|---:|---|---|
| `quick` | 2–8 | Yes | No |
| `classic` | 4–16 | Yes | No |
| `party` | 6–24 | Yes | Yes |

### Settings

- `roundDurationSeconds`: 30–180, default 60.
- `targetScore`: 5–200, default 30.
- `teamMode`: `balanced` or `manual`. Balanced mode alternates players between teams; manual mode uses the team assignment saved in the room lobby.
- `teamOneName` and `teamTwoName`: optional team labels, 2–24 characters each.

## Game loop

Alias is a team-based word explanation game. The active player explains the target word without saying it or any forbidden words. Teammates try to guess it before the turn ends.

- Correct answer: +1 point and advance to the other team.
- Skip: no score change and advance to the other team.
- Forbidden word: −1 point (never below zero), consume the card, and advance to the other team.
- Timeout: the server advances the turn without accepting a client timeout command.
- Pause/resume: the host can pause the match; the current turn's remaining time is preserved and restored on resume.
- End: reaching the target score is evaluated only after the active timed turn has ended and its review is confirmed. A team that reaches the target mid-turn must finish the timer and review before the winner screen appears.
- Deck exhaustion does not end the match. Once every card in the selected deck has been used, the deck is shuffled and recycled so a short pack cannot end the match below the target score. The result view shows the winner (or a draw) and final score.

## Module responsibilities

The Alias module owns game-specific state, command validation, score changes, game events, and safe state projection.

The platform owns room membership and authorization, lobby team assignments, host-controlled player/spectator promotion and removal, match settings, turn timers and authoritative time, command idempotency and expected-version checks, persistence, reconnects, and realtime fan-out.

## Commands

| Command | Purpose |
|---|---|
| `alias.correct` | Mark the current card as correctly guessed. |
| `alias.skip` | Skip the current card. |
| `alias.penalty` | Report a forbidden-word violation; subtract one point and consume the card. |
| `alias.host.correct` / `alias.host.skip` | Host controls for the shared screen. |
| `alias.host.penalty` | Host reports a forbidden-word violation from Big Screen. |
| `alias.host.pause` / `alias.host.resume` | Pause or resume the match. |
| `alias.timeout` | Server-only timeout action. |

## Events

- `alias.game_started`
- `alias.answer_correct`
- `alias.card_skipped`
- `alias.forbidden_word_penalty`
- `alias.game_paused`
- `alias.game_resumed`

## Cards and privacy

A card contains a target word and up to eight forbidden words. Content Studio accepts one card per line in the form:

`target word | forbidden word 1, forbidden word 2`

Forbidden words are validated and snapshotted with the selected content-pack version. The full deck and pack payload are removed from every viewer projection. Only the active explaining player receives the current word and its forbidden words. Teammates and Big Screen never receive either.

## Big Screen and controllers

A device can join or switch to Big Screen mode before launch. Big Screen devices are excluded from player counts and participant lists. The host role is independent from player participation. The host can advance the active turn and pause/resume the match without becoming an Alias player. Big Screen uses a TV-friendly layout and never receives the active card's secret data.

## Remaining work

- Richer team configuration (team sizes beyond two teams, team colours and avatars).
- Realtime push instead of the current polling refresh.
- Dedicated TV pairing and QR display.
- More detailed match history, round statistics, and rematch flow.
- Richer card metadata and a visual card editor.
