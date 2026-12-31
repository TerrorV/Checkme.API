#!/usr/bin/env bash
# Local stack on the Engineering node (CM-051, PLAN.md D9): Checkme.API, InventoryService and the built
# Check-me client on one origin, served by Checkme.Gateway, plus RecognitionService, which only
# InventoryService can reach (PLAN.md D19). Runbook: docs/local-stack.md.
#
#   scripts/stack.sh build              publish everything (self-contained) into $CHECKME_STACK_DIR/app.next
#   scripts/stack.sh start              start the stack (takes app.next into use first, if there is one)
#   scripts/stack.sh stop               stop it
#   scripts/stack.sh restart            stop, then start
#   scripts/stack.sh up                 build, then restart
#   scripts/stack.sh status             processes, health, build info
#   scripts/stack.sh backup             online copy of databases and pictures into backups/<UTC time>/, key ring into backups-keyring/
#   scripts/stack.sh restore DIR        stop, replace databases, pictures and key ring from a backup, start
#   scripts/stack.sh smoke [BASE_URL]   Check-me's Playwright e2e test (CM-037) against the running stack
#   scripts/stack.sh first-household OWNER NAME [LIST]
#                                       accounts on: give the inventory from before accounts, and a list, to a household
#   scripts/stack.sh plans [set HOUSEHOLD PLAN]
#                                       accounts on: list the households and their plans, or give one a plan
#
# Accounts with test sign-in (docs/accounts-v1.md) are on with CHECKME_ACCOUNTS=test, off without. With them,
# RECOGNITION_INCLUDED=on lets households recognise photos with the key in config/included.key.
# PRODUCT_LOOKUP=on, with or without accounts, asks Open Food Facts what an unknown barcode is.
# The client is built for the brand CHECKME_BRAND (a folder brand/<name>/ in Check-me; default home).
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
keyring_backups="$stack/backups-keyring" # not in $backups: whoever has database and key ring has the engine keys
recognition_data="$data/recognition"
keyring="$data/recognition-keys" # RecognitionService refuses a key ring in or below its database's folder
parties="$data/parties" # with accounts on, the inventory of each household (InventoryService's Parties:Folder)
included_key="$config/included.key" # not in secrets.env: only RecognitionService gets it. In no backup, like all of config/
pictures="$data/checkme-pictures" # Checkme.API keeps the pictures of items beside checkme.db, under its name
rid="linux-x64"
services=(checkme-api recognition inventory gateway) # start order; stopped in reverse

die() { echo "stack: $*" >&2; exit 1; }
say() { echo "==> $*"; }

ensure_secret() { # name description; adds a generated value to secrets.env unless the file has a line for it
  local file="$config/secrets.env"
  [[ -f "$file" ]] && grep -qE "^[[:space:]]*$1=" "$file" && return 0
  # A last line without a line end must not swallow the new one.
  [[ ! -s "$file" || -z "$(tail -c 1 "$file")" ]] || echo >>"$file"
  (umask 077 && printf '%s=%s\n' "$1" "$(python3 -c 'import secrets;print(secrets.token_hex(24))')" >>"$file")
  say "generated $2 ($1) in $file"
}

load_config() {
  mkdir -p "$config" "$data" "$run" "$logs" "$backups" "$keyring_backups" "$recognition_data" "$keyring"
  chmod 700 "$config" "$data" "$backups" "$keyring_backups" "$recognition_data" "$keyring"
  if [[ ! -f "$config/stack.env" ]]; then
    cp "$repo/deploy/local/stack.env.sample" "$config/stack.env"
    say "created $config/stack.env from deploy/local/stack.env.sample"
  fi
  ensure_secret CHECKME_API_KEY "the gateway's key for Checkme.API"
  ensure_secret INVENTORY_API_KEY "the InventoryService API key"
  ensure_secret RECOGNITION_SERVICE_KEY "InventoryService's key for RecognitionService"
  ensure_secret RECOGNITION_ADMIN_KEY "the admin key of photo recognition"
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
  RECOGNITION_PORT="${RECOGNITION_PORT:-5482}"
  CHECKME_RATE_LIMIT="${CHECKME_RATE_LIMIT:-300}"
  CHECKME_RATE_WINDOW="${CHECKME_RATE_WINDOW:-00:01:00}"
  CHECKME_MAX_CHANGES="${CHECKME_MAX_CHANGES:-1000}"
  CHECKME_MAX_PICTURE_BYTES="${CHECKME_MAX_PICTURE_BYTES:-52428800}"
  BACKUP_KEEP="${BACKUP_KEEP:-14}"
  CHECKME_ACCOUNTS="${CHECKME_ACCOUNTS:-off}"
  [[ "$CHECKME_ACCOUNTS" == off || "$CHECKME_ACCOUNTS" == test ]] || die "CHECKME_ACCOUNTS must be off or test, not $CHECKME_ACCOUNTS"
  # This stack is for testing (owner 2026-12-28); the gateway's own default is free.
  CHECKME_DEFAULT_PLAN="${CHECKME_DEFAULT_PLAN:-unlimited}"
  [[ "$CHECKME_DEFAULT_PLAN" =~ ^(free|paid|unlimited)$ ]] || die "CHECKME_DEFAULT_PLAN must be free, paid or unlimited, not $CHECKME_DEFAULT_PLAN"
  RECOGNITION_INCLUDED="${RECOGNITION_INCLUDED:-off}"
  [[ "$RECOGNITION_INCLUDED" == off || "$RECOGNITION_INCLUDED" == on ]] || die "RECOGNITION_INCLUDED must be off or on, not $RECOGNITION_INCLUDED"
  RECOGNITION_INCLUDED_ENGINE="${RECOGNITION_INCLUDED_ENGINE:-claude}"
  # It becomes part of a variable's name.
  [[ "$RECOGNITION_INCLUDED_ENGINE" =~ ^[A-Za-z0-9_]+$ ]] || die "RECOGNITION_INCLUDED_ENGINE may have letters, digits and _ only"
  RECOGNITION_INCLUDED_MODEL="${RECOGNITION_INCLUDED_MODEL:-claude-haiku-5-5}"
  RECOGNITION_SHELF_MODEL="${RECOGNITION_SHELF_MODEL:-claude-sonnet-5-6}" # RecognitionService PLAN R14
  RECOGNITION_FREE_PHOTOS="${RECOGNITION_FREE_PHOTOS:-10}"
  RECOGNITION_PAID_PHOTOS="${RECOGNITION_PAID_PHOTOS:-100}"
  RECOGNITION_TOTAL_PHOTOS="${RECOGNITION_TOTAL_PHOTOS:-5000}"
  RECOGNITION_TOTAL_COST="${RECOGNITION_TOTAL_COST:-20}"
  PRODUCT_LOOKUP="${PRODUCT_LOOKUP:-off}"
  PRODUCT_LOOKUP_CONTACT="${PRODUCT_LOOKUP_CONTACT:-}"
  check_product_lookup
  CHECKME_PUBLIC_ORIGIN="${CHECKME_PUBLIC_ORIGIN:-http://$(hostname_for_urls):$STACK_PORT}"
  INVENTORY_POLL_INTERVAL="${INVENTORY_POLL_INTERVAL:-00:00:10}"
  CHECKME_BRAND="${CHECKME_BRAND:-home}"
  CHECKME_API_DIR="${CHECKME_API_DIR:-$repo}"
  CHECKME_API_REF="${CHECKME_API_REF:-HEAD}"
  CHECKME_CLIENT_DIR="${CHECKME_CLIENT_DIR:-$(dirname "$repo")/Check-me}"
  CHECKME_CLIENT_REF="${CHECKME_CLIENT_REF:-HEAD}"
  INVENTORY_DIR="${INVENTORY_DIR:-$(dirname "$repo")/InventoryService}"
  INVENTORY_REF="${INVENTORY_REF:-HEAD}"
  RECOGNITION_DIR="${RECOGNITION_DIR:-$(dirname "$repo")/RecognitionService}"
  RECOGNITION_REF="${RECOGNITION_REF:-HEAD}"
  for name in CHECKME_API_KEY INVENTORY_API_KEY RECOGNITION_SERVICE_KEY RECOGNITION_ADMIN_KEY; do
    [[ -n "${!name:-}" ]] || die "$name is empty in $config/secrets.env"
  done
}

check_product_lookup() { # InventoryService would not start with a contact that cannot be sent in a header
  local LC_ALL=C
  [[ "$PRODUCT_LOOKUP" == off || "$PRODUCT_LOOKUP" == on ]] || die "PRODUCT_LOOKUP must be off or on, not $PRODUCT_LOOKUP"
  [[ "$PRODUCT_LOOKUP_CONTACT" =~ ^[A-Za-z0-9@:/._+~%?=#-]*$ ]] \
    || die "PRODUCT_LOOKUP_CONTACT must be the address of a role mailbox or of a project page, without spaces or quotes"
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

http_code() { curl -s -o /dev/null -m 5 -w '%{http_code}' "$@" 2>/dev/null || true; }

has_accounts() { # origin; does the gateway there have accounts with test sign-in? Without accounts the answer is the app's page.
  curl -sf -m 5 "$1/accounts/v1/providers" 2>/dev/null \
    | python3 -c 'import json,sys; sys.exit([p["name"] for p in json.load(sys.stdin)] != ["test"])' 2>/dev/null
}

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
  local build="$stack/build" next="$stack/build/app" api_sha client_sha inv_sha rec_sha product_name
  if [[ "$CHECKME_BRAND" == domako ]]; then # its folder until D37
    say "CHECKME_BRAND=domako is now called home: building home"
    CHECKME_BRAND=home
  fi
  rm -rf "$build"
  mkdir -p "$next"

  say "export sources"
  api_sha="$(export_source "$CHECKME_API_DIR" "$CHECKME_API_REF" "$build/checkme-api")"
  client_sha="$(export_source "$CHECKME_CLIENT_DIR" "$CHECKME_CLIENT_REF" "$build/client")"
  check_brand "$build/client" "$CHECKME_BRAND" "$client_sha"
  inv_sha="$(export_source "$INVENTORY_DIR" "$INVENTORY_REF" "$build/inventory")"
  rec_sha="$(export_source "$RECOGNITION_DIR" "$RECOGNITION_REF" "$build/recognition")"

  say "publish Checkme.API ($api_sha)"
  publish "$build/checkme-api/Checkme.API/Checkme.API.csproj" "$next/checkme-api"
  say "publish Checkme.Gateway"
  publish "$build/checkme-api/Checkme.Gateway/Checkme.Gateway.csproj" "$next/gateway"
  say "publish InventoryService ($inv_sha)"
  publish "$build/inventory/InventoryService/InventoryService.csproj" "$next/inventory"
  say "publish RecognitionService ($rec_sha)"
  publish "$build/recognition/RecognitionService/RecognitionService.csproj" "$next/recognition"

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
recognition=$rec_sha ($RECOGNITION_DIR @ $RECOGNITION_REF)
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

export_accounts() { # origin accounts.db; the settings of a gateway with accounts, for whoever starts it from this shell
  export Accounts__Enabled=true Accounts__TestSignIn=true Accounts__AllowInsecureHttp=true Accounts__PublicOrigin="$1"
  export ConnectionStrings__Accounts="Data Source=$2" Accounts__DefaultPlan="$CHECKME_DEFAULT_PLAN"
  export Accounts__CheckmeApiKey="$CHECKME_API_KEY"
}

offers_included_key() { [[ "$RECOGNITION_INCLUDED" == on && "$CHECKME_ACCOUNTS" == test ]]; } # it is for households only

offered_models() { # engine settings-file; the engine's Models, one a line. The file may have comments, so jq cannot read it
  awk -v want="recognition:engines:$1:models:" '
    { text = text $0 "\n" }
    END {
      want = tolower(want)
      while (match(text, /"([^"\\]|\\.)*"|\/\/[^\n]*|\/\*([^*]|\*+[^*\/])*\*+\/|[][{},:]/)) {
        token = substr(text, RSTART, RLENGTH)
        text = substr(text, RSTART + RLENGTH)
        if (token ~ /^\//) continue
        if (token ~ /^"/) { value = substr(token, 2, length(token) - 2); continue }
        if (token == ":") key[depth] = tolower(value)
        else if (token ~ /[[{]/) key[++depth] = ""
        else if (value != "") {
          path = key[1]
          for (i = 2; i <= depth; i++) path = path ":" key[i]
          if (index(path, want) == 1) print value
        }
        if (token ~ /[]}]/) depth--
        value = ""
      }
    }' "$2"
}

check_included_key() { # before anything is stopped or started; says what is wrong with the file, never what is in it
  offers_included_key || return 0
  local app="$stack/app" engines="$config/recognition.json"
  [[ ! -d "$stack/app.next" ]] || app="$stack/app.next"
  # An older service would stop at settings it does not know.
  grep -qs IncludedOptions "$app/recognition/RecognitionService.dll" \
    || die "the build in $app is from before REC-010 and has no included key: run scripts/stack.sh up"
  grep -qs get_Shelf "$app/recognition/RecognitionService.dll" \
    || die "the build in $app is from before REC-011 and cannot find products on a shelf: run scripts/stack.sh up"
  [[ -f "$engines" ]] || engines="$app/recognition/samples/claude.json" # what the first start makes it from
  grep -qxF -- "$RECOGNITION_SHELF_MODEL" <<<"$(offered_models "$RECOGNITION_INCLUDED_ENGINE" "$engines")" \
    || die "RECOGNITION_SHELF_MODEL must be one of the Models of the engine $RECOGNITION_INCLUDED_ENGINE in $engines, not $RECOGNITION_SHELF_MODEL"
  [[ -f "$included_key" ]] || die "RECOGNITION_INCLUDED=on needs the API key in $included_key (docs/local-stack.md, The included key)"
  [[ "$(stat -Lc %a "$included_key")" == *00 ]] || die "others may read $included_key: run chmod 600 $included_key"
  [[ "$(<"$included_key")" =~ ^[^[:space:]]+$ ]] || die "$included_key must hold the API key on one line and nothing else"
}

export_included_key() { # the offer of RecognitionService's Recognition:Included, for whoever starts it from this shell
  local offer=Recognition__Included__ mode
  export "Recognition__Engines__${RECOGNITION_INCLUDED_ENGINE}__ApiKey=$(<"$included_key")"
  for mode in Item Receipt Cart; do
    export "${offer}Modes__${mode}__Engine=$RECOGNITION_INCLUDED_ENGINE" "${offer}Modes__${mode}__Model=$RECOGNITION_INCLUDED_MODEL"
  done
  export "${offer}Modes__Shelf__Engine=$RECOGNITION_INCLUDED_ENGINE" "${offer}Modes__Shelf__Model=$RECOGNITION_SHELF_MODEL"
  export "${offer}Enabled=true" "${offer}DefaultPlan=$CHECKME_DEFAULT_PLAN" "${offer}Plans__unlimited=unlimited"
  export "${offer}Plans__free=$RECOGNITION_FREE_PHOTOS" "${offer}Plans__paid=$RECOGNITION_PAID_PHOTOS"
  # What the gateway says of a further free household of the same owner (accounts-v1.md, "Limits").
  export "${offer}Plans__none=0"
  export "${offer}Total__Photos=$RECOGNITION_TOTAL_PHOTOS" "${offer}Total__Cost=$RECOGNITION_TOTAL_COST"
}

knows_staff() { # does the InventoryService in this build decide what staff may do? One from before INV-116 shows them the prices.
  grep -qs StaffMiddleware "$stack/app/inventory/InventoryService.dll"
}

launch_gateway() { # service bind port off|test [origin accounts.db [sign-in calls a minute]]
  (
    export ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://$2:$3" Gateway__ClientRoot="$stack/app/client"
    export ReverseProxy__Clusters__checkme__Destinations__local__Address="http://127.0.0.1:$CHECKME_PORT/"
    export ReverseProxy__Clusters__inventory__Destinations__local__Address="http://127.0.0.1:$INVENTORY_PORT/"
    if [[ "$4" == test ]]; then
      export_accounts "$5" "$6"
      # Without the key this gateway has no inventory: with accounts off InventoryService has the one inventory, not a household's.
      [[ "$CHECKME_ACCOUNTS" == off ]] || export Accounts__InventoryApiKey="$INVENTORY_API_KEY" Accounts__StaffInventory="$(knows_staff && echo true || echo false)"
      [[ -z "${7:-}" ]] || export Accounts__RateLimit__PermitLimit="$7"
    fi
    launch "$1" "$stack/app/gateway" "$stack/app/gateway/Checkme.Gateway"
  )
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
  [[ -x "$app/recognition/RecognitionService" ]] \
    || die "the build in $app is from before CM-086 and has no RecognitionService: run scripts/stack.sh up"

  check_included_key

  # The services go by the name of the brand that was built. Empty (a build from before CM-075): their own defaults.
  local product_name
  product_name="$(build_info product_name)"

  port_free 127.0.0.1 "$CHECKME_PORT" || die "port $CHECKME_PORT (CHECKME_PORT) is in use"
  port_free 127.0.0.1 "$INVENTORY_PORT" || die "port $INVENTORY_PORT (INVENTORY_PORT) is in use"
  port_free 127.0.0.1 "$RECOGNITION_PORT" || die "port $RECOGNITION_PORT (RECOGNITION_PORT) is in use"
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
  Pictures__MaxBytesPerList="$CHECKME_MAX_PICTURE_BYTES" \
  Access__ApiKey="$CHECKME_API_KEY" \
    launch checkme-api "$app/checkme-api" "$app/checkme-api/Checkme.API"
  wait_until checkme-api "http://127.0.0.1:$CHECKME_PORT/health" 200 checkme-api

  # The engines on offer, without a key: the sample for Claude until somebody edits the copy.
  if [[ ! -f "$config/recognition.json" ]]; then
    cp "$app/recognition/samples/claude.json" "$config/recognition.json"
    say "created $config/recognition.json (engines of photo recognition) from RecognitionService's samples/claude.json"
  fi
  cp "$config/recognition.json" "$app/recognition/appsettings.Production.json"
  say "start recognition on 127.0.0.1:$RECOGNITION_PORT"
  (
    export ASPNETCORE_ENVIRONMENT=Production ConnectionStrings__Recognition="Data Source=$recognition_data/recognition.db"
    export KeyRing__Folder="$keyring" Access__ServiceKeys__inventory="$RECOGNITION_SERVICE_KEY" Access__AdminKey="$RECOGNITION_ADMIN_KEY"
    # Each household has settings and keys of its own there, which InventoryService manages for its owners.
    [[ "$CHECKME_ACCOUNTS" == off ]] || export Access__PartyManagers__0=inventory
    ! offers_included_key || export_included_key
    # --urls and not ASPNETCORE_URLS: the "Urls" of a settings file would win over the variable.
    launch recognition "$app/recognition" "$app/recognition/RecognitionService" --urls "http://127.0.0.1:$RECOGNITION_PORT"
  )
  wait_until recognition "http://127.0.0.1:$RECOGNITION_PORT/health" 200 recognition
  if offers_included_key; then
    say "included key: on, from $included_key; for all households together at most $RECOGNITION_TOTAL_PHOTOS photos and a cost of $RECOGNITION_TOTAL_COST a month"
    ! recognition_get /v1/settings "X-Admin-Key: $RECOGNITION_ADMIN_KEY" | grep -q '"source":"settings"' \
      || echo "stack: an API key was entered with the admin key; for its engine that one is used and pays, not $included_key. To remove it: docs/local-stack.md, The included key" >&2
  elif [[ "$RECOGNITION_INCLUDED" == on ]]; then
    say "included key: not used, it is for households and accounts are off"
  fi

  say "start inventory on 127.0.0.1:$INVENTORY_PORT"
  (
    export ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://127.0.0.1:$INVENTORY_PORT"
    export Branding__ProductName="${INVENTORY_PRODUCT_NAME:-$product_name}" Access__ApiKey="$INVENTORY_API_KEY"
    export Recognition__ServiceUrl="http://127.0.0.1:$RECOGNITION_PORT" Recognition__ServiceKey="$RECOGNITION_SERVICE_KEY"
    export ProductLookup__Enabled="$([[ "$PRODUCT_LOOKUP" == on ]] && echo true || echo false)" ProductLookup__Contact="$PRODUCT_LOOKUP_CONTACT"
    if [[ "$CHECKME_ACCOUNTS" == test ]]; then
      # A database per household; inventory.db is not touched and is there again with accounts off.
      export Parties__Folder="$parties" Checkme__BaseUrl="http://127.0.0.1:$CHECKME_PORT/" Intake__PollInterval="$INVENTORY_POLL_INTERVAL"
    else
      export ConnectionStrings__Inventory="Data Source=$data/inventory.db"
    fi
    launch inventory "$app/inventory" "$app/inventory/InventoryService"
  )
  # No health endpoint yet: any answer (401 without the key) means it is up.
  wait_until inventory "http://127.0.0.1:$INVENTORY_PORT/api/Items" '[1-5][0-9][0-9]' inventory

  say "start gateway on $STACK_BIND:$STACK_PORT, accounts: $CHECKME_ACCOUNTS"
  [[ "$CHECKME_ACCOUNTS" == off ]] || knows_staff \
    || say "the InventoryService in $app is from before INV-116: staff of a business have no inventory"
  launch_gateway gateway "$STACK_BIND" "$STACK_PORT" "$CHECKME_ACCOUNTS" "$CHECKME_PUBLIC_ORIGIN" "$data/accounts.db"
  local local_url="http://127.0.0.1:$STACK_PORT"
  wait_until gateway "$local_url/gateway/health" 200 gateway
  wait_until gateway "$local_url/health" 200 gateway

  if [[ "$CHECKME_ACCOUNTS" == test ]]; then
    has_accounts "$local_url" || die "the build in $app has no accounts: run scripts/stack.sh up"
    say "up: $CHECKME_PUBLIC_ORIGIN (client, /api/v2, /accounts; anyone who can open it can sign in under any name)"
  else
    say "up: http://$(hostname_for_urls):$STACK_PORT (client, /api/v2, /inventory)"
  fi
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

recognition_get() { # path header...; empty when there is no answer
  local path="$1"
  shift
  # The headers go through a pipe, not the command line, which other users of the machine can read: they have keys.
  curl -sf -m 5 -H @<(printf '%s\n' "$@") "http://127.0.0.1:$RECOGNITION_PORT$path" 2>/dev/null || true
}

recognition_status() { # [household]; RecognitionService's own answer: {"ready":...,"modes":[...],"reason":...,"allowance":...}
  recognition_get /v1/status "X-Api-Key: $RECOGNITION_SERVICE_KEY" ${1:+"X-Party-Id: $1" "X-Party-Plan: $CHECKME_DEFAULT_PLAN"}
}

lookup_status() { # what the running InventoryService was started with; its environment has keys, so only this one line is looked for
  local pid running=on
  pid="$(pid_of inventory)" || { echo "$PRODUCT_LOOKUP in stack.env, inventory is stopped"; return; }
  grep -qszx 'ProductLookup__Enabled=true' "/proc/$pid/environ" || { [[ $? == 1 ]] && running=off || running=unknown; }
  echo "$running$([[ "$running" == "$PRODUCT_LOOKUP" ]] || echo ", but $PRODUCT_LOOKUP in stack.env: run scripts/stack.sh restart")"
}

nobody="00000000-0000-4000-8000-000000000000" # stands for a household that has just been made

cmd_status() {
  load_config
  local s pid rc=0 household=""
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
  if has_accounts "$url"; then
    household="$nobody"
    echo "accounts: on, test sign-in; the app works at one address only ($CHECKME_PUBLIC_ORIGIN unless stack.env was changed since the start)"
    echo "inventory http://127.0.0.1:$INVENTORY_PORT/api/Items (this machine only, no key, expect 401): $(http_code "http://127.0.0.1:$INVENTORY_PORT/api/Items")"
  else
    echo "accounts: off"
    echo "inventory $url/inventory/api/Items (no key, expect 401): $(http_code "$url/inventory/api/Items")"
  fi
  echo "recognition http://127.0.0.1:$RECOGNITION_PORT/health (this machine only): $(http_code "http://127.0.0.1:$RECOGNITION_PORT/health")"
  echo "photo recognition${household:+ of a new household}: $(recognition_status "$household")"
  echo "barcode lookup in Open Food Facts: $(lookup_status)"
  echo "origin: http://$(hostname_for_urls):$STACK_PORT  data: $data  logs: $logs"
  echo "inventory API key: $config/secrets.env (INVENTORY_API_KEY)"
  echo "admin key of photo recognition: $config/secrets.env (RECOGNITION_ADMIN_KEY)"
  [[ -f "$stack/app/BUILD_INFO" ]] && sed 's/^/build: /' "$stack/app/BUILD_INFO"
  [[ -d "$stack/app.next" ]] && echo "a newer build waits in app.next (taken into use by the next start)"
  return $rc
}

# ---- backup / restore ----

# accounts after checkme and inventory, and before the households' inventories, which are copied by what it says.
databases=(checkme inventory recognition accounts)

db_path() { # database -> its live file
  if [[ "$1" == recognition ]]; then echo "$recognition_data/recognition.db"; else echo "$data/$1.db"; fi
}

backup_keyring() { # name; the key ring as $keyring_backups/<name>.tar
  local file="$keyring_backups/$1.tar"
  # *.tmp: a key that is being written right now; it is renamed when complete.
  (umask 077 && tar -C "$data" --exclude='*.tmp' -cf "$file.partial" "$(basename "$keyring")")
  mv -- "$file.partial" "$file"
}

check_keyring() { # file; is it a readable archive of nothing but the key ring folder?
  local names
  names="$(tar -tf "$1")" && [[ -n "$names" ]] && ! grep -qvE "^$(basename "$keyring")/[^/]*$" <<<"$names"
}

cmd_backup() {
  load_config
  local dest db live name found=0 failed=0
  name="$(date -u +%Y%m%dT%H%M%SZ)"
  while [[ -e "$backups/$name" ]]; do # made in this very second
    sleep 1
    name="$(date -u +%Y%m%dT%H%M%SZ)"
  done
  dest="$backups/$name"
  for db in "${databases[@]}"; do
    live="$(db_path "$db")"
    if [[ ! -f "$live" ]]; then
      [[ "$db" == accounts && "$CHECKME_ACCOUNTS" == off ]] || echo "stack: no $live yet; skipped" >&2
      continue
    fi
    python3 "$repo/scripts/sqlite-backup.py" backup "$live" "$dest/$db.db"
    found=1
  done
  [[ $found == 1 ]] || die "nothing to back up in $data"
  chmod 700 "$dest"
  if [[ -f "$dest/checkme.db" ]]; then
    # After the database, so that every picture in the copy was there; one deleted in between is reported.
    python3 "$repo/scripts/sqlite-backup.py" pictures "$dest/checkme.db" "$pictures" "$dest/$(basename "$pictures")"
  fi
  if [[ -f "$dest/accounts.db" ]]; then
    python3 "$repo/scripts/sqlite-backup.py" parties "$dest/accounts.db" "$parties" "$dest/$(basename "$parties")" || failed=1
  fi
  say "backup in $dest"
  if [[ -f "$dest/recognition.db" ]]; then
    # After the database, so that it has the key of every engine key in the copy.
    backup_keyring "$name"
    say "key ring of recognition.db in $keyring_backups/$name.tar; copy it elsewhere than $dest"
  fi
  # Old backups stay: they may have the last good copy.
  [[ $failed == 0 ]] || die "$dest is not complete: the inventory of a household could not be copied"
  # Keep the newest BACKUP_KEEP folders.
  local old
  while IFS= read -r old; do
    rm -rf -- "$old" "$keyring_backups/$(basename "$old").tar"
    say "deleted old backup $old"
  done < <(find "$backups" -mindepth 1 -maxdepth 1 -type d -name '20*Z' | sort -r | tail -n +"$((BACKUP_KEEP + 1))")
}

cmd_restore() {
  load_config
  local from="${1:-}" from_pictures from_parties db live f was_running=0 aside keys="" restore=()
  [[ -n "$from" && -d "$from" ]] || die "usage: scripts/stack.sh restore <backup folder, e.g. $backups/20261214T120000Z>"
  from="$(cd "$from" && pwd)"
  from_parties="$from/$(basename "$parties")"
  for db in "${databases[@]}"; do
    if [[ ! -f "$from/$db.db" && "$db" == recognition ]]; then
      echo "stack: $from has no recognition.db (a backup from before CM-086); the settings of photo recognition stay as they are" >&2
      continue
    fi
    if [[ ! -f "$from/$db.db" && "$db" == accounts ]]; then
      [[ ! -f "$(db_path accounts)" ]] \
        || echo "stack: $from has no accounts.db (accounts were never on then); accounts, households and their inventories stay as they are" >&2
      continue
    fi
    if [[ ! -f "$from/$db.db" && "$db" == inventory && -f "$from/accounts.db" ]]; then
      echo "stack: $from has no inventory.db (accounts were on from the start)" >&2
      continue
    fi
    [[ -f "$from/$db.db" ]] || die "$from/$db.db is missing"
    python3 "$repo/scripts/sqlite-backup.py" check "$from/$db.db" || die "$from/$db.db failed its check; nothing changed"
    restore+=("$db")
  done
  if [[ -f "$from/accounts.db" ]]; then
    [[ -d "$from_parties" ]] || die "$from has accounts.db but no $(basename "$parties")/, the inventories of the households; nothing changed"
    for f in "$from_parties"/*.db; do
      [[ -e "$f" ]] || continue
      python3 "$repo/scripts/sqlite-backup.py" check "$f" || die "$f failed its check; nothing changed"
    done
  fi
  if [[ -f "$from/recognition.db" ]]; then
    keys="$keyring_backups/$(basename "$from").tar"
    if [[ -f "$keys" ]]; then
      check_keyring "$keys" || die "$keys is not a copy of the key ring; nothing changed"
    else
      echo "stack: no $keys; the present key ring stays. If photo recognition then says no_key, enter the engine keys again" >&2
      keys=""
    fi
  fi
  # The pictures the restored database knows of: from the backup, or, when it has none (only checkme.db was brought
  # back), those of them that are still here.
  from_pictures="$from/$(basename "$pictures")"
  if [[ ! -d "$from_pictures" ]]; then
    echo "stack: $from has no pictures; those that checkme.db knows of are taken from $pictures" >&2
    from_pictures="$pictures"
  fi
  rm -rf -- "$pictures.restoring"
  python3 "$repo/scripts/sqlite-backup.py" pictures "$from/checkme.db" "$from_pictures" "$pictures.restoring" \
    || die "the pictures could not be copied; nothing changed"
  if [[ -f "$from/accounts.db" ]]; then
    rm -rf -- "$parties.restoring"
    (umask 077 && cp -r -- "$from_parties" "$parties.restoring") || die "the households' inventories could not be copied; nothing changed"
  fi
  if running_any; then
    was_running=1
    cmd_stop
  fi
  aside="$data/pre-restore-$(date -u +%Y%m%dT%H%M%SZ)"
  mkdir -p "$aside"
  chmod 700 "$aside"
  for db in "${restore[@]}"; do
    live="$(db_path "$db")"
    # The -wal and -shm files belong to the old database: move them with it, or SQLite would replay them.
    for f in "$live" "$live-wal" "$live-shm"; do
      [[ -e "$f" ]] && mv -- "$f" "$aside/"
    done
    cp -- "$from/$db.db" "$live.restoring"
    chmod 600 "$live.restoring"
    mv -- "$live.restoring" "$live"
  done
  if [[ -f "$from/accounts.db" ]]; then
    # The whole folder: a household that is not in the restored accounts.db must not keep a file here.
    [[ ! -e "$parties" ]] || mv -- "$parties" "$aside/"
    mv -- "$parties.restoring" "$parties"
  fi
  [[ ! -e "$pictures" ]] || mv -- "$pictures" "$aside/"
  mv -- "$pictures.restoring" "$pictures"
  if [[ -n "$keys" ]]; then
    mv -- "$keyring" "$aside/"
    (umask 077 && tar -C "$data" -xf "$keys")
    chmod 700 "$keyring"
  fi
  say "restored from $from${keys:+ and $keys}; what was replaced is in $aside"
  if [[ $was_running == 1 ]]; then
    cmd_start
  fi
}

# ---- first household ----

cmd_first_household() {
  load_config
  local owner="${1:-}" name="${2:-}" list="${3:-}" url="http://127.0.0.1:$STACK_PORT" party state aside
  local tool=(python3 "$repo/scripts/first-household.py")
  [[ -n "${owner// /}" && -n "${name// /}" ]] || die "usage: scripts/stack.sh first-household <name to sign in with> <household> [list ID or share link]"
  [[ "$CHECKME_ACCOUNTS" == test ]] || die "accounts are off: set CHECKME_ACCOUNTS=test in $config/stack.env first"
  [[ -f "$data/inventory.db" ]] || die "there is no $data/inventory.db to give to a household"

  cmd_backup
  if ! has_accounts "$url"; then
    cmd_stop
    cmd_start
  fi

  party="$("${tool[@]}" household "$url" "$CHECKME_PUBLIC_ORIGIN" "$parties" "$owner" "$name")"
  state="$("${tool[@]}" state "$data/inventory.db" "$parties" "$party")"
  if [[ "$state" == given ]]; then
    say "the household has the inventory already"
  else
    cmd_stop
    # Looks again whether the household is still without an inventory, now that nobody can write.
    if ! "${tool[@]}" copy "$data/inventory.db" "$parties" "$party"; then
      cmd_start
      die "nothing was given to the household"
    fi
    cmd_start
    if ! "${tool[@]}" verify "$url" "$CHECKME_PUBLIC_ORIGIN" "$data/inventory.db" "$parties" "$party" "$owner"; then
      cmd_stop
      aside="$data/failed-household-$(date -u +%Y%m%dT%H%M%SZ)"
      mkdir -m 700 "$aside"
      mv -- "$parties/$party.db"* "$aside/"
      cmd_start
      die "the household's copy was not right and was moved to $aside; $data/inventory.db is as it was"
    fi
    say "the household has the inventory; $data/inventory.db was only read and stays"
  fi
  if [[ -n "$list" ]]; then
    "${tool[@]}" list "$url" "$CHECKME_PUBLIC_ORIGIN" "http://127.0.0.1:$CHECKME_PORT" "$party" "$owner" "$list"
  fi
}

# ---- plans ----

cmd_plans() {
  load_config
  local gateway="$stack/app/gateway"
  [[ "$CHECKME_ACCOUNTS" == test ]] || die "accounts are off: set CHECKME_ACCOUNTS=test in $config/stack.env first"
  # An older gateway would not know the command and start as a server.
  grep -qs PartyPlan "$gateway/Checkme.Accounts.dll" || die "the build in $stack/app is from before CM-115 and has no plans: run scripts/stack.sh up"
  (
    export ASPNETCORE_ENVIRONMENT=Production
    export_accounts "$CHECKME_PUBLIC_ORIGIN" "$data/accounts.db"
    "$gateway/Checkme.Gateway" plans "$@"
  )
}

# ---- smoke ----

check_routes() { # origin; how the inventory is reached differs with accounts
  local path code
  [[ "$(http_code "$1/gateway/health")" == 200 ]] || die "$1/gateway/health does not answer 200"
  [[ "$(http_code "$1/health")" == 200 ]] || die "$1/health (Checkme.API) does not answer 200"
  if [[ "$CHECKME_ACCOUNTS" == test ]]; then
    has_accounts "$1" || die "$1 has no accounts, but CHECKME_ACCOUNTS=test: run scripts/stack.sh restart"
    code="$(http_code -H @<(printf 'X-Api-Key: %s\n' "$INVENTORY_API_KEY") "$1/inventory/api/Items")"
    [[ "$code" == 404 ]] || die "$1/inventory/api/Items must be closed with accounts on, but answered $code"
    path="$1/parties/$nobody/inventory/api/Items"
    [[ "$(http_code "$path")" == 401 ]] || die "$path without a session is not 401"
  else
    ! has_accounts "$1" || die "$1 has accounts, but CHECKME_ACCOUNTS=off: run scripts/stack.sh restart"
    [[ "$(http_code "$1/inventory/api/Items")" == 401 ]] || die "$1/inventory/api/Items without a key is not 401"
    code="$(http_code -H @<(printf 'X-Api-Key: %s\n' "$INVENTORY_API_KEY") "$1/inventory/api/Items")"
    [[ "$code" == 200 ]] || die "$1/inventory/api/Items with the key answered $code"
  fi
  echo "health and inventory routes on $1: OK"
}

check_recognition() { # origin; the app is told what RecognitionService says, and nobody else can reach that service
  local status told host
  status="$(recognition_status | python3 -c 'import json,sys; print(json.load(sys.stdin)["ready"])' 2>/dev/null)" \
    || die "RecognitionService does not answer on 127.0.0.1:$RECOGNITION_PORT"
  if [[ "$CHECKME_ACCOUNTS" == off ]]; then
    told="$(curl -sf -m 5 -H @<(printf 'X-Api-Key: %s\n' "$INVENTORY_API_KEY") "$1/inventory/api/capabilities" \
      | python3 -c 'import json,sys; print(json.load(sys.stdin)["recognition"])' 2>/dev/null)" || die "$1/inventory/api/capabilities does not answer"
    [[ "$told" == "$status" ]] || die "capabilities.recognition is $told, but RecognitionService's ready is $status"
    told="capabilities.recognition: $told"
  else
    told="$(recognition_status "$nobody" | python3 -c 'import json,sys; a=json.load(sys.stdin); print(a["ready"], a.get("allowance", {}).get("plan", "none"))' 2>/dev/null)" \
      || die "RecognitionService does not answer for a household"
    if offers_included_key; then
      [[ "$told" == "True $CHECKME_DEFAULT_PLAN" ]] || die "a new household cannot use the included key: $(recognition_status "$nobody")"
      recognition_status "$nobody" | python3 -c 'import json,sys; sys.exit({"item", "receipt", "cart", "shelf"} != set(json.load(sys.stdin)["modes"]))' \
        || die "a new household cannot use every mode with the included key: $(recognition_status "$nobody")"
      told="a new household can use the included key in all four modes, plan $CHECKME_DEFAULT_PLAN"
    else
      [[ "$told" == *" none" ]] || die "RECOGNITION_INCLUDED=off, but a new household has the included key: run scripts/stack.sh restart"
      told="each household has its own answer, no included key"
    fi
  fi
  host="$(hostname_for_urls)"
  [[ "$(http_code "http://$host:$RECOGNITION_PORT/health")" == 000 ]] \
    || die "port $RECOGNITION_PORT answers on $host; RecognitionService must listen on 127.0.0.1 only"
  echo "photo recognition: OK ($told)"
}

check_lookup() { # the app is told whether barcodes are looked up; Open Food Facts is not asked anything here
  local url="http://127.0.0.1:$INVENTORY_PORT" key="X-Api-Key: $INVENTORY_API_KEY" told want=False
  [[ "$PRODUCT_LOOKUP" == off ]] || want=True
  # With accounts on, as the gateway asks for a household; one that does not exist gets a file by that, which is deleted again.
  told="$(curl -sf -m 5 -H @<(printf '%s\nX-Party-Id: %s\n' "$key" "$nobody") "$url/api/capabilities" \
    | python3 -c 'import json,sys; print(json.load(sys.stdin)["productLookup"])' 2>/dev/null)" || die "$url/api/capabilities does not answer"
  if [[ "$CHECKME_ACCOUNTS" == test ]]; then
    [[ "$(http_code -X DELETE -H @<(printf '%s\n' "$key") "$url/api/internal/parties/$nobody")" == 204 ]] || die "the inventory of the household $nobody could not be deleted"
  fi
  [[ "$told" == "$want" ]] || die "capabilities.productLookup is $told, but PRODUCT_LOOKUP=$PRODUCT_LOOKUP: run scripts/stack.sh restart"
  echo "barcode lookup: OK (capabilities.productLookup: $told)"
}

smoke_accounts="$run/smoke-accounts" # with accounts off, the accounts the tests make, until they are done

stop_smoke_helpers() {
  local s pid
  for s in smoke-clients smoke-clients-other smoke-gateway smoke-gateway-other; do
    pid="$(pid_of "$s")" || continue
    kill -TERM "$pid" 2>/dev/null || true
    for _ in $(seq 1 50); do
      kill -0 "$pid" 2>/dev/null || break
      sleep 0.1
    done
    rm -f "$run/$s.pid"
  done
  rm -rf -- "$smoke_accounts"
}

unused_ports() { # number; so many free ports on loopback
  python3 -c 'import socket,sys; s=[socket.create_server(("127.0.0.1", 0)) for _ in range(int(sys.argv[1]))]; print(*[x.getsockname()[1] for x in s])' "$1"
}

smoke_clients() { # service port gateway-port; as one client the tests would use up CHECKME_RATE_LIMIT, which stays as it is
  launch "$1" "$run" python3 "$repo/scripts/smoke-clients.py" "$2" "$3"
  wait_until "$1" "http://127.0.0.1:$2/health" 200 "$1"
}

cmd_smoke() {
  load_config
  # The browser runs on this node and uses loopback: the camera and the service worker, which the tests need,
  # work on plain HTTP only there. The network origin gets the route checks.
  local base="${1:-http://127.0.0.1:$STACK_PORT}" client brand port gateway_port other_port other_gateway_port
  local other web accounts inventory
  client="$(cd "$CHECKME_CLIENT_DIR" && pwd)"
  [[ -d "$client/node_modules/@playwright/test" ]] || die "$client has no node_modules: run npm ci there first"

  # The tests expect the name and features of the brand that was built, whatever stack.env says by now.
  brand="$(build_info brand)"
  brand="${brand:-default}" # a build from before CM-075
  say "smoke against $base, brand $brand, accounts $CHECKME_ACCOUNTS"
  [[ -n "${1:-}" ]] || check_routes "http://$(hostname_for_urls):$STACK_PORT"
  check_routes "$base"
  check_recognition "$base"
  check_lookup

  # Each test chooses its address itself: one without accounts or one with, and a file can have tests of both kinds. So the
  # stack answers at one, and for the other a gateway in the other setting runs on the same services until the tests are done.
  stop_smoke_helpers # those of a run that was killed
  trap stop_smoke_helpers EXIT
  read -r port gateway_port other_port other_gateway_port < <(unused_ports 4)
  other="http://127.0.0.1:$other_port"
  if [[ "$CHECKME_ACCOUNTS" == test ]]; then
    if [[ -z "${1:-}" ]]; then
      # The gateway takes changes from its one origin only: a second one for the browser's, on the same accounts.
      base="http://127.0.0.1:$port"
      launch_gateway smoke-gateway 127.0.0.1 "$gateway_port" test "$base" "$data/accounts.db" 100000
      wait_until smoke-gateway "http://127.0.0.1:$gateway_port/health" 200 smoke-gateway
      smoke_clients smoke-clients "$port" "$gateway_port"
    fi
    launch_gateway smoke-gateway-other 127.0.0.1 "$other_gateway_port" off
    web="$other" accounts="$base" inventory=1
  else
    if [[ -z "${1:-}" ]]; then
      base="http://127.0.0.1:$port"
      smoke_clients smoke-clients "$port" "$STACK_PORT"
    fi
    mkdir -m 700 "$smoke_accounts"
    launch_gateway smoke-gateway-other 127.0.0.1 "$other_gateway_port" test "$other" "$smoke_accounts/accounts.db" 100000
    web="$base" accounts="$other" inventory="" # there is no household's inventory to test
  fi
  wait_until smoke-gateway-other "http://127.0.0.1:$other_gateway_port/health" 200 smoke-gateway-other
  smoke_clients smoke-clients-other "$other_port" "$other_gateway_port"
  ! has_accounts "$web" || die "$web has accounts; the tests without accounts cannot run there"
  has_accounts "$accounts" || die "$accounts has no accounts; the tests of accounts cannot run there"
  say "tests without accounts use $web, tests of accounts $accounts, until the tests are done"

  # The tests are read from the Check-me checkout (its working tree) and run with its installed Playwright.
  BRAND="$brand" CHECKME_E2E_BASE_URL="$web" CHECKME_E2E_ACCOUNTS_URL="$accounts" CHECKME_E2E_INVENTORY="$inventory" \
    CHECKME_E2E_OUTPUT_DIR="$stack/smoke-results" \
    node "$client/node_modules/@playwright/test/cli.js" test --config "$client/playwright.config.ts"
  say "smoke: OK"
}

case "${1:-}" in
  build) cmd_build ;;
  start) cmd_start ;;
  stop) cmd_stop ;;
  restart) load_config; check_included_key; cmd_stop; cmd_start ;;
  up) cmd_build; check_included_key; cmd_stop; cmd_start ;;
  status) cmd_status ;;
  backup) cmd_backup ;;
  restore) shift; cmd_restore "$@" ;;
  smoke) shift; cmd_smoke "$@" ;;
  first-household) shift; cmd_first_household "$@" ;;
  plans) shift; cmd_plans "$@" ;;
  *) sed -n '2,25p' "$0" >&2; exit 2 ;;
esac
