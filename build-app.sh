#!/bin/bash
# Builds the self-contained .NET conversion engine and the SwiftUI front end,
# then assembles them into a double-clickable Haiola.app bundle.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
CLI_DIR="$ROOT/HaiolaEngineCli"
MAC_DIR="$ROOT/HaiolaMac"
APP="$ROOT/dist/Haiola.app"

echo "==> Publishing self-contained conversion engine (osx-x64)"
rm -rf "$CLI_DIR/publish"
dotnet publish "$CLI_DIR/HaiolaEngineCli.csproj" \
    -c Release -r osx-x64 --self-contained true \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
    -o "$CLI_DIR/publish"

echo "==> Building SwiftUI app"
(cd "$MAC_DIR" && swift build -c release)
SWIFT_BIN="$MAC_DIR/.build/release/HaiolaMac"

echo "==> Assembling Haiola.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources/engine"
cp "$MAC_DIR/Resources/Info.plist" "$APP/Contents/Info.plist"
cp "$SWIFT_BIN" "$APP/Contents/MacOS/HaiolaMac"
cp "$CLI_DIR/publish/haiola-convert" "$APP/Contents/Resources/engine/haiola-convert"
cp "$CLI_DIR/publish/"*.xml "$CLI_DIR/publish/"*.xsd "$CLI_DIR/publish/"*.css "$CLI_DIR/publish/"*.txt "$APP/Contents/Resources/engine/"
chmod +x "$APP/Contents/MacOS/HaiolaMac" "$APP/Contents/Resources/engine/haiola-convert"

echo "==> Ad-hoc code signing"
codesign --force --deep --sign - "$APP"

echo "==> Done: $APP"
