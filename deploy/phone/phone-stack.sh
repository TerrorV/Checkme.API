#!/data/data/com.termux/files/usr/bin/bash
# The Checkme stack on the test phone (Termux): start, stop, restart, status. Runs ON the phone as
# ~/checkme-stack/phone-stack.sh; scripts/phone-deploy.sh copies it there. Runbook: docs/phone-stack.md.
# It mirrors scripts/stack.sh start/stop/status for framework-dependent builds run by Termux's dotnet.
set -euo pipefail
stack="$HOME/checkme-stack"; app="$stack/app"; config="$stack/config"; data="$stack/data"
recognition_data="$stack/data/recognition"; keyring="$stack/data/recognition-keys"
run="$stack/run"; logs="$stack/logs"
STACK_BIND="${STACK_BIND:-0.0.0.0}"; STACK_PORT=8480; CHECKME_PORT=5480; INVENTORY_PORT=5481; RECOGNITION_PORT=5482
services=(gateway inventory recognition checkme-api)
say(){ echo "[stack] $*"; }
die(){ echo "[stack] ERROR: $*" >&2; exit 1; }
pid_of(){ local f="$run/$1.pid" p; [[ -f "$f" ]] || return 1; p="$(<"$f")"; kill -0 "$p" 2>/dev/null && { echo "$p"; return 0; }; rm -f "$f"; return 1; }
code(){ curl -s -o /dev/null -w '%{http_code}' --max-time 3 "$1" || true; }
ensure_secret(){ grep -q "^$1=" "$config/secrets.env" 2>/dev/null || { echo "$1=$(head -c 32 /dev/urandom | base64 | tr -d '/+=\n' | head -c 40)" >> "$config/secrets.env"; chmod 600 "$config/secrets.env"; say "generated $1 into config/secrets.env"; }; }
prepare(){
  mkdir -p "$config" "$data" "$recognition_data" "$keyring" "$run" "$logs"
  chmod 700 "$config" "$data" "$recognition_data" "$keyring"
  ensure_secret INVENTORY_API_KEY; ensure_secret RECOGNITION_SERVICE_KEY; ensure_secret RECOGNITION_ADMIN_KEY
  set -a; . "$config/secrets.env"; set +a
}
launch(){ # service dll [args]; environment from the caller
  local s="$1" dll="$2"; shift 2
  ( cd "$app/$s" && exec nohup dotnet "$dll" "$@" ) >> "$logs/$s.log" 2>&1 < /dev/null &
  echo $! > "$run/$s.pid"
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
  for s in checkme-api inventory recognition; do ln -sf "$PREFIX/lib/libsqlite3.so" "$app/$s/libe_sqlite3.so"; done
  termux-wake-lock 2>/dev/null || true
  say "start checkme-api on 127.0.0.1:$CHECKME_PORT"
  ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://127.0.0.1:$CHECKME_PORT" Branding__ProductName="${PRODUCT_NAME:-}" \
  ConnectionStrings__Checkme="Data Source=$data/checkme.db" ForwardedHeaders__Enabled=true \
    launch checkme-api Checkme.API.dll
  wait_until checkme-api "http://127.0.0.1:$CHECKME_PORT/health" 200
  [[ -f "$config/recognition.json" ]] || cp "$app/recognition/samples/claude.json" "$config/recognition.json"
  cp "$config/recognition.json" "$app/recognition/appsettings.Production.json"
  say "start recognition on 127.0.0.1:$RECOGNITION_PORT"
  ASPNETCORE_ENVIRONMENT=Production ConnectionStrings__Recognition="Data Source=$recognition_data/recognition.db" \
  KeyRing__Folder="$keyring" Access__ServiceKeys__inventory="$RECOGNITION_SERVICE_KEY" Access__AdminKey="$RECOGNITION_ADMIN_KEY" \
    launch recognition RecognitionService.dll --urls "http://127.0.0.1:$RECOGNITION_PORT"
  wait_until recognition "http://127.0.0.1:$RECOGNITION_PORT/health" 200
  say "start inventory on 127.0.0.1:$INVENTORY_PORT"
  ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://127.0.0.1:$INVENTORY_PORT" Branding__ProductName="${PRODUCT_NAME:-}" \
  ConnectionStrings__Inventory="Data Source=$data/inventory.db" Access__ApiKey="$INVENTORY_API_KEY" \
  Recognition__ServiceUrl="http://127.0.0.1:$RECOGNITION_PORT" Recognition__ServiceKey="$RECOGNITION_SERVICE_KEY" \
    launch inventory InventoryService.dll
  wait_until inventory "http://127.0.0.1:$INVENTORY_PORT/api/Items" '[1-5][0-9][0-9]'
  say "start gateway on $STACK_BIND:$STACK_PORT"
  ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_URLS="http://$STACK_BIND:$STACK_PORT" Gateway__ClientRoot="$app/client" \
  ReverseProxy__Clusters__checkme__Destinations__local__Address="http://127.0.0.1:$CHECKME_PORT/" \
  ReverseProxy__Clusters__inventory__Destinations__local__Address="http://127.0.0.1:$INVENTORY_PORT/" \
    launch gateway Checkme.Gateway.dll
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
cmd_status(){
  local rc=0
  for s in checkme-api recognition inventory gateway; do if pid_of "$s" >/dev/null; then echo "$s: running (pid $(pid_of "$s"))"; else echo "$s: stopped"; rc=3; fi; done
  echo "gateway /gateway/health: $(code "http://127.0.0.1:$STACK_PORT/gateway/health")"
  echo "checkme /health: $(code "http://127.0.0.1:$STACK_PORT/health")"
  echo "inventory /inventory/api/Items (no key, expect 401): $(code "http://127.0.0.1:$STACK_PORT/inventory/api/Items")"
  echo "client /: $(code "http://127.0.0.1:$STACK_PORT/")"
  [[ -f "$app/BUILD_INFO" ]] && sed 's/^/build: /' "$app/BUILD_INFO"
  return $rc
}
case "${1:-}" in start) cmd_start;; stop) cmd_stop;; restart) cmd_stop; cmd_start;; status) cmd_status;; *) echo "usage: $0 start|stop|restart|status"; exit 2;; esac
