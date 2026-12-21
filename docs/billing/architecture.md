# Billing and international monetization architecture

Status: implementation baseline, 2026-12-21. Prices outside the USD reference market and numeric quotas remain provisional. No live payment provider is configured.

## Product model

Hybrid monetization:
- Recurring subscriptions: Free, Plus and Pro.
- One-time HolidayPass: $1 for 24 hours of Pro-equivalent access.
- Contextual advertising on eligible Free surfaces.
- Provider-neutral payment integration with multiple providers and routing by approved market/payment method.

| Plan | Reference price | Room capacity | Positioning |
| --- | ---: | ---: | --- |
| Free | $0 | 6 | Core games, 120 MB shared media storage, 10 MB per upload, standard download access, ads |
| HolidayPass | $1 / 24h | Pro-equivalent | Temporary Pro access for 24 hours |
| Plus | $4.99/month | 16 | 10 GB shared media storage, 100 MB per upload, enhanced download access, room themes, social effects, advanced Big Screen tools, no ads |
| Pro | $9.99/month | 99 | 20 GB shared media storage, 100 MB per upload, original-file download access, all host tools, no ads |

USD prices are reference points requested by the product owner: 499/999/100 minor units. They are not global price promises. Local price points must be explicitly configured and approved. Do not calculate checkout amounts from live FX. Storage and upload quotas remain subject to operational cost review. Pack count is unlimited; total uploaded media is constrained by the plan storage allowance.

## International pricing, currency and settlement

Keep these separate:
1. Display locale — language and formatting.
2. Market/country — selected from verified billing country and market policy. IP may suggest a default, never prove billing country.
3. Presentment currency — currency charged to the customer (USD, EUR, GBP, BYN or others only where legally and provider-supported).
4. Settlement currency — currency paid by the provider to its merchant balance/bank.
5. Payout jurisdiction — legal merchant entity, bank account and country receiving funds.

billing_prices stores a fixed market/country/locale price, currency and provider mapping. Amounts are integer minor units, never floating point. Currency exponent metadata must handle zero-decimal currencies. Checkout locks the exact price row and stores a price snapshot. Do not silently convert a USD list price into local currency at checkout.

Purchasing-power-adjusted local prices are commercial decisions with tax and fee margins, not just FX conversion. Store effective dates so existing subscribers retain their contracted recurring price until an explicit migration/consent policy applies. Persist presentment and settlement currencies independently.

The first migration seeds only USD reference price points. EUR, GBP, BYN and other currencies are intentionally not invented. Add them after provider onboarding, tax review and price approval.

## Belarus settlement and provider strategy

The intended payout destination is a Belarusian settlement account. This is a merchant onboarding and legal-entity constraint, not a frontend setting. A gateway advertising international card acceptance does not guarantee onboarding for our entity, all card-issuing countries, recurring foreign-card payments, refunds/disputes, settlement to our actual bank, or approval to sell digital subscriptions in every target market.

Stripe is NOT selected. Its official global availability list does not include Belarus as a supported merchant country, and Stripe states that users located in Belarus are not supported. Do not route Belarus-registered merchant revenue through Stripe or use another jurisdiction as a workaround without a genuine eligible entity, local substance, bank account and legal/compliance approval.

Providers to request written offers and API documentation from (not approved integrations):
- WEBPAY: publicly describes international card acquiring, recurring payments, and BYN/RUB/EUR/USD payment currencies with a Belarusian bank account. Confirm card issuer geography, SaaS subscription underwriting, foreign-card recurring rules, settlement currency, reserves and chargeback terms.
- PLATIO: publicly describes acquiring, foreign cards and ERIP; international cards appear in its Corporate offering. Confirm recurring billing/tokenization, issuer geography, payout currencies and account eligibility.
- PayHot: publicly describes recurring payments, ERIP and international cards. Confirm eligible merchant entities, accepted card issuers, fiat payout routes and settlement currencies.

No provider is chosen here. Select only after written confirmation of the actual merchant jurisdiction, beneficial owners, Belarus bank, target card regions, recurring payments, refunds, disputes, tax documents and reserves. Do not design around cryptocurrency as a default workaround.

Market routing is an explicit allowlist by customer country, card issuer region, payment method, provider account status and sanctions/compliance decision. If no approved route exists, checkout is unavailable with a localized explanation. Russia/Belarus-issued cards and sanctioned parties/regions require current legal/provider review; do not promise coverage across the CIS as one market.

## Core design rules

1. Entitlements are the authorization contract. Features request named capabilities/quotas; code does not branch on plan names.
2. Account ownership, not room membership, grants paid benefits. The room host/creator's entitlements determine room-wide capacity and presentation. Guests may join paid-host rooms for free.
3. Games own their own limits. Effective room capacity is min(platform entitlement, selected game's maximum). Enforce at room creation, join and launch. Big Screen devices do not count as human players.
4. HolidayPass is a time-bounded grant, not a plan mutation or subscription. It starts only after confirmed payment and expires exactly 24 hours later.
5. Verified, idempotently processed provider webhooks update payment state and grants. Browser redirects never activate purchases.
6. Paid features fail closed; core play fails open. Persisted grants remain valid until known expiry during billing outages.
7. Downgrades never delete content. Block new usage over quota and explain options.
8. No ads during active gameplay. Use explicit non-gameplay placements only.
9. Advertising is privacy-first: no sensitive-category targeting or game-chat/content targeting. Consent, regional rules, age handling and frequency caps are prerequisites.
10. Taxes, disclosures and cancellation are country-aware. Review VAT/GST/sales tax, digital services, renewal notices, refunds and consumer withdrawal rights.

## Entitlement vocabulary

- room.max_players (integer)
- media.storage_bytes (integer)
- media.max_upload_bytes (integer)
- media.download.quality (standard/high/original; describes download access tier, not upload size)
- room.theme.custom (boolean)
- room.theme.premium_catalog (boolean)
- social.effects.extended (boolean; effects require mute/report/safety controls)
- social.host_tools.advanced (boolean)
- ads.removal (boolean)
- big_screen.host_tools (boolean)

Unknown keys never grant access. Numeric quotas use the highest active grant; booleans are enabled if any active grant enables them; quality uses standard < high < original. Actual file transcoding/quality variants are not implemented yet; the current media endpoint serves the original stored file, so the tier is currently descriptive only. New non-monotonic entitlement types need explicit merge rules.

## Effective entitlement resolution

Resolve the account's baseline from its current active subscription, or Free if none exists, then merge active purchase/promotion/admin grants. A grant stores source, entitlement key, typed JSON value, start, expiry and revocation metadata. HolidayPass adds the Pro bundle temporarily without changing the recurring plan.

GET /api/v1/account/entitlements is for UI display only. Every protected operation must resolve entitlements on the server.

## Persistence model

- billing_plans and plan_entitlements: stable plan catalog and capabilities.
- billing_prices: fixed market/country/locale prices, presentment currency, minor-unit amount, provider/account mapping, settlement currency and tax behavior.
- billing_provider_accounts and billing_provider_routes: approved merchant accounts and explicit market/payment-method routing.
- billing_customers: account-to-provider customer mappings.
- subscriptions: provider subscription, account, plan/price, status, period and cancellation.
- billing_purchases: one-time orders and fulfillment state.
- billing_transactions: immutable charge/refund/dispute snapshots with presentment currency, settlement currency, gross/net/tax amounts, FX metadata and invoice reference.
- entitlement_definitions and entitlement_grants: typed definitions and time-bounded access.
- usage_counters: account + meter + period; update transactionally.
- billing_webhook_events: unique provider event ID, payload hash, processing state and timestamps.
- billing_price_books: market/currency/locale grouping.

Use UUID account references and foreign keys. Money is integer minor units plus ISO currency code. Never infer settlement currency from presentment currency. Restrict provider payload access and retention.

## API boundary (target)

- GET /api/v1/billing/overview
- GET /api/v1/billing/plans?country=...&locale=...
- POST /api/v1/billing/checkout/subscription
- POST /api/v1/billing/checkout/holiday-pass
- POST /api/v1/billing/portal
- GET /api/v1/billing/transactions
- POST /api/v1/billing/webhooks/{provider}
- GET /api/v1/account/entitlements (implemented for UI display; server authorization remains mandatory)
- GET /api/v1/ads/placements/{placementKey} (future)

## Provider boundary

IPaymentProvider owns customer creation, subscription/one-time checkout, portal sessions, webhook signature verification, refunds and normalized provider events. Billing services do not depend on vendor SDK types. Multiple providers can coexist; routing selects only an explicitly enabled provider account. Checkout remains disabled while provider status is pending.

## Delivery sequence

1. Foundation: schema, plan/entitlement catalog, resolver and account endpoint.
2. Enforcement: room capacity, shared media storage and per-upload limits on the server. Pack count is not quota-limited.
3. Billing UI: plan comparison, current grants, media storage usage and HolidayPass.
4. Provider onboarding: written PSP comparison, settlement validation, legal/tax review and route allowlist.
5. Advertising: placements, consent, frequency caps, no-gameplay rule and no-fill behavior.
6. Payments: provider adapters, checkout/portal, verified idempotent webhooks, refunds, cancellations, grace handling and reconciliation.
7. Hardening: audit logs, metrics, fraud/abuse controls, tax/invoice handling and load tests.

## Launch blockers

- Confirm legal merchant entity, beneficial owners and Belarus bank settlement details.
- Obtain written PSP confirmation for international card acceptance and recurring SaaS subscriptions.
- Decide launch countries/card-issuer regions and explicitly exclude unsupported/sanctioned routes.
- Approve EUR/GBP/BYN and other local prices; decide tax-inclusive/exclusive display rules.
- Confirm annual subscriptions, renewal notice, cancellation, refund and consumer-rights policies.
- Approve quotas and HolidayPass activation/expiry/refund behavior.
