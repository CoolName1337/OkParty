# ADR 0002: Device-bound guest identity

- Status: Accepted
- Date: 2026-12-19

## Context

OkParty allows guests to create and join rooms without registration. A room member ID is an internal membership identifier, not proof of identity. Accepting it from an HTTP request or a SignalR method allows a caller to impersonate another room member.

## Decision

Use a server-issued, device-bound guest identity:

- A guest identity is independent from any individual room membership.
- Each room membership stores the guest identity ID alongside its internal member ID and platform role.
- The browser receives a cryptographically random 256-bit opaque session token in an HttpOnly cookie.
- PostgreSQL stores only the SHA-256 hash of that token, with creation, expiry, and revocation timestamps.
- Production uses a __Host- cookie with Secure, HttpOnly, SameSite=Lax, Path=/, and no Domain attribute. Local HTTP development uses a separate non-prefixed cookie name.
- Guest sessions expire after 30 days. Recovery is only through the cookie on the same browser/device. There is no cross-device transfer or account recovery.
- HTTP room actions and SignalR room-group joins resolve the guest identity on the server and derive the member ID from the room's persisted membership.
- Client requests must not carry a trusted MemberId.

## Consequences

- Losing browser cookies means losing access to that guest identity and its room memberships. The user can join again as a new guest where room rules permit.
- Existing room snapshots created before identity binding have no identity association; those memberships cannot be securely attributed to a browser and must be rejoined/recreated.
- Room/game roles remain room-scoped. Game-specific roles remain owned by each game module.
- Cookie-authenticated state-changing endpoints must retain SameSite protections and add Origin/CSRF validation before accepting cross-origin frontend deployments.
- Expired guest sessions need periodic cleanup; this is operational maintenance, not a recovery path.
