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
- `teamMode`: `balanced` or `manual`, default `balanced`.

The game definition validates the selected preset and settings and returns the normalized settings document. The JSON Schema is exposed as descriptive metadata for clients; server-side validation remains authoritative.

## Game loop

Alias is a team-based word explanation game. A player explains a target word without saying the target word; teammates try to guess it before the turn ends. Correct answers increase the active team's score. Skipped cards advance without adding points.

## Module responsibilities

The Alias module owns game-specific state, command validation, score changes, game events, and safe state projection.

The platform owns room membership and authorization, turn timers and authoritative time, command idempotency and expected-version checks, persistence, reconnects, and realtime fan-out.

## Commands

| Command | Purpose |
|---|---|
| `alias.correct` | Mark the current card as correctly guessed. |
| `alias.skip` | Skip the current card. |

## Events

- `alias.game_started`
- `alias.answer_correct`
- `alias.card_skipped`

## State and privacy

The initial state tracks phase, round, active team, current turn member, team scores, team membership, card cursor, card deck, and optional turn end timestamp.

The deck must never be included in a public room projection. A production implementation should use separate host/player projections and deliver the active target card only to the explaining player through a private recipient-scoped message.

## Remaining game work

Private Alias word packs can be selected when creating a room. The server verifies ownership, pins each selected content ID and version with its word payload in the room setup, and copies that immutable snapshot into the game session at launch. The deck is shuffled, de-duplicated across selected packs, and never repeats a card; it ends when the deck is exhausted or the target score is reached. State projection removes the deck and pack payload for every viewer, exposing only the active word to the current explaining player. Remaining work includes forbidden words, configurable penalties, pause/resume, manual team balancing, and the full Big Screen / Player Controller UI. The room-start endpoint is connected to `IGameModule.Start`. A device can join or switch to Big Screen mode before launch; Big Screen devices are excluded from player counts and participant lists. The room host can advance the active turn with host-only `alias.host.correct` and `alias.host.skip` commands without becoming a player. The Big Screen projection hides the secret word.
