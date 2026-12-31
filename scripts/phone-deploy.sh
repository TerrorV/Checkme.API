#!/usr/bin/env bash
# Deploy the stack to the test phone (Termux on Android) from the Engineering node. Runbook: docs/phone-stack.md.
#
#   scripts/phone-deploy.sh deploy     build, push, stop, back up and start on the phone, check over the network
#   scripts/phone-deploy.sh build      publish everything (framework-dependent) into $PHONE_BUILD_DIR/app
#   scripts/phone-deploy.sh push       copy $PHONE_BUILD_DIR/app and the phone script to the phone (app.next)
#   scripts/phone-deploy.sh start|stop|restart|status|backup    run the phone's own script over SSH
#   scripts/phone-deploy.sh check      health, client and inventory routes from this node
#
# Sources are exported with `git archive` (default HEAD of each repo), so the checkouts get no build output.
# Nothing here touches the local stack on this node (scripts/stack.sh) or production.
set -euo pipefail

repo="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
host="${PHONE_HOST:-checkme-phone}"            # Host entry in ~/.ssh/config
phone_dir="${PHONE_STACK_DIR:-checkme-stack}"  # relative to the phone's home
phone_url="${PHONE_URL:-http://192.168.50.98:8480}"
build="${PHONE_BUILD_DIR:-$HOME/phone-build}"
brand="${CHECKME_BRAND:-home}"
api_dir="${CHECKME_API_DIR:-$repo}";                            api_ref="${CHECKME_API_REF:-HEAD}"
client_dir="${CHECKME_CLIENT_DIR:-$(dirname "$repo")/Check-me}"; client_ref="${CHECKME_CLIENT_REF:-HEAD}"
inv_dir="${INVENTORY_DIR:-$(dirname "$repo")/InventoryService}"; inv_ref="${INVENTORY_REF:-HEAD}"
rec_dir="${RECOGNITION_DIR:-$(dirname "$repo")/RecognitionService}"; rec_ref="${RECOGNITION_REF:-HEAD}"

die() { echo "phone-deploy: $*" >&2; exit 1; }
say() { echo "==> $*"; }
remote() { ssh "$host" "$@" </dev/null; }

export_source() { # git-dir ref dest; prints the commit
  git -C "$1" rev-parse --verify --quiet "$2^{commit}" >/dev/null || die "$1 has no revision $2"
  mkdir -p "$3"
  git -C "$1" archive "$2" | tar -xf - -C "$3"
  git -C "$1" rev-parse "$2^{commit}"
}

publish() { # project.csproj out. No runtime identifier: Termux's .NET is linux-bionic-arm64, which no package targets.
  dotnet publish "$1" -c Release --self-contained false -p:UseAppHost=false -o "$2" --nologo -v quiet
}

cmd_build() {
  local src="$build/src" out="$build/app.building" api_sha client_sha inv_sha rec_sha product_name
  if [[ "$brand" == domako ]]; then # its folder until D37
    say "CHECKME_BRAND=domako is now called home: building home"
    brand=home
  fi
  rm -rf "$src" "$out"
  mkdir -p "$out"
  say "export sources"
  api_sha="$(export_source "$api_dir" "$api_ref" "$src/checkme-api")"
  client_sha="$(export_source "$client_dir" "$client_ref" "$src/client")"
  inv_sha="$(export_source "$inv_dir" "$inv_ref" "$src/inventory")"
  rec_sha="$(export_source "$rec_dir" "$rec_ref" "$src/recognition")"
  [[ -f "$src/client/brand/$brand/brand.json" ]] || die "the client at $client_sha has no brand $brand"

  say "publish Checkme.API ($api_sha)"
  publish "$src/checkme-api/Checkme.API/Checkme.API.csproj" "$out/checkme-api"
  say "publish Checkme.Gateway"
  publish "$src/checkme-api/Checkme.Gateway/Checkme.Gateway.csproj" "$out/gateway"
  say "publish InventoryService ($inv_sha)"
  publish "$src/inventory/InventoryService/InventoryService.csproj" "$out/inventory"
  say "publish RecognitionService ($rec_sha)"
  publish "$src/recognition/RecognitionService/RecognitionService.csproj" "$out/recognition"
  [[ -f "$out/recognition/samples/claude.json" ]] || die "RecognitionService was published without samples/claude.json"

  say "build client ($client_sha), brand $brand"
  (
    cd "$src/client"
    npm ci --no-audit --no-fund --loglevel=error
    BRAND="$brand" VITE_API_BASE='' \
      node node_modules/vite/bin/vite.js build --outDir "$out/client" --emptyOutDir --logLevel warn
    node scripts/check-brand.mjs "$out/client" "$brand"
  )
  [[ -f "$out/client/index.html" ]] || die "the client build produced no index.html"
  ! grep -rqs 'azurewebsites' "$out/client" || die "the client build still points at the production API"

  # Not needed on the phone: debug symbols, IIS and development settings, native SQLite for other platforms
  # (none of them loads on Android; the phone script links Termux's libsqlite instead).
  find "$out" \( -name '*.pdb' -o -name 'web.config' -o -name 'appsettings.Development.json' \) -delete
  find "$out" -type d -name runtimes -prune -exec rm -rf {} +

  product_name="$(node -p 'JSON.parse(fs.readFileSync(process.argv[1], "utf8")).name' "$src/client/brand/$brand/brand.json")"
  cat >"$out/BUILD_INFO" <<INFO
built=$(date -u +%Y-%m-%dT%H:%M:%SZ)
checkme_api=$api_sha ($api_dir @ $api_ref)
client=$client_sha ($client_dir @ $client_ref)
inventory=$inv_sha ($inv_dir @ $inv_ref)
recognition=$rec_sha ($rec_dir @ $rec_ref)
brand=$brand
product_name=$product_name
publish=framework-dependent, portable (net10.0)
INFO
  rm -rf "$build/app" "$src"
  mv "$out" "$build/app"
  say "built into $build/app ($(du -sh "$build/app" | cut -f1))"
  cat "$build/app/BUILD_INFO"
}

cmd_push() {
  [[ -f "$build/app/BUILD_INFO" ]] || die "nothing built yet: scripts/phone-deploy.sh build"
  remote true || die "cannot reach $host over SSH (docs/phone-stack.md, Access)"
  say "copy the build to $host:$phone_dir/app.next"
  remote "mkdir -p $phone_dir/app.next"
  rsync -a --delete -e ssh "$build/app/" "$host:$phone_dir/app.next/"
  rsync -a -e ssh "$repo/deploy/phone/phone-stack.sh" "$host:$phone_dir/phone-stack.sh"
  remote "chmod 700 $phone_dir/phone-stack.sh"
}

cmd_check() {
  local path want got failed=0 accounts inventory=401
  # With accounts on, /accounts/v1/providers is a list and the old way to the inventory is closed; without, it is the app's page.
  accounts="$(curl -s --max-time 8 "$phone_url/accounts/v1/providers" || true)"
  if [[ "$accounts" == '['* ]]; then echo "accounts on: $accounts"; inventory=404; else echo "accounts off"; fi
  while read -r path want; do
    got="$(curl -s -o /dev/null -w '%{http_code}' --max-time 8 "$phone_url$path" || true)"
    if [[ "$got" == "$want" ]]; then echo "ok   $path -> $got"; else echo "FAIL $path -> $got (expected $want)"; failed=1; fi
  done <<ROUTES
/gateway/health 200
/health 200
/ 200
/api/v1/anything 404
/inventory/api/Items $inventory
ROUTES
  [[ $failed == 0 ]] || die "the phone's stack does not answer as expected on $phone_url"
  say "the phone's stack answers on $phone_url"
}

case "${1:-}" in
  build) cmd_build ;;
  push) cmd_push ;;
  deploy) cmd_build; cmd_push; remote "$phone_dir/phone-stack.sh stop"
    remote "$phone_dir/phone-stack.sh backup"; remote "$phone_dir/phone-stack.sh start"; remote "$phone_dir/phone-stack.sh status"; cmd_check ;;
  start|stop|restart|status|backup) remote "$phone_dir/phone-stack.sh $1" ;;
  check) cmd_check ;;
  *) sed -n '2,9p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'; exit 2 ;;
esac
