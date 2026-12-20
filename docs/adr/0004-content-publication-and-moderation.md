# ADR 0004: Shared content publication and moderation foundation

- Status: Accepted
- Date: 2026-12-20

## Context

OkParty content packs are authored by different game modules but need one consistent way to publish, discover, share, report and eventually moderate them. Quiz questions, Alias word lists, custom-game boards, dubbing scenes and future content types must use the same platform lifecycle without the platform interpreting their payloads.

## Decisions

1. Publication is a platform capability shared by every registered content type. Game modules continue to own payload schemas and validation.
2. New content remains private and draft by default. Publishing is an explicit owner action.
3. Publishing supports Public and Unlisted visibility. Public content appears in discovery; Unlisted content is reachable by its direct content link but is omitted from discovery.
4. Publication is immediate for now. There is no mandatory manual review queue or approval gate in the publishing path.
5. Published content is immutable through the existing editor path. An owner must unpublish it before editing; republishing makes the updated draft public.
6. Room setup can resolve an owner's own draft or a published Public/Unlisted pack. Other users and guests can only resolve published Public/Unlisted packs. A room stores the immutable version snapshot.
7. Reports are account-authenticated and deduplicated per reporter/content item. Reporting does not automatically hide content.
8. The platform stores moderation state independently from publication status and visibility. States clear, under_review, restricted, and removed are reserved for future moderation workflows.
9. Reports and moderation events have durable database records. Moderator queue, staff roles, review UI and enforcement actions are intentionally deferred.

## Consequences

The same publish/discover/report endpoints work for all IContentTypeDefinition registrations. Public discovery is filtered to published, Public, moderation-clear items. Unlisted content is not indexed. The moderation schema can later support human review, content restrictions, audit history and appeals without changing game payload contracts.
