#!/bin/sh
# Builds a macOS release: the universal Carrier.app packed by Velopack (update feed + packages for
# the "osx" channel) and a drag-to-Applications DMG. See docs/UPDATES.md.
#   apps/apple/build/pack.sh <version> [output-dir] [release-notes.md]
# Needs vpk (dotnet tool install -g vpk). The app is signed ad hoc, not notarized (D-020).
set -eu

VERSION="$1"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${2:-$ROOT/.build/releases}"
NOTES="${3:-}"
case "$OUT" in /*) ;; *) OUT="$PWD/$OUT" ;; esac
case "$NOTES" in ""|/*) ;; *) NOTES="$PWD/$NOTES" ;; esac

"$ROOT/build/make-app.sh" "$VERSION"

mkdir -p "$OUT"
set -- --packId CarrierMessenger --packVersion "$VERSION" --packTitle Carrier \
    --packDir "$ROOT/.build/Carrier.app" --mainExe Carrier --channel osx \
    --signAppIdentity - --signEntitlements "$ROOT/build/Carrier.entitlements" --noInst --outputDir "$OUT"
[ -n "$NOTES" ] && set -- "$@" --releaseNotes "$NOTES"
vpk pack "$@"

# The DMG holds the packed app (with UpdateMac and sq.version), so copies installed from it update
# themselves too.
STAGE="$(mktemp -d)"
ditto -x -k "$(ls "$OUT"/*osx*Portable.zip | head -1)" "$STAGE"
APP="$(find "$STAGE" -maxdepth 1 -name '*.app' | head -1)"
[ "$(basename "$APP")" = "Carrier.app" ] || mv "$APP" "$STAGE/Carrier.app"
ln -s /Applications "$STAGE/Applications"
DMG="$OUT/Carrier-$VERSION-macOS.dmg"
rm -f "$DMG"
hdiutil create -volname "Carrier $VERSION" -srcfolder "$STAGE" -fs HFS+ -format UDZO -ov "$DMG" > /dev/null
rm -rf "$STAGE"
echo "Packed $VERSION into $OUT"
ls -1 "$OUT"
