#!/bin/sh
# Builds build/Clauntrol.app with the command-line tools only (full Xcode not required).
set -e
cd "$(dirname "$0")/.."
swift build -c release
APP="build/Clauntrol.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS"
cp .build/release/Clauntrol "$APP/Contents/MacOS/Clauntrol"
cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Clauntrol</string>
  <key>CFBundleDisplayName</key><string>Clauntrol</string>
  <key>CFBundleIdentifier</key><string>com.less-work.clauntrol</string>
  <key>CFBundleExecutable</key><string>Clauntrol</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>1.0</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>LSUIElement</key><true/>
</dict>
</plist>
PLIST
codesign --force --sign - "$APP"
echo "Built $APP"
