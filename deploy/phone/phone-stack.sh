#!/data/data/com.termux/files/usr/bin/bash
# The Checkme stack on the test phone (Termux): start, stop, restart, status, backup. Runs ON the phone as
# ~/checkme-stack/phone-stack.sh; scripts/phone-deploy.sh copies it there. Runbook: docs/phone-stack.md.
# It mirrors scripts/stack.sh start/stop/status for framework-dependent builds run by Termux's dotnet.
set -euo pipefail
stack="$HOME/checkme-stack"; app="$stack/app"; config="$stack/config"; data="$stack/data"
recognition_data="$stack/data/recognition"; keyring="$stack/data/recognition-keys"
run="$stack/run"; logs="$stack/logs"
STACK_BIND="${STACK_BIND:-0.0.0.0}"; STACK_PORT=8480; CHECKME_PORT=5480; INVENTORY_PORT=5481; RECOGNITION_PORT=5482
backups="$stack/backups"; parties="$data/parties"
included_key="$config/included.key" # the installation's key for households; only RecognitionService gets it
# Settings, no secrets: CHECKME_ACCOUNTS=off|test, CHECKME_PUBLIC_ORIGIN, CHECKME_DEFAULT_PLAN=free|paid|unlimited,
# RECOGNITION_INCLUDED=off|on and what goes with it, PRODUCT_LOOKUP=off|on, PRODUCT_LOOKUP_CONTACT
# (docs/phone-stack.md, "Accounts", "The included key" and "Barcode lookup").
if [[ -f "$config/stack.env" ]]; then . "$config/stack.env"; fi
CHECKME_ACCOUNTS="${CHECKME_ACCOUNTS:-off}"; CHECKME_PUBLIC_ORIGIN="${CHECKME_PUBLIC_ORIGIN:-http://192.168.50.98:$STACK_PORT}"
CHECKME_DEFAULT_PLAN="${CHECKME_DEFAULT_PLAN:-unlimited}" # a test host (owner 2026-12-28); the gateway's own default is free
RECOGNITION_INCLUDED="${RECOGNITION_INCLUDED:-off}"; RECOGNITION_INCLUDED_ENGINE="${RECOGNITION_INCLUDED_ENGINE:-claude}"
RECOGNITION_INCLUDED_MODEL="${RECOGNITION_INCLUDED_MODEL:-claude-haiku-5-5}"
RECOGNITION_SHELF_MODEL="${RECOGNITION_SHELF_MODEL:-claude-sonnet-5-6}" # RecognitionService PLAN R14
RECOGNITION_FREE_PHOTOS="${RECOGNITION_FREE_PHOTOS:-10}"; RECOGNITION_PAID_PHOTOS="${RECOGNITION_PAID_PHOTOS:-100}"
RECOGNITION_TOTAL_PHOTOS="${RECOGNITION_TOTAL_PHOTOS:-5000}"; RECOGNITION_TOTAL_COST="${RECOGNITION_TOTAL_COST:-20}"
PRODUCT_LOOKUP="${PRODUCT_LOOKUP:-off}"; PRODUCT_LOOKUP_CONTACT="${PRODUCT_LOOKUP_CONTACT:-}"
services=(gateway inventory recognition checkme-api)
say(){ echo "[stack] $*"; }
die(){ echo "[stack] ERROR: $*" >&2; exit 1; }
pid_of(){ local f="$run/$1.pid" p; [[ -f "$f" ]] || return 1; p="$(<"$f")"; kill -0 "$p" 2>/dev/null && { echo "$p"; return 0; }; rm -f "$f"; return 1; }
code(){ curl -s -o /dev/null -w '%{http_code}' --max-time 3 "$1" || true; }
ensure_secret(){ grep -q "^$1=" "$config/secrets.env" 2>/dev/null || { echo "$1=$(head -c 32 /dev/urandom | base64 | tr -d '/+=\n' | head -c 40)" >> "$config/secrets.env"; chmod 600 "$config/secrets.env"; say "generated $1 into config/secrets.env"; }; }
offers_included_key(){ [[ "$RECOGNITION_INCLUDED" == on && "$CHECKME_ACCOUNTS" == test ]]; } # it is for households only
offered_models(){ # engine settings-file; the engine's Models, one a line. The file may have comments, so jq cannot read it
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
check_included_key(){ # says what is wrong with the file, never what is in it
  offers_included_key || return 0
  local next="$app" engines="$config/recognition.json"; [[ ! -d "$stack/app.next" ]] || next="$stack/app.next"
  grep -qs IncludedOptions "$next/recognition/RecognitionService.dll" || die "the build in $next is from before REC-010 and has no included key; deploy a newer one"
  grep -qs get_Shelf "$next/recognition/RecognitionService.dll" || die "the build in $next is from before REC-011 and cannot find products on a shelf; deploy a newer one"
  [[ -f "$engines" ]] || engines="$next/recognition/samples/claude.json" # what the first start makes it from
  grep -qxF -- "$RECOGNITION_SHELF_MODEL" <<<"$(offered_models "$RECOGNITION_INCLUDED_ENGINE" "$engines")" \
    || die "RECOGNITION_SHELF_MODEL must be one of the Models of the engine $RECOGNITION_INCLUDED_ENGINE in $engines, not $RECOGNITION_SHELF_MODEL"
  [[ -f "$included_key" ]] || die "RECOGNITION_INCLUDED=on needs the API key in $included_key"
  [[ "$(stat -Lc %a "$included_key")" == *00 ]] || die "others may read $included_key: run chmod 600 $included_key"
  [[ "$(<"$included_key")" =~ ^[^[:space:]]+$ ]] || die "$included_key must hold the API key on one line and nothing else"
}
check_product_lookup(){ # InventoryService would not start with a contact that cannot be sent in a header
  local LC_ALL=C
  [[ "$PRODUCT_LOOKUP" == off || "$PRODUCT_LOOKUP" == on ]] || die "PRODUCT_LOOKUP must be off or on, not $PRODUCT_LOOKUP"
  [[ "$PRODUCT_LOOKUP_CONTACT" =~ ^[A-Za-z0-9@:/._+~%?=#-]*$ ]] \
    || die "PRODUCT_LOOKUP_CONTACT must be the address of a role mailbox or of a project page, without spaces or quotes"
}
prepare(){
  [[ "$CHECKME_ACCOUNTS" == off || "$CHECKME_ACCOUNTS" == test ]] || die "CHECKME_ACCOUNTS must be off or test, not $CHECKME_ACCOUNTS"
  [[ "$CHECKME_DEFAULT_PLAN" =~ ^(free|paid|unlimited)$ ]] || die "CHECKME_DEFAULT_PLAN must be free, paid or unlimited, not $CHECKME_DEFAULT_PLAN"
  [[ "$RECOGNITION_INCLUDED" == off || "$RECOGNITION_INCLUDED" == on ]] || die "RECOGNITION_INCLUDED must be off or on, not $RECOGNITION_INCLUDED"
  [[ "$RECOGNITION_INCLUDED_ENGINE" =~ ^[A-Za-z0-9_]+$ ]] || die "RECOGNITION_INCLUDED_ENGINE may have letters, digits and _ only"
  check_product_lookup
  check_included_key
  mkdir -p "$config" "$data" "$recognition_data" "$keyring" "$run" "$logs"
  chmod 700 "$config" "$data" "$recognition_data" "$keyring"
  ensure_secret CHECKME_API_KEY; ensure_secret INVENTORY_API_KEY; ensure_secret RECOGNITION_SERVICE_KEY; ensure_secret RECOGNITION_ADMIN_KEY
  set -a; . "$config/secrets.env"; set +a
}
launch(){ # service dll [args]; environment from the caller
  local s="$1" dll="$2"; shift 2
  ( cd "$app/$s" && exec nohup dotnet "$dll" "$@" ) >> "$logs/$s.log" 2>&1 < /dev/null &
  echo $! > "$run/$s.pid"
}
with_env(){ # NAME=value... -- command [args]; the values reach only that command, and no process list
  ( while [[ "$1" != -- ]]; do export "$1"; shift; done; shift; "$@" )
}
wait_until(){ # service url code-regex
  local c=""
  for _ in $(seq 1 120); do c="$(code "$2")"; [[ "$c" =~ ^($3)$ ]] && return 0
    pid_of "$1" >/dev/null || { tail -n 20 "$logs/$1.log" >&2; die "$1 exited before answering on $2"; }; sleep 0.5; done
  tail -n 20 "$logs/$1.log" >&2; die "$1 did not answer on $2 (last: $c)"
}
cmd_start(){
  prepare
  for s in "${services[@]}"; do pid_of "$s" >/dev/null && die "already running; use restart"; done
  # A health answer from a process this script did not start would make the start look fine: refuse.
  local port
  for port in "$CHECKME_PORT" "$RECOGNITION_PORT" "$INVENTORY_PORT" "$STACK_PORT"; do
    [[ "$(code "http://127.0.0.1:$port/")" == 000 ]] || die "port $port already answers; stop that process first (pgrep -f 'dotnet .*dll')"
  done
  if [[ -d "$stack/app.next" ]]; then rm -rf "$stack/app.prev"; [[ -d "$app" ]] && mv "$app" "$stack/app.prev"; mv "$stack/app.next" "$app"; say "took the new build into use"; fi
  [[ -f "$app/checkme-api/Checkme.API.dll" ]] || die "no build in $app"
  # The services go by the name of the brand that was built (BUILD_INFO); empty: their own defaults.
  PRODUCT_NAME="$(sed -n 's/^product_name=//p' "$app/BUILD_INFO" 2>/dev/null || true)"
  # Termux's .NET is linux-bionic-arm64: the bundled e_sqlite3 does not load, Termux's libsqlite does.
  # Unlike the bundled one it leaves foreign keys off, and deleting a household would leave its members behind: hence Foreign Keys=True below.
  for s in checkme-api inventory recognition gateway; do ln -sf "$PREFIX/lib/libsqlite3.so" "$app/$s/libe_sqlite3.so"; done
  termux-wake-lock 2>/dev/null || true
  say "start checkme-api on 127.0.0.1:$CHECKME_PORT"
  ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://127.0.0.1:$CHECKME_PORT" Branding__ProductName="${PRODUCT_NAME:-}" \
  ConnectionStrings__Checkme="Data Source=$data/checkme.db;Foreign Keys=True" ForwardedHeaders__Enabled=true Access__ApiKey="$CHECKME_API_KEY" \
    launch checkme-api Checkme.API.dll
  wait_until checkme-api "http://127.0.0.1:$CHECKME_PORT/health" 200
  [[ -f "$config/recognition.json" ]] || cp "$app/recognition/samples/claude.json" "$config/recognition.json"
  cp "$config/recognition.json" "$app/recognition/appsettings.Production.json"
  say "start recognition on 127.0.0.1:$RECOGNITION_PORT"
  local extra=()
  # Each household has settings and keys of its own there, which InventoryService manages for its owners.
  [[ "$CHECKME_ACCOUNTS" == off ]] || extra=(Access__PartyManagers__0=inventory)
  if offers_included_key; then
    local offer=Recognition__Included__ mode
    for mode in Item Receipt Cart; do
      extra+=("${offer}Modes__${mode}__Engine=$RECOGNITION_INCLUDED_ENGINE" "${offer}Modes__${mode}__Model=$RECOGNITION_INCLUDED_MODEL")
    done
    extra+=("${offer}Modes__Shelf__Engine=$RECOGNITION_INCLUDED_ENGINE" "${offer}Modes__Shelf__Model=$RECOGNITION_SHELF_MODEL")
    extra+=("${offer}Enabled=true" "${offer}DefaultPlan=$CHECKME_DEFAULT_PLAN" "${offer}Plans__free=$RECOGNITION_FREE_PHOTOS"
      "${offer}Plans__paid=$RECOGNITION_PAID_PHOTOS" "${offer}Plans__unlimited=unlimited" "${offer}Plans__none=0" "${offer}Total__Photos=$RECOGNITION_TOTAL_PHOTOS"
      "${offer}Total__Cost=$RECOGNITION_TOTAL_COST" "Recognition__Engines__${RECOGNITION_INCLUDED_ENGINE}__ApiKey=$(<"$included_key")")
  fi
  with_env ASPNETCORE_ENVIRONMENT=Production ConnectionStrings__Recognition="Data Source=$recognition_data/recognition.db;Foreign Keys=True" \
    KeyRing__Folder="$keyring" Access__ServiceKeys__inventory="$RECOGNITION_SERVICE_KEY" Access__AdminKey="$RECOGNITION_ADMIN_KEY" \
    "${extra[@]}" -- launch recognition RecognitionService.dll --urls "http://127.0.0.1:$RECOGNITION_PORT"
  wait_until recognition "http://127.0.0.1:$RECOGNITION_PORT/health" 200
  if offers_included_key; then
    say "included key: on, from $included_key; for all households together at most $RECOGNITION_TOTAL_PHOTOS photos and a cost of $RECOGNITION_TOTAL_COST a month"
    ! curl -sf --max-time 5 -H @<(printf 'X-Admin-Key: %s\n' "$RECOGNITION_ADMIN_KEY") "http://127.0.0.1:$RECOGNITION_PORT/v1/settings" | grep -q '"source":"settings"' \
      || say "WARNING: an API key was entered with the admin key; for its engine that one is used and pays, not $included_key"
  elif [[ "$RECOGNITION_INCLUDED" == on ]]; then say "included key: not used, it is for households and accounts are off"; fi
  say "start inventory on 127.0.0.1:$INVENTORY_PORT"
  if [[ "$CHECKME_ACCOUNTS" == test ]]; then # a database per household; inventory.db is not touched
    mkdir -p "$parties"; chmod 700 "$parties"
    extra=(Parties__Folder="$parties" Checkme__BaseUrl="http://127.0.0.1:$CHECKME_PORT/" Intake__PollInterval=00:00:10)
  else extra=(ConnectionStrings__Inventory="Data Source=$data/inventory.db;Foreign Keys=True"); fi
  extra+=(ProductLookup__Enabled="$([[ "$PRODUCT_LOOKUP" == on ]] && echo true || echo false)" ProductLookup__Contact="$PRODUCT_LOOKUP_CONTACT")
  with_env ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://127.0.0.1:$INVENTORY_PORT" Branding__ProductName="${PRODUCT_NAME:-}" \
    Access__ApiKey="$INVENTORY_API_KEY" Recognition__ServiceUrl="http://127.0.0.1:$RECOGNITION_PORT" \
    Recognition__ServiceKey="$RECOGNITION_SERVICE_KEY" "${extra[@]}" -- launch inventory InventoryService.dll
  wait_until inventory "http://127.0.0.1:$INVENTORY_PORT/api/Items" '[1-5][0-9][0-9]'
  say "start gateway on $STACK_BIND:$STACK_PORT, accounts: $CHECKME_ACCOUNTS"
  extra=()
  # An InventoryService from before INV-116 would show staff of a business the prices.
  local staff=false; ! grep -qs StaffMiddleware "$app/inventory/InventoryService.dll" || staff=true
  [[ "$CHECKME_ACCOUNTS" == off || $staff == true ]] || say "the InventoryService in $app is from before INV-116: staff of a business have no inventory"
  [[ "$CHECKME_ACCOUNTS" == off ]] || extra=(Accounts__CheckmeApiKey="$CHECKME_API_KEY" Accounts__StaffInventory="$staff" Accounts__Enabled=true Accounts__TestSignIn=true Accounts__AllowInsecureHttp=true
    Accounts__PublicOrigin="$CHECKME_PUBLIC_ORIGIN" Accounts__DefaultPlan="$CHECKME_DEFAULT_PLAN" Accounts__InventoryApiKey="$INVENTORY_API_KEY" ConnectionStrings__Accounts="Data Source=$data/accounts.db;Foreign Keys=True")
  with_env ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://$STACK_BIND:$STACK_PORT" Gateway__ClientRoot="$app/client" \
    ReverseProxy__Clusters__checkme__Destinations__local__Address="http://127.0.0.1:$CHECKME_PORT/" \
    ReverseProxy__Clusters__inventory__Destinations__local__Address="http://127.0.0.1:$INVENTORY_PORT/" \
    "${extra[@]}" -- launch gateway Checkme.Gateway.dll
  wait_until gateway "http://127.0.0.1:$STACK_PORT/gateway/health" 200
  wait_until gateway "http://127.0.0.1:$STACK_PORT/health" 200
  say "up on port $STACK_PORT"
}
cmd_stop(){ # also stops services whose pid file is lost (matched by their dll in this app folder)
  for s in "${services[@]}"; do local p; if p="$(pid_of "$s")"; then kill "$p" 2>/dev/null || true
      for _ in $(seq 1 30); do kill -0 "$p" 2>/dev/null || break; sleep 0.5; done; kill -9 "$p" 2>/dev/null || true; rm -f "$run/$s.pid"; say "stopped $s"; fi; done
  local dll p
  for dll in Checkme.Gateway.dll InventoryService.dll RecognitionService.dll Checkme.API.dll; do
    for p in $(pgrep -f "dotnet $dll" || true); do kill "$p" 2>/dev/null || true; say "stopped untracked $dll (pid $p)"; done
  done
  sleep 1
}
cmd_backup(){ # only with everything stopped: there is no SQLite tool here for a copy of a database in use
  local s f; for s in "${services[@]}"; do ! pid_of "$s" >/dev/null || die "stop the stack first"; done
  [[ -d "$data" ]] || { say "no data yet, nothing to back up"; return 0; }
  mkdir -p "$backups"; chmod 700 "$backups"; f="$backups/$(date -u +%Y%m%dT%H%M%SZ).tar"
  ( umask 077; tar -C "$stack" --exclude=config/included.key -cf "$f.partial" data config ); tar -tf "$f.partial" >/dev/null; mv "$f.partial" "$f"
  ls -1t "$backups"/*.tar | tail -n +6 | while read -r s; do rm -f "$s"; done
  say "backup in $f; it has the keys in config/secrets.env and the key ring$([[ ! -f "$included_key" ]] || echo ", but not config/included.key")"
}
lookup_status(){ # what the running InventoryService was started with; its environment has keys, so only this one line is looked for
  local pid running=on
  pid="$(pid_of inventory)" || { echo "$PRODUCT_LOOKUP in stack.env, inventory is stopped"; return; }
  grep -qszx 'ProductLookup__Enabled=true' "/proc/$pid/environ" || { [[ $? == 1 ]] && running=off || running=unknown; }
  echo "$running$([[ "$running" == "$PRODUCT_LOOKUP" ]] || echo ", but $PRODUCT_LOOKUP in stack.env: run restart")"
}
cmd_status(){
  local rc=0
  for s in checkme-api recognition inventory gateway; do if pid_of "$s" >/dev/null; then echo "$s: running (pid $(pid_of "$s"))"; else echo "$s: stopped"; rc=3; fi; done
  echo "gateway /gateway/health: $(code "http://127.0.0.1:$STACK_PORT/gateway/health")"
  echo "checkme /health: $(code "http://127.0.0.1:$STACK_PORT/health")"
  echo "accounts: $CHECKME_ACCOUNTS$([[ "$CHECKME_ACCOUNTS" == off ]] || echo ", test sign-in; the app works at $CHECKME_PUBLIC_ORIGIN only; plan of a household: $CHECKME_DEFAULT_PLAN")"
  echo "included key: $RECOGNITION_INCLUDED$([[ "$RECOGNITION_INCLUDED" == off ]] || offers_included_key || echo " in stack.env, but not used without accounts")"
  echo "barcode lookup in Open Food Facts: $(lookup_status)"
  echo "inventory (this phone only, no key, expect 401): $(code "http://127.0.0.1:$INVENTORY_PORT/api/Items")"
  echo "client /: $(code "http://127.0.0.1:$STACK_PORT/")"
  [[ -f "$app/BUILD_INFO" ]] && sed 's/^/build: /' "$app/BUILD_INFO"
  return $rc
}
case "${1:-}" in start) cmd_start;; stop) cmd_stop;; restart) prepare; cmd_stop; cmd_start;; status) cmd_status;; backup) cmd_backup;; *) echo "usage: $0 start|stop|restart|status|backup"; exit 2;; esac
