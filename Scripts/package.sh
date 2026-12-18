#!/bin/bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
BUILD="$ROOT/build"
DIST="$ROOT/dist"
PAYLOAD="$BUILD/pkg-root"
PKG_STAGE="$BUILD/pkg"
PKG_SCRIPTS="$BUILD/pkg-scripts"
APP="$BUILD/不压缩包.app"
VERSION="1.0.0"
OUT="$DIST/不压缩包-$VERSION.pkg"

bash "$ROOT/Scripts/build.sh"

rm -rf "$PAYLOAD" "$PKG_STAGE" "$PKG_SCRIPTS"
mkdir -p "$PAYLOAD/Applications" "$PKG_STAGE" "$PKG_SCRIPTS" "$DIST"
/usr/bin/ditto "$APP" "$PAYLOAD/Applications/不压缩包.app"
/usr/bin/xattr -cr "$PAYLOAD" >/dev/null 2>&1 || true
install -m 755 "$ROOT/Scripts/postinstall" "$PKG_SCRIPTS/postinstall"

/usr/bin/pkgbuild \
    --root "$PAYLOAD" \
    --identifier "com.benson.nocompress.pkg" \
    --version "$VERSION" \
    --scripts "$PKG_SCRIPTS" \
    --ownership recommended \
    --install-location "/" \
    "$PKG_STAGE/NoCompress.pkg"

/usr/bin/productbuild \
    --distribution "$ROOT/Resources/Installer/Distribution.xml" \
    --resources "$ROOT/Resources/Installer" \
    --package-path "$PKG_STAGE" \
    "$OUT"

/usr/sbin/pkgutil --check-signature "$OUT" || true
echo "安装包已生成：$OUT"
ls -lh "$OUT"
