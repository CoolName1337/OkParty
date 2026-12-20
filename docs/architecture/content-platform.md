# Content platform

## Responsibilities

The Content Platform owns content identity, ownership, metadata, visibility, lifecycle, immutable versions and access checks. It does not own the meaning of game payloads.

A content type is registered by a game module through IContentTypeDefinition:

- stable ContentTypeId such as alias.words or quiz.questions;
- display metadata and current schema version;
- a validation function for the versioned JSON payload;
- an editor kind that lets the frontend select a specialized editor.

The platform uses one generic content lifecycle and storage model. The frontend may provide specialized editors for each content type; a single universal form is not required.

## Initial API surface

- GET /api/v1/content/types: available content type descriptors.
- GET /api/v1/content: list the authenticated user's content.
- POST /api/v1/content: create a private draft (account required).
- GET /api/v1/content/{id}: retrieve an owned item and its current immutable version.
- PUT /api/v1/content/{id}: append a new version to an owned draft using optimistic concurrency.

The platform currently supports `alias.words` and `quiz.questions`. All new items are private drafts. Public publication and explicit sharing grants are not part of this slice.

## Publication and discovery

- POST /api/v1/content/{id}/publish: owner publishes a draft as Public or Unlisted.
- POST /api/v1/content/{id}/unpublish: owner returns a published item to a private draft.
- GET /api/v1/content/discover: public discovery with content-type and text filters; only published, Public and moderation-clear items are returned.
- GET /api/v1/content/public/{id}: retrieves a published Public or Unlisted item by ID. Unlisted items are not included in discovery.
- POST /api/v1/content/{id}/report: authenticated users can report published content. One report per account and item; reports do not automatically hide content.

Publication is immediate. Published content must be unpublished before editing through the current editor flow. Owners can still use their own drafts in a room; guests and other accounts can use published Public or Unlisted packs. Room setup pins the selected immutable content version.

Moderation groundwork is stored separately from publication: each item has a moderation state, reports are persisted, and moderation events have an audit table. No staff review gate, moderator UI, automatic takedown or enforcement workflow is active yet. See [ADR 0004](../adr/0004-content-publication-and-moderation.md).

## Versioning

content_items.current_version points to the current immutable row in content_versions. Updates append a new version; they do not overwrite an existing payload. A game launch copies the selected version, schema version, content type ID, and opaque JSON payload into the durable room setup. The room/game module consumes that immutable snapshot; a running session never reads a moving current_version pointer. The platform does not interpret game-specific payload fields. Each game definition declares its supported content type IDs, and the selected game module interprets its own payload. Media is the shared exception: payloads may contain `mediaAssetId` references, whose ownership is validated by the platform and whose binaries remain outside JSON snapshots.

## Access model

- Guest room access remains independent from account access.
- Content management endpoints require okparty_user_id in the authenticated account cookie.
- Owners may manage their private drafts.
- Room participants can play from the host-authorized snapshot without receiving content-management permissions.
- Public/unlisted visibility is reserved in the model but not exposed by the first API slice.

## Adding another game

A new game adds its content type definition and validator. For example, quiz.questions can validate prompt, answer options, correct option and explanation; dubbing.scenes can validate scene text, media references and voice assignments. It reuses the same owner, version, status and access infrastructure.

## Media assets

Media binaries are managed by the shared Media Platform, not by individual games. Content versions store stable `mediaAssetId` references and optional presentation metadata. The platform validates that every referenced asset belongs to the content owner before saving or pinning a pack into a room.

Game modules project media references in their normal viewer state. A shared projector enriches those references with short-lived room/member-scoped URLs; the API checks the token and current room membership before serving bytes. This keeps private pack assets out of public URLs while allowing phones and BigScreen to render the same content.

See [Media Assets](../platform/media-assets.md) for storage providers, upload API, limits, and planned processing extensions.
