# Payment provider onboarding checklist

Complete this for each provider and merchant account before enabling a route.

## Merchant and settlement eligibility

- [ ] Confirm the exact OkParty legal entity, registration country, tax ID and beneficial owners are eligible.
- [ ] Confirm onboarding for the actual Belarusian bank account and account holder name.
- [ ] Confirm payout currency, payout schedule, minimums, fees, rolling reserve and any conversion path.
- [ ] Obtain written confirmation that the provider permits a browser-based party-games SaaS with digital subscriptions and temporary passes.
- [ ] Confirm whether the provider acts only as acquirer/processor or as merchant of record; identify who is legally selling to the customer and issuing tax documents.

## Customer coverage and payment methods

- [ ] List supported customer countries and card-issuing countries separately.
- [ ] Confirm Visa/Mastercard/other schemes and local payment methods for each launch market.
- [ ] Confirm treatment of cards issued in Belarus, Russia and other restricted/high-risk regions.
- [ ] Confirm 3-D Secure/SCA, recurring card-on-file tokenization, off-session renewals and mandate requirements.
- [ ] Confirm refunds, partial refunds, chargebacks, disputes, retrieval requests and fraud tooling.

## Technical integration

- [ ] Obtain current API documentation, sandbox credentials and webhook signing/rotation instructions.
- [ ] Confirm idempotency support for checkout, refunds and webhook event delivery.
- [ ] Confirm stable provider identifiers for customer, subscription, payment, refund and invoice/receipt.
- [ ] Confirm subscription lifecycle events: activation, renewal, payment failure, grace period, cancellation, pause and expiration.
- [ ] Confirm one-time payment events and whether delayed/async payment methods can be used for HolidayPass.
- [ ] Confirm how to reconcile provider settlements against individual charges, refunds, fees, FX and bank deposits.

## Tax, legal and operations

- [ ] Determine VAT/GST/sales-tax collection and invoice/receipt obligations by customer market.
- [ ] Confirm consumer cancellation, withdrawal/refund and subscription renewal disclosure requirements.
- [ ] Publish pricing, terms, privacy, refund, support and legal entity details before production review.
- [ ] Agree support escalation, settlement reconciliation cadence and account suspension/dispute process.
- [ ] Store written provider approval and the exact country/payment-method allowlist in the deployment runbook.

A provider route stays disabled until all mandatory items are approved by the merchant, legal/tax adviser and provider. Marketing claims about global card acceptance are not sufficient evidence of merchant eligibility or settlement support.
