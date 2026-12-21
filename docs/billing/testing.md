# Billing subscription testing

## Development plan overrides

1. Start the API with `ASPNETCORE_ENVIRONMENT=Development` and use a local database.
2. Sign in with a local test account and open `/billing`.
3. Use the Development-only test-plan selector to apply Free, HolidayPass, Plus, or Pro.
4. Check the current plan and effective entitlements in Billing.
5. Test room capacity, media upload limits, and total media storage.

Plan limits:
- Free: 6 players per room, 120 MB shared media storage, 10 MB per upload.
- HolidayPass: Pro-equivalent entitlements for 24 hours.
- Plus: 16 players per room, 10 GB shared media storage, 100 MB per upload.
- Pro: up to 99 players per room (subject to each game's own maximum), 20 GB shared media storage, 100 MB per upload.

There is no pack-count quota. Packs consume the shared media storage allowance.

The room capacity endpoint resolves the host's plan, then the client displays the lower of the plan limit and the selected game's maximum. The server remains authoritative and enforces the limit when a player joins.

The Billing plan cards open a details modal. The purchase CTA intentionally does not initiate checkout while no payment provider is configured.

## Ad-free upsell integration

When an ad placement is eventually rendered, it can dispatch `window.dispatchEvent(new Event("okparty:ad-visible"))`. The app will show the ad-free upgrade prompt with a link to Billing. The event listener is only a UI hook; the advertising system and actual ad delivery are not implemented yet.

## Safety

- Never enable the development environment or dev billing endpoint in production.
- Dev overrides are account-scoped test grants. They do not create subscriptions, purchases, transactions, or payment-provider events.
- Use a local test account without a real active subscription when validating the Free baseline.
- A local database is separate from production. Applying a dev plan does not change a production account.
