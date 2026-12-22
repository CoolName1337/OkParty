# Big Screen + Controllers

## Product principle

OkParty is designed for people physically gathered in one place. The room has one shared display surface (TV, monitor, projector) and individual controller surfaces (phones, tablets, or a TV remote). Big Screen is a first-class device mode, not a passive viewer mode.

## Presentation modes

- **Player**: a personal controller. It receives the viewer-specific player projection and, only while it is that member's turn, the private Alias word.
- **Big Screen**: a shared public display. It receives the public game projection, never the current secret word, and is excluded from player limits and game participant assignment.
- **Host authority is orthogonal**: the room host may use a Big Screen device and still launch/manage the room. Host controls are explicit host-only commands; they do not make the host a player.

## Device membership

A room member represents a device-bound identity in a room. `IsBigScreen` is a per-room device presentation mode persisted in the room snapshot. A device may choose its mode when creating/joining a room and may switch while the room is waiting. Switching into Player mode is rejected if it would exceed the game's player limit.

The initial implementation intentionally locks mode changes once the match starts. Supporting a live role handoff requires explicit semantics for a player who owns the active turn and must be designed separately; changing the projection alone must not silently alter the participant list or strand a turn.

## Alias behavior

- Big Screen shows team scores, current round, current explainer, authoritative turn countdown, and match status.
- Big Screen never receives the active word. The server projects it only to the active explaining player.
- A Big Screen host can mark a card correct or skipped through `alias.host.correct` and `alias.host.skip`. The module verifies the host role and still enforces the server turn deadline.
- Player devices retain the personal word and turn actions.

## TV input and accessibility

The Big Screen UI must be usable without a touchscreen: semantic buttons, visible focus, D-pad spatial navigation, Enter/OK activation, and a fullscreen affordance. Layouts prioritize large type and high-contrast controls at television viewing distance.

## Future work

1. Add a dedicated display pairing / room-code flow that can be opened independently of the host's browser session.
2. Add real-time push projections and remove polling as the primary game update mechanism.
3. Add explicit host pause/resume, manual turn completion, and score correction commands.
4. Support live device handoff without duplicating player identity or leaking private state.
5. Add browser/device tests for Android TV remotes, keyboard navigation, reconnect, and secret-word isolation.
