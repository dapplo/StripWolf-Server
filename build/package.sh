#!/usr/bin/env bash
# Publishes the server with Native AOT for one runtime identifier and packs it into a standalone download:
#   build/package.sh <rid> [version] [output folder]
#   build/package.sh linux-x64 1.2.0 artifacts   ->  artifacts/stripwolf-server-1.2.0-linux-x64.tar.gz (+ .sha256)
# Native AOT compiles only for the operating system it runs on, so run it on a machine (or CI runner) of the target OS;
# the release workflow (.github/workflows/release.yml) runs it on one runner per platform.
# Prints the path of the archive on the last line (build/smoke-test.sh takes it); the unpacked folder stays next to it.
set -euo pipefail

rid="${1:?usage: build/package.sh <rid> [version] [output folder]}"
version="${2:-dev}"
out="${3:-artifacts}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
# Version strings come from tags or branch names: keep them file-name safe
safe_version="$(printf '%s' "$version" | tr -c 'A-Za-z0-9._-' '-')"
name="stripwolf-server-$safe_version-$rid"
mkdir -p "$out"
out="$(cd "$out" && pwd)"
stage="$out/$name"
rm -rf "$stage"

case "$rid" in
  win-*) exe="StripWolf.Server.exe" ;;
  *) exe="StripWolf.Server" ;;
esac

dotnet publish "$root/src/StripWolf.Server/StripWolf.Server.csproj" -c Release -r "$rid" -o "$stage" \
  -p:InformationalVersion="$version" -p:SourceRevisionId="${REVISION:-}" -p:BuildDate="${BUILD_DATE:-}" >&2

# Left behind by the Blazor client project; the server does not read it
rm -f "$stage/StripWolf.Server.Client.runtimeconfig.json"
cp "$root/LICENSE" "$root/THIRD-PARTY-NOTICES.md" "$stage/"
cp "$root/build/package/README.md" "$stage/README.md"
case "$rid" in win-*) cp "$root/build/package/StripWolf Helper.cmd" "$stage/" ;; esac

# Everything the server needs at runtime: the binary, SQLite and PDFium next to it, the browser client
test -x "$stage/$exe" || test -f "$stage/$exe"
test -d "$stage/wwwroot"
test -f "$stage/StripWolf.Server.staticwebassets.endpoints.json"
any_exists() { for file in "$@"; do [ -e "$file" ] && return 0; done; return 1; }
any_exists "$stage/libpdfium.so" "$stage/pdfium.dll" "$stage/libpdfium.dylib" || { echo "PDFium is missing in $stage" >&2; exit 1; }
any_exists "$stage/libe_sqlite3.so" "$stage/e_sqlite3.dll" "$stage/libe_sqlite3.dylib" || { echo "SQLite is missing in $stage" >&2; exit 1; }
# OCR of imprint pages (docs/ocr.md): the models, and ONNX Runtime (which has no build for Intel Macs)
test -f "$stage/ocr/PP-OCRv6_det_small_int8.onnx" && test -f "$stage/ocr/PP-OCRv6_rec_tiny.onnx" || { echo "The OCR models are missing in $stage" >&2; exit 1; }
if [ "$rid" != "osx-x64" ]; then
  any_exists "$stage/libonnxruntime.so" "$stage/onnxruntime.dll" "$stage/libonnxruntime.dylib" || { echo "ONNX Runtime is missing in $stage" >&2; exit 1; }
fi

# zip for Windows (Explorer opens it), tar.gz elsewhere (keeps the executable bit)
cd "$out"
case "$rid" in
  win-*)
    archive="$name.zip"
    rm -f "$archive"
    if command -v zip > /dev/null; then zip -qr9 "$archive" "$name"; else 7z a -tzip -mx=9 "$archive" "$name" > /dev/null; fi
    ;;
  *)
    archive="$name.tar.gz"
    tar -czf "$archive" "$name"
    ;;
esac
if command -v sha256sum > /dev/null; then sha256sum "$archive" > "$archive.sha256"; else shasum -a 256 "$archive" > "$archive.sha256"; fi
echo "Packed $out/$archive ($(du -h "$archive" | cut -f1); unpacked $(du -sh "$name" | cut -f1))" >&2
echo "$out/$archive"
