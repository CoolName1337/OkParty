# Billing and monetization architecture

Status: proposed implementation baseline (2026-12-21). Product prices and numeric quotas are launch hypotheses, not production promises.

## Product model

OkParty uses a hybrid model:
- recurring subscriptions: Free, Plus, Pro, Ultra;
- one-time time-limited pass: HolidayPass (£1 for 24 hours of Pro-equivalent access);
- advertising inventory for eligible Free experiences;
- a provider-neutral payment boundary. Stripe is the first planned provider, not a dependency of the entitlement domain.

The product sells scale, creation capacity, media quality, room customization and social/co-hosting tools. Core game modes and the ability to join a friend's room should remain accessible.

### Draft plan positioning

| Plan | Draft price | Draft positioning |
| --- | ---: | --- |
| Free | £0 | Room capacity 6, starter pack quota, standard media, ads |
| Plus | £4.99/month | Larger rooms, more packs/storage, high-quality exports, room themes, no ads |
| Pro | £9.99/month | Room capacity 16, advanced social/co-op features, larger quotas, no ads |
| Ultra | TBD | Up to 99+ where the selected game/runtime supports it, highest quotas and host tools, no ads |
| HolidayPass | £1 / 24h | Temporary Pro-equivalent entitlement bundle; one-time purchase, no auto-renewal |

All amounts, VAT treatment, billing intervals, quotas and included feature lists must be reviewed before enabling checkout. Ultra's 99+ is a platform ceiling target, not a guarantee that every game supports 99 players.

## Core design rules

1. Entitlements are the authorization contract. Features ask for a named capability or quota; application code must not branch on plan names.
2. Account ownership, not room membership, grants paid benefits. The room host/creator's effective entitlements determine room-wide capacity and room-level presentation. A room must keep working if the host disconnects.
3. Games remain authoritative about their own limits. Effective room capacity is min(platform entitlement limit, game definition maximum). Launch also validates the game's minimum and maximum.
4. Join remains frictionless. Guests can join paid-host rooms without buying a plan. A guest creating a room receives Free limits unless the room is transferred to an entitled account under an explicit flow.
5. Time-limited grants are first-class. HolidayPass is an entitlement grant with starts_at and expires_at, not a fake subscription or plan mutation. It grants the Pro capability bundle for exactly 24 hours after activation.
6. Provider events are authoritative. Browser redirects never activate a purchase. Verified, idempotently processed provider webhooks update payment/subscription state and entitlement grants.
7. Fail closed for paid features, fail open for core play. If billing is temporarily unavailable, previously persisted active grants remain usable until their known expiry; core room join/play must not be blocked by a billing outage.
8. No destructive downgrade. When a quota falls, existing content is retained. Block new uploads/creation over quota and explain how to reduce usage or upgrade.
9. No ad interruptions during active gameplay. Ad slots are explicit, contextual placements in non-gameplay surfaces. No overlays that obscure controllers, Big Screen game state, or game actions.
10. Privacy-first advertising. No sensitive-category targeting or game-chat/content-based targeting. Consent, regional rules, age handling, frequency caps and provider policy must be implemented before serving third-party ads.

## Entitlement vocabulary

Use stable keys, not plan names. Initial keys:
- room.max_players (integer quota)
- content.max_packs (integer quota)
- media.storage_bytes (integer quota)
- media.max_upload_bytes (integer quota)
- media.download.quality (enum: standard/high/original)
- room.theme.custom (boolean)
- room.theme.premium_catalog (boolean)
- social.effects.extended (boolean; all effects need mute/report/safety controls)
- social.host_tools.advanced (boolean)
- ads.removal (boolean)
- big_screen.host_tools (boolean)

The catalog is data-driven. Unknown keys must not silently grant access. Quotas are evaluated against current usage and the requested operation.

## Effective entitlement resolution

Resolve grants for an account from its current subscription (active or explicitly supported grace state), active one-time purchases (HolidayPass), and future promotional/admin grants.

A grant contains source, entitlement key, typed value, start, expiry, and revocation metadata. Resolution is deterministic: for boolean features, any active grant can enable; for numeric quotas, use the highest active value; for enum quality, use the highest rank. Never trust client-supplied plan names or entitlement values.

Room creation/configuration stores the host account identity as owner and resolves room.max_players on the server. The selected game definition supplies its own maximum. The API returns the effective maximum to the client. At join and launch, enforce the same server-side result. Do not count Big Screen display devices as players.

## Persistence model (PostgreSQL)

- billing_plans: stable plan code, display metadata, active flag.
- billing_prices: provider-neutral price points, currency, interval, provider price reference, effective dates.
- billing_customers: account-to-provider customer mapping.
- subscriptions: provider subscription ID, account, plan/price, status, period boundaries, cancellation state.
- billing_purchases: one-time orders and fulfillment state (HolidayPass and future add-ons).
- entitlement_definitions: key, value type, validation metadata.
- plan_entitlements: plan-to-entitlement values.
- entitlement_grants: account grants from subscription, purchase, promotion or admin source, with effective dates.
- usage_counters: account + meter + period counters; use transactional updates for quota enforcement.
- billing_webhook_events: provider event ID unique per provider, payload hash, processing state, timestamps and error.
- ad_placements / ad_impressions only if OkParty owns serving and measurement. Prefer a provider adapter and minimal event retention; do not store unnecessary personal profiles.

Use UUID account references and foreign keys. Monetary values are integer minor units plus ISO currency code; never floating-point money. Store provider payloads only when necessary, restrict access, and apply retention limits.

## API boundary (target)

Authenticated account endpoints:
- GET /api/v1/billing/overview
- GET /api/v1/billing/plans
- POST /api/v1/billing/checkout/subscription
- POST /api/v1/billing/checkout/holiday-pass
- POST /api/v1/billing/portal
- GET /api/v1/billing/transactions

Provider webhook endpoint:
- POST /api/v1/billing/webhooks/{provider} (signature verification, idempotency, replay protection).

Entitlement endpoint:
- GET /api/v1/account/entitlements for UI display only. Authorization must always resolve entitlements on the server.

Ads:
- GET /api/v1/ads/placements/{placementKey} returns a safe placement decision/ad payload or no-fill. It must not be a client-side entitlement authority.
- Record impressions/clicks with consent and frequency limits; avoid personal data beyond provider-required consent signals.

## Provider boundary

IPaymentProvider owns customer creation, subscription checkout, one-time checkout, portal sessions, webhook signature verification and event normalization. Billing domain services consume normalized events and never depend on Stripe SDK types. Stripe is the first adapter after the core entitlement foundation is tested.

## Suggested module layout

src/backend/OkParty.Api/Billing/
  BillingEndpoints.cs
  BillingService.cs
  SubscriptionService.cs
  EntitlementService.cs
  UsageService.cs
  AdvertisingService.cs
  IPaymentProvider.cs
  WebhookEndpoints.cs
  Models/

## Delivery sequence

1. Foundation: entitlement definitions/catalog, persistence migration, resolver, account entitlement endpoint, tests.
2. Enforcement: pack count/storage/upload/export limits and room capacity, including host identity propagation and game-specific caps.
3. Billing UI: plan comparison, current grants, usage, HolidayPass activation/purchase entry point.
4. Advertising: explicit placements, no-gameplay rule, consent/frequency caps, provider adapter and no-fill behavior.
5. Payments: provider adapter, checkout/portal, webhook verification/idempotency, refunds/cancellation/grace handling.
6. Production hardening: audit logs, metrics, reconciliation jobs, abuse controls, tax/legal review, load tests.

## Open product decisions before live checkout

- Confirm Plus and Pro pricing and monthly/annual options.
- Confirm Plus room cap and exact pack/storage/export quotas.
- Confirm whether HolidayPass is activated immediately at successful payment or can be stored and activated later. Recommended: activation on confirmed payment, with exact 24-hour expiry.
- Confirm Ultra pricing and whether it is self-serve or contact/special purchase.
- Select advertising provider and consent-management approach for UK/EU/other regions.
- Define the social-effect catalogue and safety controls before enabling effects that target another player.
