#!/bin/bash
# Builds DinoPet.app into ./build (universal: Apple Silicon + Intel when possible).
set -euo pipefail
cd "$(dirname "$0")"

APP="build/DinoPet.app"
BIN="$APP/Contents/MacOS/DinoPet"
MIN_OS="13.0"

rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" build/obj

echo "▶ Swift 컴파일 중…"
built=()
for arch in arm64 x86_64; do
  if swiftc -O -swift-version 5 -target "$arch-apple-macos$MIN_OS" \
       -framework AppKit Sources/*.swift -o "build/obj/DinoPet-$arch" 2> "build/obj/err-$arch.log"; then
    built+=("build/obj/DinoPet-$arch")
  else
    echo "  ($arch 빌드 건너뜀: build/obj/err-$arch.log)"
  fi
done
if [ ${#built[@]} -eq 0 ]; then cat build/obj/err-*.log; exit 1; fi
lipo -create "${built[@]}" -output "$BIN"

echo "▶ 앱 아이콘 생성 중…"
ICONSET="build/obj/AppIcon.iconset"
rm -rf "$ICONSET"; mkdir -p "$ICONSET"
"$BIN" --export-icon build/obj/icon_1024.png
for s in 16 32 128 256 512; do
  sips -z $s $s build/obj/icon_1024.png --out "$ICONSET/icon_${s}x${s}.png" >/dev/null
  d=$((s * 2))
  sips -z $d $d build/obj/icon_1024.png --out "$ICONSET/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AppIcon.icns"

VERSION="$(tr -d '[:space:]' < VERSION)"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>DinoPet</string>
  <key>CFBundleDisplayName</key><string>DinoPet</string>
  <key>CFBundleIdentifier</key><string>com.nightwingcat.dinopet</string>
  <key>CFBundleExecutable</key><string>DinoPet</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSUIElement</key><true/>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSLocalNetworkUsageDescription</key><string>같은 와이파이에 있는 동료의 DinoPet을 찾고 메시지를 주고받으려면 로컬 네트워크 권한이 필요해요.</string>
  <key>NSAppleEventsUsageDescription</key><string>공룡이 앱을 열고 조작하려면 다른 앱을 제어할 권한이 필요해요.</string>
</dict>
</plist>
PLIST

codesign --force --deep --sign - "$APP" >/dev/null 2>&1 || true
echo "✅ 완료: $APP"
echo "   실행: open $APP   (설치: cp -R $APP /Applications/)"
