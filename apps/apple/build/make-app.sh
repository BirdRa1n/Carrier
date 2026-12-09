#!/bin/sh
# Builds Carrier.app as a universal binary (Apple silicon + Intel), macOS 14 or later.
#   apps/apple/build/make-app.sh [version]      e.g. 0.2.0-beta.1
# Output: apps/apple/.build/Carrier.app, signed ad hoc for local use.
# Release builds need a Developer ID signature and notarization (see apps/apple/README.md).
set -eu

cd "$(dirname "$0")/.."
VERSION="${1:-0.0.0-dev}"
BUILD="$(git rev-list --count HEAD 2>/dev/null || echo 1)"

ARCHS="--arch arm64 --arch x86_64"
swift build -c release $ARCHS --product Carrier
OUT="$(swift build -c release $ARCHS --product Carrier --show-bin-path)"
BIN="$OUT/Carrier"
APP=".build/Carrier.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN" "$APP/Contents/MacOS/Carrier"
# SwiftPM resource bundles, if any.
for bundle in "$OUT"/*.bundle; do
    [ -e "$bundle" ] && cp -R "$bundle" "$APP/Contents/Resources/"
done
cp build/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"
sed -e "s/__VERSION__/${VERSION%%-*}/" -e "s/__BUILD__/$BUILD/" -e "s/__FULLVERSION__/$VERSION/" build/Info.plist > "$APP/Contents/Info.plist"

codesign --force --sign - --options runtime --entitlements build/Carrier.entitlements "$APP"
lipo -info "$APP/Contents/MacOS/Carrier"
echo "Built $APP ($VERSION)"
