#!/usr/bin/env bash
# Runs the whole app on this machine with no Google account: SQL Server (Docker), Azurite, a LOCAL TEST
# identity provider that stands in for Google sign-in, the Functions API, and the Blazor client.
# Linux / macOS / WSL. See docs/LOCAL-TESTING.md.
#
#   Scripts/dev-local.sh start    start everything, then print the URL
#   Scripts/dev-local.sh stop     stop what start launched (the SQL container is left running; use "reset" to remove it)
#   Scripts/dev-local.sh status   show what is up
#   Scripts/dev-local.sh reset    stop, remove the SQL container and local data (wipes the dev database)
#
# Needs: dotnet SDK (10), node + npm, Docker. Azurite and Azure Functions Core Tools are installed under .local/tools
# the first time if they are not already on PATH.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
STATE="$ROOT/.local"
TOOLS="$STATE/tools"
# Deliberately NOT the names the regular setup uses (my-workspace-mssql / 14333 / MyWorkspace_Dev), so a test run can
# never put fake people into, or reset, a database someone is using to set the product up for real.
SQL_NAME="${LOCAL_SQL_CONTAINER:-my-workspace-localtest-mssql}"
SQL_PORT="${LOCAL_SQL_PORT:-14334}"
SQL_PASSWORD="${LOCAL_SQL_PASSWORD:-DevSql!Passw0rd2026}"
DB_NAME="${LOCAL_DB_NAME:-MyWorkspace_LocalTest}"
CONNECTION="Server=localhost,$SQL_PORT;Database=$DB_NAME;User Id=sa;Password=$SQL_PASSWORD;TrustServerCertificate=True;MultipleActiveResultSets=true"
IDP_PORT=7099
API_PORT=7074
CLIENT_PORT=7047
EMAIL_DOMAIN="${LOCAL_EMAIL_DOMAIN:-example.com}"
CLIENT_ID="local-test-client"
mkdir -p "$STATE/pids" "$STATE/logs"

say() { printf '\n==> %s\n' "$*"; }
die() { printf 'ERROR: %s\n' "$*" >&2; exit 1; }

up() { curl -s -o /dev/null --max-time 3 "$1"; }

wait_for() { # name url seconds
  local i
  for ((i = 0; i < $3; i++)); do up "$2" && return 0; sleep 1; done
  die "$1 did not come up in $3 s. See $STATE/logs/"
}

pid_running() { [[ -f "$STATE/pids/$1" ]] && kill -0 "$(cat "$STATE/pids/$1")" 2>/dev/null; }

launch() { # name -- command...
  local name="$1"; shift
  if pid_running "$name"; then echo "$name already running"; return; fi
  ( cd "$LAUNCH_DIR" && nohup "$@" > "$STATE/logs/$name.log" 2>&1 & echo $! > "$STATE/pids/$name" )
}

tool() { # name -> path of a CLI (PATH first, then .local/tools)
  if command -v "$1" >/dev/null 2>&1; then command -v "$1"; return; fi
  if [[ -x "$TOOLS/node_modules/.bin/$1" ]]; then echo "$TOOLS/node_modules/.bin/$1"; return; fi
  say "Installing $1 under .local/tools (first run only)" >&2
  mkdir -p "$TOOLS"
  ( cd "$TOOLS" && { [[ -f package.json ]] || npm init -y >/dev/null; } && npm install --no-audit --no-fund azurite azure-functions-core-tools@4 --unsafe-perm true >/dev/null )
  [[ -x "$TOOLS/node_modules/.bin/$1" ]] || die "could not install $1"
  echo "$TOOLS/node_modules/.bin/$1"
}

start_sql() {
  command -v docker >/dev/null || die "Docker is required for SQL Server (or point LOCAL_SQL_* at your own server and skip this step)."
  docker info >/dev/null 2>&1 || die "The Docker daemon is not running."
  if ! docker ps --format '{{.Names}}' | grep -qx "$SQL_NAME"; then
    if docker ps -a --format '{{.Names}}' | grep -qx "$SQL_NAME"; then
      docker start "$SQL_NAME" >/dev/null
    else
      say "Creating SQL Server container $SQL_NAME (the first start can take a few minutes)"
      docker run -d --name "$SQL_NAME" -e ACCEPT_EULA=Y -e "MSSQL_SA_PASSWORD=$SQL_PASSWORD" -e MSSQL_PID=Developer \
        -p "$SQL_PORT:1433" mcr.microsoft.com/mssql/server:2022-latest >/dev/null
    fi
  fi
  say "Waiting for SQL Server"
  local i
  for ((i = 0; i < 240; i++)); do
    docker logs "$SQL_NAME" 2>&1 | grep -q "ready for client connections" && return 0
    sleep 2
  done
  die "SQL Server did not become ready."
}

write_settings() {
  # Only creates the file when it is missing; an existing one is left alone (the script overrides what it needs via env vars).
  local f="$ROOT/My.AzureFunction/local.settings.json"
  [[ -f "$f" ]] && return
  cat > "$f" <<JSON
{
  "IsEncrypted": false,
  "Values": {
    "AzureWebJobsStorage": "UseDevelopmentStorage=true",
    "FUNCTIONS_WORKER_RUNTIME": "dotnet-isolated",
    "Google__ClientId": "$CLIENT_ID",
    "Google__ClientSecret": "local-test-not-used",
    "Google__TokenEncryptionKey": "$(head -c 32 /dev/urandom | base64)",
    "Auth__AllowedEmailDomains": "$EMAIL_DOMAIN"
  },
  "ConnectionStrings": {
    "DefaultConnection": "$CONNECTION"
  },
  "Host": { "CORS": "*", "CORSCredentials": false }
}
JSON
  say "Wrote My.AzureFunction/local.settings.json (git-ignored)"
}

do_start() {
  command -v dotnet >/dev/null || die "The .NET SDK is required."
  command -v node >/dev/null || die "node and npm are required."
  start_sql
  write_settings
  # Always use the local-test database, even if a local.settings.json from a regular setup exists: environment
  # variables win over that file for both the migration tool and the API.
  export DefaultConnection="$CONNECTION" ConnectionStrings__DefaultConnection="$CONNECTION"

  say "Applying database migrations"
  ( cd "$ROOT" && dotnet ef database update --project My.DAL --startup-project My.AzureFunction >/dev/null ) \
    || die "dotnet ef failed. Install it with: dotnet tool install --global dotnet-ef"

  say "Starting Azurite"
  LAUNCH_DIR="$STATE" launch azurite "$(tool azurite)" --silent --location "$STATE/azurite"

  say "Starting the local test identity provider (port $IDP_PORT)"
  LAUNCH_DIR="$ROOT/My.DevIdp" launch idp dotnet run --no-launch-profile --urls "http://localhost:$IDP_PORT" \
    --DevIdp:ClientId="$CLIENT_ID" --DevIdp:EmailDomain="$EMAIL_DOMAIN"
  wait_for "the identity provider" "http://localhost:$IDP_PORT/.well-known/openid-configuration" 120

  say "Starting the Functions API (port $API_PORT)"
  export Google__ClientId="$CLIENT_ID" Google__OidcAuthority="http://localhost:$IDP_PORT" AZURE_FUNCTIONS_ENVIRONMENT=Development
  [[ -n "${Auth__AllowedEmailDomains:-}" ]] || export Auth__AllowedEmailDomains="$EMAIL_DOMAIN"
  # Opt in to creating Dev Admin / Dev Manager / Dev User with roles (docs/LOCAL-TESTING.md). LOCAL_SEED=0 skips it.
  if [[ "${LOCAL_SEED:-1}" == "0" ]]; then export LocalSeed__Enabled=false; else export LocalSeed__Enabled=true; fi
  LAUNCH_DIR="$ROOT/My.AzureFunction" launch api "$(tool func)" start --port "$API_PORT"
  # Any HTTP answer (even 401/404) means the host is listening.
  for ((i = 0; i < 120; i++)); do
    code="$(curl -s -o /dev/null -w '%{http_code}' --max-time 3 "http://localhost:$API_PORT/api/users/provision" || true)"
    [[ "$code" != "000" ]] && break; sleep 2
  done
  [[ "${code:-000}" != "000" ]] || die "the API did not come up. See $STATE/logs/api.log"

  say "Starting the client (port $CLIENT_PORT)"
  # The client reads wwwroot/appsettings.Local.json when served from localhost (API on localhost, sign-in against
  # the test provider). The file is generated here and git-ignored, so it is never committed or published.
  cat > "$ROOT/My.Client/wwwroot/appsettings.Local.json" <<JSON
{
  "ApiBaseUrl": "http://localhost:$API_PORT/api/",
  "Authentication": { "Google": { "ClientId": "$CLIENT_ID", "Authority": "http://localhost:$IDP_PORT" } }
}
JSON
  LAUNCH_DIR="$ROOT/My.Client" launch client dotnet run --no-launch-profile --urls "http://localhost:$CLIENT_PORT"
  wait_for "the client" "http://localhost:$CLIENT_PORT/" 240

  cat <<MSG

Ready.
  App:       http://localhost:$CLIENT_PORT
  Sign in:   pick Dev Admin, Dev Manager or Dev User on the local test sign-in page. They are created
             with their roles on API start (Dev Admin has every module, CRM included). Skip with LOCAL_SEED=0.
  Logs:      $STATE/logs/
  Stop:      Scripts/dev-local.sh stop
MSG
}

do_stop() {
  local n
  for n in client api idp azurite; do
    if pid_running "$n"; then
      # The launched command may have children (dotnet run, func host): stop the whole group.
      pkill -P "$(cat "$STATE/pids/$n")" 2>/dev/null || true
      kill "$(cat "$STATE/pids/$n")" 2>/dev/null || true
      echo "stopped $n"
    fi
    rm -f "$STATE/pids/$n"
  done
}

do_status() {
  local n; for n in azurite idp api client; do pid_running "$n" && echo "$n: running" || echo "$n: stopped"; done
  docker ps --format '{{.Names}}' 2>/dev/null | grep -qx "$SQL_NAME" && echo "sql: running" || echo "sql: stopped"
}

do_reset() {
  do_stop
  docker rm -f "$SQL_NAME" >/dev/null 2>&1 || true
  rm -rf "$STATE/azurite"
  echo "Removed the SQL container and Azurite data."
}

case "${1:-}" in
  start) do_start ;;
  stop) do_stop ;;
  status) do_status ;;
  reset) do_reset ;;
  *) sed -n '2,13p' "${BASH_SOURCE[0]}"; exit 2 ;;
esac
