# Billing UI and subscription testing

## Real payment status

Checkout is intentionally disabled. The USD prices shown in the Billing page are reference prices only; no provider account is connected and no payment is taken. Do not treat a development plan override as a purchase, invoice, subscription, or proof of a successful payment.

## Test plans with your own account

1. Run the API with `ASPNETCORE_ENVIRONMENT=Development` and your local development database. Never set the production API environment to Development.
2. Sign in to OkParty with the Google account you want to test. The Billing tools are account-scoped; a guest session cannot change an account's plan.
3. Open **Billing** from the account menu, or navigate to `/billing`.
4. In the Development-only test controls, choose Free, Plus, Pro, or HolidayPass and apply it. Clicking a plan card also applies that test plan.
5. Refresh Billing to confirm the active plan and inspect the entitlements shown below the plan cards.
6. Verify the actual feature gates:
   - Room capacity: Free 6, Plus 16, Pro/HolidayPass 99, subject to the selected game's own maximum.
   - Content creation: Free 3 packs, Plus 100, Pro/HolidayPass 500.
   - Media upload/storage: use the quotas displayed on the page.
   - HolidayPass: Pro-equivalent grants expire automatically after 24 hours.
7. Choose Free again to revoke the development override and return to the normal Free fallback (provided the account has no real active subscription).

## Safety and implementation details

- The plan-switch endpoint exists only when the API host reports `IHostEnvironment.IsDevelopment()`; production does not map `POST /api/v1/dev/billing/plan`.
- The endpoint requires an authenticated account and changes only that account's development grants.
- Development grants are not inserted into `subscriptions`, `billing_purchases`, or `billing_transactions`; they do not simulate provider webhooks or money movement.
- Switching away from a test plan revokes the previous development grant set. HolidayPass grants use a 24-hour expiry.
- If you need to test a clean Free baseline, use a local development account/database without an active subscription.
- The development switch is not an admin panel and must never be exposed by setting a production environment to Development.
