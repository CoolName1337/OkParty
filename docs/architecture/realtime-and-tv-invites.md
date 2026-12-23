# Realtime rooms and TV-first invites

## Device model

A room member is a device-bound identity, not a browser tab or a user account. A television can create a room as the Host with `IsBigScreen=true`; only the host device may choose or change that display mode. A phone signed into the same OkParty account still joins with its own device guest identity and becomes a separate Player member, but cannot promote itself to BigScreen. This is intentional: account identity does not collapse two physical controllers into one room participant.

The TV creation entry point is `/tv`. It preselects Big Screen when creating a room. The regular home route remains available. In a waiting room, the shared invite QR encodes `/join/{roomCode}`; scanning it opens the normal join flow and does not create a separate pairing relationship.

## Realtime transport

- Clients connect to `/hubs/rooms` using the authenticated same-origin cookie session.
- `RoomHub.JoinRoom(roomCode)` resolves the caller's device identity, verifies membership, then joins both `room:{roomId}` and `member:{memberId}` SignalR groups.
- Successful room mutations publish a lightweight `RoomChanged` invalidation to the room group. Clients reload the REST projection, which remains viewer-specific and secret-safe.
- The Redis Streams game-event dispatcher sends public events to the room group and private events only to the corresponding member group.
- The React room page subscribes to `RoomChanged`, `RoomGameStarted`, `GameVersionAdvanced`, and `GameEvent`. It re-joins after automatic reconnect and refreshes state after reconnect.
- A 30-second REST refresh remains as a resilience fallback; it is no longer the primary synchronization mechanism. The in-game countdown remains a local display clock based on the server-provided deadline.

## Security boundaries

SignalR groups are assigned server-side only after membership verification; clients cannot choose arbitrary group names. The hub sends invalidation/events rather than a shared room snapshot. The client fetches the normal member-specific REST projection, preserving private Alias word visibility rules. Private outbox events use member groups and are not broadcast to the room group.
