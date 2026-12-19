# Account sign-in and local OAuth setup

OkParty keeps guest play and registered accounts separate:

- Guests can create/join rooms and play without registering.
- User-created content management requires an account.
- A successful provider login links the current device-bound guest identity to the internal OkParty UserId. Existing room memberships continue to reference the same guest identity.

## Google OAuth

The API enables the Google handler only when both settings are present:

- Authentication__Google__ClientId
- Authentication__Google__ClientSecret

For local development with the Vite frontend, register this authorized redirect URI in Google Cloud:

http://localhost:5173/api/v1/auth/google/callback

Set the two configuration values as environment variables before starting the API. Do not commit credentials to appsettings files or source control. The frontend Vite proxy forwards /api paths to the API, including the OAuth callback.

Start sign-in by navigating the browser to /api/v1/auth/google. The API returns the user to / after successful authentication. If credentials are absent, the endpoint responds with 503 identity.google_not_configured.

## Account API

- GET /api/v1/account returns the authenticated account or 401.
- POST /api/v1/auth/logout clears the account cookie.
- Guest session bootstrap remains POST /api/v1/guest/session.

## Content API

Content endpoints require the account cookie:

- GET /api/v1/content/types is public metadata and lists installed content types.
- GET /api/v1/content lists the current user's items.
- POST /api/v1/content creates a private draft.
- GET /api/v1/content/{id} reads an owned item and its current version.
- PUT /api/v1/content/{id} appends a version to an owned draft and requires ExpectedVersion.

The first registered type is alias.words. The initial API does not expose publication or sharing. A private pack selected by a host will later be pinned into the room's game setup; other room participants do not need accounts or pack ownership.
