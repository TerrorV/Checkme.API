#!/usr/bin/env bash
# Local stack on the Engineering node (CM-051, PLAN.md D9): Checkme.API, InventoryService and the built
# Check-me client on one origin, served by Checkme.Gateway. Runbook: docs/local-stack.md.
#
#   scripts/stack.sh build              publish all three (self-contained) into $CHECKME_STACK_DIR/app.next
#   scripts/stack.sh start              start the stack (takes app.next into use first, if there is one)
#   scripts/stack.sh stop               stop it
#   scripts/stack.sh restart            stop, then start
#   scripts/stack.sh up                 build, then restart
#   scripts/stack.sh status             processes, health, build info
#   scripts/stack.sh backup             online copy of both databases into backups/<UTC time>/
#   scripts/stack.sh restore DIR        stop, replace the databases from a backup folder, start
#   scripts/stack.sh smoke [BASE_URL]   Check-me's Playwright e2e test (CM-037) against the running stack
#
# The client is built for the brand CHECKME_BRAND (a folder brand/<name>/ in Check-me; default domako).
# Stack folder: $CHECKME_STACK_DIR (default ~/checkme-stack). Settings: $CHECKME_STACK_DIR/config/stack.env,
# created from deploy/local/stack.env.sample. Nothing here talks to production.
set -euo pipefail

repo="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
stack="${CHECKME_STACK_DIR:-$HOME/checkme-stack}"
config="$stack/config"
data="$stack/data"
run="$stack/run"
logs="$stack/logs"
backups="$stack/backups"
rid="linux-x64"
services=(checkme-api inventory gateway) # start order; stopped in reverse

die() { echo "stack: $*" >&2; exit 1; }
say() { echo "==> $*"; }

load_config() {
  mkdir -p "$config" "$data" "$run" "$logs" "$backups"
  chmod 700 "$config" "$data" "$backups"
  if [[ ! -f "$config/stack.env" ]]; then
    cp "$repo/deploy/local/stack.env.sample" "$config/stack.env"
    say "created $config/stack.env from deploy/local/stack.env.sample"
  fi
  if [[ ! -f "$config/secrets.env" ]]; then
    (umask 077 && printf 'INVENTORY_API_KEY=%s\n' "$(python3 -c 'import secrets;print(secrets.token_hex(24))')" >"$config/secrets.env")
    say "generated the InventoryService API key in $config/secrets.env"
  fi
  # Values already in the environment win over the file.
  local name value line
  while IFS= read -r line || [[ -n "$line" ]]; do
    [[ "$line" =~ ^[[:space:]]*([A-Z_][A-Z0-9_]*)=(.*)$ ]] || continue
    name="${BASH_REMATCH[1]}"
    value="${BASH_REMATCH[2]%%[[:space:]]#*}"
    [[ -n "${!name+set}" ]] || printf -v "$name" '%s' "$value"
  done < <(cat "$config/stack.env" "$config/secrets.env")
  STACK_BIND="${STACK_BIND:-0.0.0.0}"
  STACK_PORT="${STACK_PORT:-8480}"
  CHECKME_PORT="${CHECKME_PORT:-5480}"
  INVENTORY_PORT="${INVENTORY_PORT:-5481}"
  CHECKME_RATE_LIMIT="${CHECKME_RATE_LIMIT:-300}"
  CHECKME_RATE_WINDOW="${CHECKME_RATE_WINDOW:-00:01:00}"
  CHECKME_MAX_CHANGES="${CHECKME_MAX_CHANGES:-1000}"
  BACKUP_KEEP="${BACKUP_KEEP:-14}"
  CHECKME_BRAND="${CHECKME_BRAND:-domako}"
  CHECKME_API_DIR="${CHECKME_API_DIR:-$repo}"
  CHECKME_API_REF="${CHECKME_API_REF:-HEAD}"
  CHECKME_CLIENT_DIR="${CHECKME_CLIENT_DIR:-$(dirname "$repo")/Check-me}"
  CHECKME_CLIENT_REF="${CHECKME_CLIENT_REF:-HEAD}"
  INVENTORY_DIR="${INVENTORY_DIR:-$(dirname "$repo")/InventoryService}"
  INVENTORY_REF="${INVENTORY_REF:-HEAD}"
  [[ -n "${INVENTORY_API_KEY:-}" ]] || die "INVENTORY_API_KEY is empty in $config/secrets.env"
}

pid_of() { # service -> pid if running
  local file="$run/$1.pid" pid
  [[ -f "$file" ]] || return 1
  pid="$(<"$file")"
  if [[ -n "$pid" ]] && kill -0 "$pid" 2>/dev/null; then
    echo "$pid"
    return 0
  fi
  rm -f "$file"
  return 1
}

running_any() {
  local s
  for s in "${services[@]}"; do pid_of "$s" >/dev/null && return 0; done
  return 1
}

port_free() { # host port
  python3 - "$1" "$2" <<'EOF'
import socket, sys
s = socket.socket()
try:
    s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
    s.bind((sys.argv[1], int(sys.argv[2])))
except OSError:
    sys.exit(1)
finally:
    s.close()
EOF
}

http_code() { curl -s -o /dev/null -m 5 -w '%{http_code}' "$1" 2>/dev/null || true; }

wait_until() { # description url expected-code-regex service
  local code
  for _ in $(seq 1 120); do
    code="$(http_code "$2")"
    if [[ "$code" =~ ^($3)$ ]]; then
      return 0
    fi
    if ! pid_of "$4" >/dev/null; then
      tail -n 40 "$logs/$4.log" >&2 || true
      die "$1 exited before answering on $2 (log: $logs/$4.log)"
    fi
    sleep 0.5
  done
  tail -n 40 "$logs/$4.log" >&2 || true
  die "$1 did not answer $3 on $2 within 60 s (last: $code)"
}

build_info() { # key; its value in the running build's BUILD_INFO, empty when that build has none
  [[ -f "$stack/app/BUILD_INFO" ]] || return 0
  sed -n "s/^$1=//p" "$stack/app/BUILD_INFO"
}

# ---- build ----

check_brand() { # client-dir name revision; a brand is a folder brand/<name>/ of the client (CM-070)
  local file name names=() known=0
  for file in "$1"/brand/*/brand.json; do
    [[ -f "$file" ]] || continue
    name="$(basename "$(dirname "$file")")"
    names+=("$name")
    [[ "$name" == "$2" ]] && known=1
  done
  [[ $known == 1 ]] \
    || die "unknown brand CHECKME_BRAND=$2: the client at $3 has no folder brand/$2 (brands: ${names[*]:-none})"
}

export_source() { # git-dir ref dest; prints the commit. Ref WORKTREE: the working tree (tracked + untracked, not ignored)
  mkdir -p "$3"
  if [[ "$2" == WORKTREE ]]; then
    (cd "$1" && git ls-files -z --cached --others --exclude-standard | tar --null -T - -cf -) | tar -xf - -C "$3"
    echo "$(git -C "$1" rev-parse HEAD)+worktree"
    return
  fi
  git -C "$1" rev-parse --verify --quiet "$2^{commit}" >/dev/null || die "$1 has no revision $2"
  git -C "$1" archive "$2" | tar -xf - -C "$3"
  git -C "$1" rev-parse "$2^{commit}"
}

publish() { # project.csproj out
  dotnet publish "$1" -c Release -r "$rid" --self-contained true -o "$2" --nologo -v quiet -p:UseAppHost=true
}

cmd_build() {
  load_config
  # Built inside $build and moved to app.next when complete, so the next start never takes a failed build into use.
  local build="$stack/build" next="$stack/build/app" api_sha client_sha inv_sha product_name
  rm -rf "$build"
  mkdir -p "$next"

  say "export sources"
  api_sha="$(export_source "$CHECKME_API_DIR" "$CHECKME_API_REF" "$build/checkme-api")"
  client_sha="$(export_source "$CHECKME_CLIENT_DIR" "$CHECKME_CLIENT_REF" "$build/client")"
  check_brand "$build/client" "$CHECKME_BRAND" "$client_sha"
  inv_sha="$(export_source "$INVENTORY_DIR" "$INVENTORY_REF" "$build/inventory")"

  say "publish Checkme.API ($api_sha)"
  publish "$build/checkme-api/Checkme.API/Checkme.API.csproj" "$next/checkme-api"
  say "publish Checkme.Gateway"
  publish "$build/checkme-api/Checkme.Gateway/Checkme.Gateway.csproj" "$next/gateway"
  say "publish InventoryService ($inv_sha)"
  publish "$build/inventory/InventoryService/InventoryService.csproj" "$next/inventory"

  say "build client ($client_sha), brand $CHECKME_BRAND"
  (
    cd "$build/client"
    npm ci --no-audit --no-fund --loglevel=error
    # Empty VITE_API_BASE: the client calls its own origin (overrides .env.production's production URL).
    BRAND="$CHECKME_BRAND" VITE_API_BASE='' \
      node node_modules/vite/bin/vite.js build --outDir "$next/client" --emptyOutDir --logLevel warn
    node scripts/check-brand.mjs "$next/client" "$CHECKME_BRAND"
  )
  [[ -f "$next/client/index.html" ]] || die "the client build produced no index.html"
  if grep -rqs 'azurewebsites' "$next/client"; then
    die "the client build still points at the production API"
  fi

  product_name="$(node -p 'JSON.parse(fs.readFileSync(process.argv[1], "utf8")).name' "$build/client/brand/$CHECKME_BRAND/brand.json")"
  cat >"$next/BUILD_INFO" <<EOF
built=$(date -u +%Y-%m-%dT%H:%M:%SZ)
checkme_api=$api_sha ($CHECKME_API_DIR @ $CHECKME_API_REF)
client=$client_sha ($CHECKME_CLIENT_DIR @ $CHECKME_CLIENT_REF)
inventory=$inv_sha ($INVENTORY_DIR @ $INVENTORY_REF)
brand=$CHECKME_BRAND
product_name=$product_name
EOF
  rm -rf "$stack/app.next"
  mv "$next" "$stack/app.next"
  rm -rf "$build"
  say "built into $stack/app.next (taken into use by the next start)"
  cat "$stack/app.next/BUILD_INFO"
}

# ---- start / stop ----

launch() { # service workdir command [args...]; environment comes from the caller
  local service="$1" dir="$2"
  shift 2
  : >"$logs/$service.log"
  # setsid -f: the process outlives this shell and the terminal; it writes its own pid file.
  (cd "$dir" && setsid -f bash -c 'echo $$ >"$0"; exec "$@"' "$run/$service.pid" "$@" \
    </dev/null >>"$logs/$service.log" 2>&1)
  for _ in $(seq 1 20); do
    [[ -s "$run/$service.pid" ]] && return 0
    sleep 0.1
  done
  die "$service did not start (log: $logs/$service.log)"
}

cmd_start() {
  load_config
  if running_any; then
    die "already running (scripts/stack.sh status); use restart"
  fi
  if [[ -d "$stack/app.next" ]]; then
    rm -rf "$stack/app.prev"
    [[ -d "$stack/app" ]] && mv "$stack/app" "$stack/app.prev"
    mv "$stack/app.next" "$stack/app"
    say "took the new build into use (previous one kept in app.prev)"
  fi
  local app="$stack/app"
  [[ -x "$app/checkme-api/Checkme.API" ]] || die "nothing built yet: run scripts/stack.sh build"

  # The services go by the name of the brand that was built. Empty (a build from before CM-075): their own defaults.
  local product_name
  product_name="$(build_info product_name)"

  port_free 127.0.0.1 "$CHECKME_PORT" || die "port $CHECKME_PORT (CHECKME_PORT) is in use"
  port_free 127.0.0.1 "$INVENTORY_PORT" || die "port $INVENTORY_PORT (INVENTORY_PORT) is in use"
  port_free "$STACK_BIND" "$STACK_PORT" || die "port $STACK_PORT (STACK_PORT) is in use"

  say "start checkme-api on 127.0.0.1:$CHECKME_PORT"
  ASPNETCORE_ENVIRONMENT=Production \
  ASPNETCORE_URLS="http://127.0.0.1:$CHECKME_PORT" \
  Branding__ProductName="${CHECKME_PRODUCT_NAME:-$product_name}" \
  ConnectionStrings__Checkme="Data Source=$data/checkme.db" \
  ForwardedHeaders__Enabled=true \
  RateLimiting__PermitLimit="$CHECKME_RATE_LIMIT" \
  RateLimiting__Window="$CHECKME_RATE_WINDOW" \
  ChangeLog__MaxChangesPerList="$CHECKME_MAX_CHANGES" \
    launch checkme-api "$app/checkme-api" "$app/checkme-api/Checkme.API"
  wait_until checkme-api "http://127.0.0.1:$CHECKME_PORT/health" 200 checkme-api

  say "start inventory on 127.0.0.1:$INVENTORY_PORT"
  ASPNETCORE_ENVIRONMENT=Production \
  ASPNETCORE_URLS="http://127.0.0.1:$INVENTORY_PORT" \
  Branding__ProductName="${INVENTORY_PRODUCT_NAME:-$product_name}" \
  ConnectionStrings__Inventory="Data Source=$data/inventory.db" \
  Access__ApiKey="$INVENTORY_API_KEY" \
    launch inventory "$app/inventory" "$app/inventory/InventoryService"
  # No health endpoint yet: any answer (401 without the key) means it is up.
  wait_until inventory "http://127.0.0.1:$INVENTORY_PORT/api/Items" '[1-5][0-9][0-9]' inventory

  say "start gateway on $STACK_BIND:$STACK_PORT"
  ASPNETCORE_ENVIRONMENT=Production \
  ASPNETCORE_URLS="http://$STACK_BIND:$STACK_PORT" \
  Gateway__ClientRoot="$app/client" \
  ReverseProxy__Clusters__checkme__Destinations__local__Address="http://127.0.0.1:$CHECKME_PORT/" \
  ReverseProxy__Clusters__inventory__Destinations__local__Address="http://127.0.0.1:$INVENTORY_PORT/" \
    launch gateway "$app/gateway" "$app/gateway/Checkme.Gateway"
  local local_url="http://127.0.0.1:$STACK_PORT"
  wait_until gateway "$local_url/gateway/health" 200 gateway
  wait_until gateway "$local_url/health" 200 gateway

  say "up: http://$(hostname_for_urls):$STACK_PORT (client, /api/v2, /inventory)"
}

hostname_for_urls() {
  if getent hosts openclaw-engineering >/dev/null 2>&1; then echo openclaw-engineering; else hostname; fi
}

cmd_stop() {
  load_config
  local i s pid stopped=0
  for ((i = ${#services[@]} - 1; i >= 0; i--)); do
    s="${services[$i]}"
    pid="$(pid_of "$s")" || continue
    kill -TERM "$pid" 2>/dev/null || true
    for _ in $(seq 1 30); do
      kill -0 "$pid" 2>/dev/null || break
      sleep 0.5
    done
    if kill -0 "$pid" 2>/dev/null; then
      echo "stack: $s did not stop within 15 s; killing it" >&2
      kill -KILL "$pid" 2>/dev/null || true
    fi
    rm -f "$run/$s.pid"
    say "stopped $s"
    stopped=1
  done
  [[ $stopped == 1 ]] || say "not running"
}

cmd_status() {
  load_config
  local s pid rc=0
  for s in "${services[@]}"; do
    if pid="$(pid_of "$s")"; then
      echo "$s: running (pid $pid)"
    else
      echo "$s: stopped"
      rc=3
    fi
  done
  local url="http://127.0.0.1:$STACK_PORT"
  echo "gateway $url/gateway/health: $(http_code "$url/gateway/health")"
  echo "checkme $url/health: $(http_code "$url/health")"
  echo "inventory $url/inventory/api/Items (no key, expect 401): $(http_code "$url/inventory/api/Items")"
  echo "origin: http://$(hostname_for_urls):$STACK_PORT  data: $data  logs: $logs"
  echo "inventory API key: $config/secrets.env (INVENTORY_API_KEY)"
  [[ -f "$stack/app/BUILD_INFO" ]] && sed 's/^/build: /' "$stack/app/BUILD_INFO"
  [[ -d "$stack/app.next" ]] && echo "a newer build waits in app.next (taken into use by the next start)"
  return $rc
}

# ---- backup / restore ----

databases=(checkme inventory)

cmd_backup() {
  load_config
  local dest db found=0
  dest="$backups/$(date -u +%Y%m%dT%H%M%SZ)"
  for db in "${databases[@]}"; do
    [[ -f "$data/$db.db" ]] || { echo "stack: no $data/$db.db yet; skipped" >&2; continue; }
    python3 "$repo/scripts/sqlite-backup.py" backup "$data/$db.db" "$dest/$db.db"
    found=1
  done
  [[ $found == 1 ]] || die "nothing to back up in $data"
  chmod 700 "$dest"
  say "backup in $dest"
  # Keep the newest BACKUP_KEEP folders.
  local old
  while IFS= read -r old; do
    rm -rf -- "$old"
    say "deleted old backup $old"
  done < <(find "$backups" -mindepth 1 -maxdepth 1 -type d -name '20*Z' | sort -r | tail -n +"$((BACKUP_KEEP + 1))")
}

cmd_restore() {
  load_config
  local from="${1:-}" db was_running=0 aside
  [[ -n "$from" && -d "$from" ]] || die "usage: scripts/stack.sh restore <backup folder, e.g. $backups/20261214T120000Z>"
  from="$(cd "$from" && pwd)"
  for db in "${databases[@]}"; do
    [[ -f "$from/$db.db" ]] || die "$from/$db.db is missing"
    python3 "$repo/scripts/sqlite-backup.py" check "$from/$db.db" || die "$from/$db.db failed its check; nothing changed"
  done
  if running_any; then
    was_running=1
    cmd_stop
  fi
  aside="$data/pre-restore-$(date -u +%Y%m%dT%H%M%SZ)"
  mkdir -p "$aside"
  for db in "${databases[@]}"; do
    # The -wal and -shm files belong to the old database: move them with it, or SQLite would replay them.
    for f in "$data/$db.db" "$data/$db.db-wal" "$data/$db.db-shm"; do
      [[ -e "$f" ]] && mv -- "$f" "$aside/"
    done
    cp -- "$from/$db.db" "$data/$db.db.restoring"
    chmod 600 "$data/$db.db.restoring"
    mv -- "$data/$db.db.restoring" "$data/$db.db"
  done
  say "restored from $from; the replaced databases are in $aside"
  if [[ $was_running == 1 ]]; then
    cmd_start
  fi
}

# ---- smoke ----

check_routes() { # origin
  [[ "$(http_code "$1/gateway/health")" == 200 ]] || die "$1/gateway/health does not answer 200"
  [[ "$(http_code "$1/health")" == 200 ]] || die "$1/health (Checkme.API) does not answer 200"
  [[ "$(http_code "$1/inventory/api/Items")" == 401 ]] || die "$1/inventory/api/Items without a key is not 401"
  local code
  code="$(curl -s -o /dev/null -m 5 -w '%{http_code}' -H "X-Api-Key: $INVENTORY_API_KEY" "$1/inventory/api/Items")"
  [[ "$code" == 200 ]] || die "$1/inventory/api/Items with the key answered $code"
  echo "health and inventory routes on $1: OK"
}

cmd_smoke() {
  load_config
  # The browser runs on this node and uses loopback: the camera and the service worker, which the tests need,
  # work on plain HTTP only there. The network origin gets the route checks.
  local base="${1:-http://127.0.0.1:$STACK_PORT}" client brand
  client="$(cd "$CHECKME_CLIENT_DIR" && pwd)"
  [[ -d "$client/node_modules/@playwright/test" ]] || die "$client has no node_modules: run npm ci there first"

  # The tests expect the name and features of the brand that was built, whatever stack.env says by now.
  brand="$(build_info brand)"
  brand="${brand:-default}" # a build from before CM-075
  say "smoke against $base, brand $brand"
  [[ -n "${1:-}" ]] || check_routes "http://$(hostname_for_urls):$STACK_PORT"
  check_routes "$base"

  # The test is read from the Check-me checkout (its working tree) and run with its installed Playwright.
  BRAND="$brand" CHECKME_E2E_BASE_URL="$base" CHECKME_E2E_OUTPUT_DIR="$stack/smoke-results" \
    node "$client/node_modules/@playwright/test/cli.js" test --config "$client/playwright.config.ts"
  say "smoke: OK"
}

case "${1:-}" in
  build) cmd_build ;;
  start) cmd_start ;;
  stop) cmd_stop ;;
  restart) cmd_stop; cmd_start ;;
  up) cmd_build; cmd_stop; cmd_start ;;
  status) cmd_status ;;
  backup) cmd_backup ;;
  restore) shift; cmd_restore "$@" ;;
  smoke) shift; cmd_smoke "$@" ;;
  *) sed -n '2,17p' "$0" >&2; exit 2 ;;
esac
