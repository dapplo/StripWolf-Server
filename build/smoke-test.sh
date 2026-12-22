#!/usr/bin/env bash
# Smoke test of a standalone package: unpacks it into a fresh folder, runs the PDFium self-check, starts the server with its
# defaults (data folder next to the binary, listening address) from another working directory, checks a few endpoints and stops it.
#   build/smoke-test.sh <package .tar.gz/.zip or unpacked folder> [port]
# Without a port the server's default (25600 on every interface) is used and checked; with one it listens on that port.
set -euo pipefail

package="${1:?usage: build/smoke-test.sh <package archive or folder> [port]}"
port="${2:-}"
work="$(mktemp -d "${TMPDIR:-/tmp}/stripwolf-smoke.XXXXXX")"
server_pid=""
cleanup() {
  if [ -n "$server_pid" ]; then kill "$server_pid" 2> /dev/null || true; wait "$server_pid" 2> /dev/null || true; fi
  # Git Bash on Windows: make sure the native process is gone before its folder is deleted
  if [ "${exe:-}" != "${exe%.exe}" ]; then taskkill //F //IM StripWolf.Server.exe > /dev/null 2>&1 || true; fi
  rm -rf "$work"
}
trap cleanup EXIT

case "$package" in
  *.tar.gz) tar -xzf "$package" -C "$work" ;;
  *.zip) if command -v unzip > /dev/null; then unzip -q "$package" -d "$work"; else 7z x -o"$work" "$package" > /dev/null; fi ;;
  *) cp -R "$package" "$work/" ;;
esac
dir="$(find "$work" -mindepth 1 -maxdepth 1 -type d | head -1)"
exe="$dir/StripWolf.Server"
[ -f "$exe.exe" ] && exe="$exe.exe"
echo "Package contents:"; ls -la "$dir"

echo "== self-check (PDFium renders a page, ImageSharp encodes it, ONNX Runtime loads the OCR models)"
"$exe" --self-check

echo "== helper mode starts (docs/helpers.md)"
"$exe" helper --help

echo "== start"
args=()
[ -n "$port" ] && args=(--urls "http://*:$port")
base="http://127.0.0.1:${port:-25600}"
mkdir -p "$work/cwd"
(cd "$work/cwd" && StripWolf__AdminEmail=smoke@example.org StripWolf__AdminPassword=smoke-test-password \
  StripWolf__ScanOnStartup=false exec "$exe" ${args[@]+"${args[@]}"}) > "$work/server.log" 2>&1 &
server_pid=$!

for _ in $(seq 1 60); do
  if curl -fsS "$base/health" > /dev/null 2>&1; then break; fi
  if ! kill -0 "$server_pid" 2> /dev/null; then cat "$work/server.log"; echo "The server exited" >&2; exit 1; fi
  sleep 1
done

fail() { echo "FAILED: $*" >&2; echo "--- server log" >&2; cat "$work/server.log" >&2; exit 1; }
status() { curl -s -o "$work/body" -w '%{http_code}' "$@"; }

[ "$(status "$base/health")" = 200 ] || fail "/health"
[ "$(status "$base/")" = 200 ] || fail "the browser client (index.html)"
grep -qi '<html' "$work/body" || fail "index.html is not HTML"
framework="$(grep -o '_framework/[A-Za-z0-9._-]*\.js' "$work/body" | head -1 || true)"
[ -z "$framework" ] || [ "$(status "$base/$framework")" = 200 ] || fail "static file $framework"
[ "$(status "$base/api/v1/libraries")" = 401 ] || fail "an API call without credentials must be refused (401)"
[ "$(status -u smoke@example.org:smoke-test-password "$base/api/v2/users/me")" = 200 ] || fail "signing in as the configured admin"
grep -q 'smoke@example.org' "$work/body" || fail "the signed-in user is not the configured admin"
[ "$(status -u smoke@example.org:smoke-test-password "$base/api/v1/libraries")" = 200 ] || fail "listing libraries"
[ -f "$dir/data/stripwolf.db" ] || fail "the data folder next to the binary ($dir/data)"
grep -q "${port:-25600}" "$work/server.log" || fail "the log does not name the listening port"
echo "--- server log"; cat "$work/server.log"
echo "Smoke test passed"
