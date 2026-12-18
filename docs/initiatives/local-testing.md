# Local run and test (no Google account)

**Status:** In progress — sign-in verified end to end; this doc and the guide ship with it.

## Goal
Anyone can start the whole app on a laptop or container, sign in without Google, and test every page by hand or
from a script. Setup and troubleshooting live in [LOCAL-TESTING.md](../LOCAL-TESTING.md).

## What was built
- **`Scripts/dev-local.sh`** — `start | stop | status | reset`: Docker SQL, EF migrations, Azurite, test sign-in,
  Functions API (7074), client (7047). State under `.local/` (git-ignored).
- **`My.DevIdp`** — local-only OIDC provider (account picker, Google-shaped `id_token` + JWT `access_token`, JWKS,
  userinfo, silent-renewal answers like Google). Throwaway signing key per start. Not deployed, not referenced by the app.
- **`OidcAuthorityRules`** (`My.Shared/Rules`) — the one place that decides which authority the API and client trust.
  Google unless the host is Development **and** the override is a plain loopback URL.
- **`AuthMiddleware`** takes `IHostEnvironment` and resolves the authority/issuer through that rule; logs a warning
  when the local provider is trusted or an override is refused.
- **Client `Program.cs`** — loopback-only authority override plus an optional `appsettings.Local.json` overlay.
- **`LocalSeedRules` / `LocalDevSeeder`** — creates Dev Admin, Dev Manager and Dev User with their roles when the API
  starts in a local run, only when Development + the local test sign-in + an explicit `LocalSeed__Enabled=true` (set by
  `dev-local.sh`; `LOCAL_SEED=0` turns it off). Idempotent and additive; nothing is seeded by default and the production
  first-user setup is separate (it grants the same top roles, CRM included).
- **Help** — Overview → "Running on your own machine" (shown only on a local debug client).

## Decisions log
- *Own SQL container, port and database (`my-workspace-localtest-mssql`, 14334, `MyWorkspace_LocalTest`):* a test run must never
  write fake people into, or reset, a database used to set the product up for real. The script also forces its connection
  string over any existing `local.settings.json`.
- *Fake sign-in instead of bypassing auth:* the real validation path (JWT signature, issuer, audience, email-domain
  policy, DB user and roles) still runs, so local behavior matches production. Only the token issuer changes.
- *Mimic Google's silent-sign-in failure (`interaction_required`):* the app's silent-login fallback keys off it.
- *Seed people and roles at API start, not via SQL:* goes through the same Identity stack as provisioning and builds roles from
  `Constants`, so it cannot drift; a unit test checks every seeded role is assignable.
- *Per-start throwaway key:* nothing to leak or commit; the cost is that the API must restart with the provider.

## Open questions
- Persist the signing key so the provider can restart alone? (Convenience vs. one more file to guard.)
- ~~Should the production first-user setup also include CRM roles?~~ Yes — the first person to sign in to an empty workspace now also gets Manager and User Access in CRM (`FirstUserBootstrapRules`).
