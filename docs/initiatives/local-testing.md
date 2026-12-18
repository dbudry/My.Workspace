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
- **Help** — Overview → "Running on your own machine" (shown only on a local debug client).

## Decisions log
- *Fake sign-in instead of bypassing auth:* the real validation path (JWT signature, issuer, audience, email-domain
  policy, DB user and roles) still runs, so local behavior matches production. Only the token issuer changes.
- *Mimic Google's silent-sign-in failure (`interaction_required`):* the app's silent-login fallback keys off it.
- *Per-start throwaway key:* nothing to leak or commit; the cost is that the API must restart with the provider.

## Open questions
- Persist the signing key so the provider can restart alone? (Convenience vs. one more file to guard.)
- A scripted seed (users with module roles) so first runs skip the manual Admin → Users step.
