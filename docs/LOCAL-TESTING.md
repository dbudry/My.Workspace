# Run and test locally (no Google account)

Run the whole app on your own machine — Linux, macOS, WSL or a container — and drive every page, **without a
Google Cloud project**. A small **local test sign-in** stands in for Google, and **Azurite** stands in for Azure
Storage. Use this to try a change in a real browser, take screenshots, or let a script click through the app.

> Need real Google sign-in, Calendar or Drive? Use the Windows flow in
> [SETUP-FROM-SCRATCH.md](SETUP-FROM-SCRATCH.md) / [DEVELOPMENT.md](DEVELOPMENT.md) instead.

## What you need

| Tool | Why |
|---|---|
| .NET SDK 10 | Builds and runs the API, client and test sign-in |
| Node.js + npm | Installs Azurite and Azure Functions Core Tools the first time (kept under `.local/tools`; skipped if already on `PATH`) |
| Docker | SQL Server 2022 container (`my-workspace-mssql`) |
| `dotnet-ef` | `dotnet tool install --global dotnet-ef` (applies migrations) |

## Start

```bash
Scripts/dev-local.sh start
```

It starts everything, applies migrations, and prints `Ready.` with the URL. The first run pulls the SQL image and
installs the two npm tools, so allow several minutes.

| Part | Address | What it is |
|---|---|---|
| App (Blazor client) | http://localhost:7047 | Open this one |
| API (Azure Functions) | http://localhost:7074/api | Same API as production |
| Test sign-in | http://localhost:7099 | Stands in for Google |
| SQL Server | localhost,14333 | Docker; database `MyWorkspace_Dev` |
| Azurite | 127.0.0.1:10000–10002 | Azure Storage emulator (see below) |

Logs are in `.local/logs/`. Other commands:

```bash
Scripts/dev-local.sh status   # what is up
Scripts/dev-local.sh stop     # stop what start launched (SQL container stays)
Scripts/dev-local.sh reset    # stop, remove the SQL container and local data (wipes the dev database)
```

Environment overrides: `LOCAL_SQL_PORT`, `LOCAL_SQL_PASSWORD`, `LOCAL_DB_NAME`, `LOCAL_EMAIL_DOMAIN` (default `example.com`).

## Sign in

Open http://localhost:7047 and choose **Log in with Google**. You land on the **local test sign-in** page, not Google:
pick **Dev Admin**, **Dev Manager** or **Dev User**, or type any address on the allowed domain.

- **The first person to sign in becomes the global Admin** (same rule as a real install). Start with **Dev Admin**.
- Everyone else must be **added first**: as the Admin open **Admin → Users → Add User** with their address
  (for example `manager@example.com`), then sign in as that person. Until then they are refused with
  "not provisioned by admin".
- Roles are scoped per module. A global Admin does **not** automatically open CRM or Tyme pages — give the user
  the module role (for example `Manager:Crm`, `Manager:Tyme`) under Admin → Users.
- **CRM is not in the first user's starting roles.** The first sign-in gets Tyme, Intranet, Organizations and Expenses
  roles only. To use CRM: **Admin → Users →** the pencil on your row **→** type `crm` in *Roles* and pick
  **Crm — User Access**, **Crm — Manager** and **Crm — Editor** **→ Save**, then reload. The CRM menu (Board, List,
  Reporting, Settings) appears. Moving a potential to **Billable** is refused until its billing readiness
  checklist is complete; that is expected.
- Sign-in lasts an hour, like a real token. Sign out and in again to switch person.

## What works and what does not

Works the same as production: every page, the API, validation, roles and caching, including the
CRM, Tyme, Expenses and Intranet flows.

Needs real Google credentials and so does **not** work here: **Connect Google** (Calendar sync, Drive picker,
Drive attachments). Those buttons return an error locally; that is expected.

## Why Azurite

The Functions host needs an Azure Storage account for its queues, timers and locks (for example the
Google Calendar import queue). In Azure that is a Storage account; locally **Azurite** emulates it, so the
background-work code paths run for real. `dev-local.sh` starts it for you (data in `.local/azurite`).
Azurite is only storage — it has nothing to do with sign-in.

## Drive it from a script

The app is an ordinary web page, so a browser-automation tool can sign in and click through it. With Playwright:

```js
await page.goto('http://localhost:7047/');
await page.getByText(/log in with google/i).first().click();
await page.getByRole('button', { name: /Dev Admin/ }).click();
await page.waitForURL('http://localhost:7047/');   // signed in, on the dashboard
await page.screenshot({ path: 'dashboard.png' });
```

## How it stays safe

The local test sign-in issues tokens signed with a **throwaway key created each time it starts**. Trusting it is
guarded in several places:

- The API only trusts it when it runs in the **Development** environment (`func start` sets this). In any other
  environment the `Google__OidcAuthority` setting is **ignored** and Google is used.
- The override must be an `http(s)` **loopback** address (`localhost`, `127.0.0.1`); anything else — a real host,
  a private IP, an address with credentials/query/fragment — is refused and Google is used.
- The test sign-in itself only answers requests from the same machine.
- The API logs a warning on every start in which the local provider is trusted.
- The browser override (`appsettings.Local.json`, generated by the script and git-ignored) is read only when the
  app is served from `localhost`.

Rules: `My.Shared/Rules/OidcAuthorityRules.cs`. Provider: `My.DevIdp/`. Tests:
`My.Tests/Rules/OidcAuthorityRulesTests.cs`, `My.Tests/Authorization/DevIdpTokensTests.cs`.

## Troubleshooting

| Symptom | Fix |
|---|---|
| Every API call returns 401 after you restarted only one part | The sign-in's signing key changes each start and the API caches it. Run `Scripts/dev-local.sh stop` then `start` so they restart together. |
| Stuck on "Completing sign-in…" | Clear site data for `localhost:7047` (stale sign-in state) and try again. If it persists, check `.local/logs/idp.log` and `client.log`. |
| "Docker daemon is not running" | Start Docker, then `start` again. First SQL boot can take a few minutes. |
| Port already in use (7047 / 7074 / 7099) | Stop the other process, or run `Scripts/dev-local.sh stop` for leftovers from an earlier start. |
| "You are not authorized to access this resource" | The signed-in user lacks that module's role. Add it under Admin → Users. |
| "not provisioned by admin" | Add the person under Admin → Users first (the first sign-in is the only automatic one). |
| Want a clean slate | `Scripts/dev-local.sh reset`, then `start`. |
