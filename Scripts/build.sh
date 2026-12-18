#!/bin/bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
BUILD="$ROOT/build"
OBJ="$BUILD/obj"
APP="$BUILD/不压缩包.app"
APPEX="$APP/Contents/PlugIns/NoCompressFinder.appex"
MIN_MACOS="13.0"

cd "$ROOT"
mkdir -p "$OBJ"
python3 "$ROOT/Scripts/make_icon.py"

for ARCH in arm64 x86_64; do
  echo "编译主程序 ($ARCH)…"
  swiftc -O -swift-version 5 -target "${ARCH}-apple-macos${MIN_MACOS}" \
    -framework Cocoa -framework SwiftUI -lz \
    "$ROOT"/Sources/*.swift \
    -o "$OBJ/不压缩包-$ARCH"

  echo "编译 Finder 扩展 ($ARCH)…"
  swiftc -O -swift-version 5 -target "${ARCH}-apple-macos${MIN_MACOS}" \
    -module-name NoCompressFinder \
    -framework Cocoa -framework FinderSync \
    -Xlinker -e -Xlinker _NSExtensionMain \
    "$ROOT/FinderExtension/FinderExtension.swift" \
    -o "$OBJ/NoCompressFinder-$ARCH"
done

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" \
         "$APPEX/Contents/MacOS"

lipo -create "$OBJ/不压缩包-arm64" "$OBJ/不压缩包-x86_64" \
  -output "$APP/Contents/MacOS/不压缩包"
lipo -create "$OBJ/NoCompressFinder-arm64" "$OBJ/NoCompressFinder-x86_64" \
  -output "$APPEX/Contents/MacOS/NoCompressFinder"
chmod 755 "$APP/Contents/MacOS/不压缩包" "$APPEX/Contents/MacOS/NoCompressFinder"

cp "$ROOT/Resources/Info.plist" "$APP/Contents/Info.plist"
cp "$ROOT/Resources/AppIcon.icns" "$APP/Contents/Resources/AppIcon.icns"
cp "$ROOT/Resources/FinderExtension-Info.plist" "$APPEX/Contents/Info.plist"

plutil -lint "$APP/Contents/Info.plist"
plutil -lint "$APPEX/Contents/Info.plist"

# Ad-hoc signatures are enough for a locally built package. Public distribution
# needs the recipient to allow the unsigned/not-notarized installer once.
codesign --force --sign - --timestamp=none \
  --entitlements "$ROOT/Resources/FinderExtension.entitlements" \
  "$APPEX"
codesign --force --sign - --timestamp=none "$APP"

codesign --verify --deep --strict --verbose=2 "$APP"
echo "构建完成：$APP"
lipo -archs "$APP/Contents/MacOS/不压缩包"
