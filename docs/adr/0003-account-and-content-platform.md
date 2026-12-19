# ADR 0003: Accounts and a reusable content platform

- Status: Accepted
- Date: 2026-12-19

## Context

OkParty needs user-created content for Alias, quizzes, dubbing and future games. A separate pack system for every game would duplicate ownership, versioning, access control, moderation and editor infrastructure. Each game still has genuinely different content structures and validation rules.

Guests must continue to be able to join and play without registering. Creating and managing persistent user content is an account capability.

## Decisions

1. An OkParty account is a platform-level user identified by an internal UserId. External providers (starting with Google) are linked login methods, not the account identity itself.
2. A guest identity may be linked to one account. Linking preserves existing room memberships because those memberships continue to reference the guest identity.
3. Guests may create/join rooms and play official content. Creating, editing, importing, publishing or managing user-created content requires an authenticated account.
4. Content is platform-owned infrastructure. A content item has an owner, type, visibility, lifecycle status and immutable numbered versions.
5. Content payloads are JSONB and validated by a game-owned IContentTypeDefinition. The platform does not interpret game-specific payloads.
6. Content is private and draft by default. Publication is a separate explicit action; using private content in a room does not publish it.
7. A room/game launch must pin an exact content version. Running sessions must not change when an owner edits a later version.
8. A game module declares the content types it supports and consumes validated snapshots through game-specific adapters. Editors may be specialized per content type while sharing platform services.

## Initial content type

alias.words schema version 1 stores an object with a words array. Each entry has required text and optional difficulty and category. The first editor kind is word-list.

## Security and lifecycle

- Never authorize content access by an item ID alone; every owner operation checks the authenticated UserId.
- Private content is not returned by public/catalog endpoints.
- Room participants do not need accounts or owner permissions to play from the host-authorized snapshot.
- The room/session stores a content snapshot or immutable content-version reference with durable retention.
- External identities are unique by provider and provider subject. Do not auto-link accounts solely because email strings match.
- OAuth provider credentials are environment configuration and must never be committed.

## Consequences

The platform can add Quiz and Dubbing content types without changing content ownership/versioning tables. Each new type must supply a schema version, validator, editor integration and runtime adapter. Public discovery, sharing grants, moderation and media storage are later capabilities; the initial implementation deliberately keeps content private.
