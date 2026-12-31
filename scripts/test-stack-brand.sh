#!/usr/bin/env bash
# Which brand scripts/stack.sh and scripts/phone-deploy.sh build (CM-145): runs their real `build` in a temporary
# folder, with a small repository in place of the sources and stand-ins for dotnet, npm and node on the PATH.
# Reaches no network, no installed stack and no phone.
set -euo pipefail

repo="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
failed=0
moved="==> CHECKME_BRAND=domako is now called home: building home"

mkdir -p "$tmp/bin" "$tmp/home" "$tmp/src/brand/home" "$tmp/src/brand/default"
echo '{ "name": "Restock" }' >"$tmp/src/brand/home/brand.json"
echo '{ "name": "Check-me" }' >"$tmp/src/brand/default/brand.json"
git -C "$tmp/src" init -q
git -C "$tmp/src" add .
git -C "$tmp/src" -c user.name=test -c user.email=test@example.invalid commit -qm test

cat >"$tmp/bin/npm" <<'STUB'
#!/usr/bin/env bash
STUB
cat >"$tmp/bin/dotnet" <<'STUB'
#!/usr/bin/env bash
# publish PROJECT ... -o OUT
while [[ $# -gt 0 && "$1" != -o ]]; do shift; done
mkdir -p "$2/samples"
echo '{}' >"$2/samples/claude.json"
STUB
cat >"$tmp/bin/node" <<'STUB'
#!/usr/bin/env bash
case "$1" in
  -p) python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["name"])' "${@: -1}" ;;
  */vite.js) # the page is the brand the client was built for
    while [[ "$1" != --outDir ]]; do shift; done
    mkdir -p "$2" && echo "$BRAND" >"$2/index.html" ;;
  scripts/check-brand.mjs) [[ "$(<"$2/index.html")" == "$3" ]] ;;
  *) echo "unexpected: node $*" >&2; exit 1 ;;
esac
STUB
chmod +x "$tmp/bin/"*

run_build() { # script [NAME=value...]; the output is in $tmp/out
  local script="$1"
  shift
  env -i PATH="$tmp/bin:$PATH" HOME="$tmp/home" CHECKME_STACK_DIR="$tmp/stack" PHONE_BUILD_DIR="$tmp/phone" \
    CHECKME_API_DIR="$tmp/src" CHECKME_CLIENT_DIR="$tmp/src" INVENTORY_DIR="$tmp/src" RECOGNITION_DIR="$tmp/src" \
    "$@" "$repo/scripts/$script" build >"$tmp/out" 2>&1
}

fail() { echo "FAIL $1: $2" >&2; sed 's/^/     /' "$tmp/out" >&2; failed=1; }

expect() { # what app-folder brand product-name lines-about-the-old-name
  local info="$2/BUILD_INFO" lines
  lines="$(grep -cxF -- "$moved" "$tmp/out" || true)"
  if ! grep -qxF "brand=$3" "$info"; then fail "$1" "BUILD_INFO does not say brand=$3"
  elif ! grep -qxF "product_name=$4" "$info"; then fail "$1" "BUILD_INFO does not say product_name=$4"
  elif [[ "$(<"$2/client/index.html")" != "$3" ]]; then fail "$1" "the client was not built for $3"
  elif [[ "$lines" != "$5" ]]; then fail "$1" "$lines lines about the old name, expected $5"
  else echo "ok   $1 -> $3"; fi
}

stack_case() { # what stack.env|- brand product-name lines [NAME=value...]; -: no stack.env yet
  local what="stack.sh, $1" env_text="$2" brand="$3" name="$4" lines="$5"
  shift 5
  rm -rf "$tmp/stack"
  if [[ "$env_text" != - ]]; then
    mkdir -p "$tmp/stack/config"
    printf '%s\n' "$env_text" >"$tmp/stack/config/stack.env"
  fi
  if run_build stack.sh "$@"; then expect "$what" "$tmp/stack/app.next" "$brand" "$name" "$lines"; else fail "$what" "the build stopped"; fi
}

phone_case() { # what brand product-name lines [NAME=value...]
  local what="phone-deploy.sh, $1" brand="$2" name="$3" lines="$4"
  shift 4
  rm -rf "$tmp/phone"
  if run_build phone-deploy.sh "$@"; then expect "$what" "$tmp/phone/app" "$brand" "$name" "$lines"; else fail "$what" "the build stopped"; fi
}

stack_case "new stack.env from the sample" - home Restock 0
stack_case "unset" "STACK_PORT=8480" home Restock 0
stack_case "empty" "CHECKME_BRAND=" home Restock 0
stack_case "home" "CHECKME_BRAND=home" home Restock 0
stack_case "domako" "CHECKME_BRAND=domako" home Restock 1
stack_case "domako in the environment" "CHECKME_BRAND=default" home Restock 1 CHECKME_BRAND=domako
stack_case "default" "CHECKME_BRAND=default" default Check-me 0

phone_case "unset" home Restock 0
phone_case "empty" home Restock 0 CHECKME_BRAND=
phone_case "home" home Restock 0 CHECKME_BRAND=home
phone_case "domako" home Restock 1 CHECKME_BRAND=domako
phone_case "default" default Check-me 0 CHECKME_BRAND=default

# A name without a folder still stops the build and the message names it.
for script in stack.sh phone-deploy.sh; do
  rm -rf "$tmp/stack" "$tmp/phone"
  if run_build "$script" CHECKME_BRAND=nope; then fail "$script, nope" "the build did not stop"
  elif ! grep -q 'brand.*nope' "$tmp/out"; then fail "$script, nope" "the message does not name the brand"
  else echo "ok   $script, nope -> refused"; fi
done

[[ $failed == 0 ]] || exit 1
echo "stack brand tests: OK"
