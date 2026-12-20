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

## Versioning

content_items.current_version points to the current immutable row in content_versions. Updates append a new version; they do not overwrite an existing payload. A game launch copies the selected version, schema version, content type ID, and opaque JSON payload into the durable room setup. The room/game module consumes that immutable snapshot; a running session never reads a moving current_version pointer. The platform does not interpret payload fields. Each game definition declares its supported content type IDs, and the selected game module interprets its own payload.

## Access model

- Guest room access remains independent from account access.
- Content management endpoints require okparty_user_id in the authenticated account cookie.
- Owners may manage their private drafts.
- Room participants can play from the host-authorized snapshot without receiving content-management permissions.
- Public/unlisted visibility is reserved in the model but not exposed by the first API slice.

## Adding another game

A new game adds its content type definition and validator. For example, quiz.questions can validate prompt, answer options, correct option and explanation; dubbing.scenes can validate scene text, media references and voice assignments. It reuses the same owner, version, status and access infrastructure.
