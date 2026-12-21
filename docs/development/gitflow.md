# GitFlow for OkParty

## Long-lived branches

- `main` — production-ready code only. Production deployments must use this branch (or a reviewed release merge).
- `dev` — integration branch. Feature work is merged here first and deployed to the shared test environment.
  
## Short-lived branches

- `feature/<name>` — branch from `dev`; open a PR back to `dev`.
- `release/<version>` — cut from `dev` when a release candidate is ready. Stabilize, test, then PR into `main`; merge the release back into `dev` afterwards.
- `hotfix/<name>` — branch from `main` for urgent production fixes; merge into both `main` and `dev`.

## Environment safety

- The shared test environment tracks `dev`; it must use non-production credentials and a separate database.
- Production tracks `main` and must set `ASPNETCORE_ENVIRONMENT=Production`.
- Development billing override routes are mapped only when the API environment is Development. Never set that environment variable in a deployed test or production environment that is publicly reachable.
- Branch separation is a release workflow, not a security boundary. Production secrets, databases, OAuth callbacks, and payment-provider credentials must be separate from development.
- CI runs on pushes and pull requests targeting `main`, `dev`, and `release/**`.

## Current working change

Billing and plan-capacity changes are developed in `feature/billing-plan-ui-upgrade-prompts` and will be proposed to `dev`. Cut `release/0.1.0` after the dev build has passed and the shared test environment has been checked.
