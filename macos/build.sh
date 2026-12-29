#!/bin/bash
# Construit Gaugee.app (Apple Silicon et Intel) et Gaugee-<version>.dmg. Demande Xcode.
set -euo pipefail
cd "$(dirname "$0")"
version=$(tr -d '[:space:]' < ../VERSION)
app=dist/Gaugee.app

swift build -c release --arch arm64 --arch x86_64
bin=$(swift build -c release --arch arm64 --arch x86_64 --show-bin-path)/Gaugee

rm -rf dist && mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" dist/icon.iconset
cp "$bin" "$app/Contents/MacOS/Gaugee"
sed "s/__VERSION__/$version/" Info.plist > "$app/Contents/Info.plist"
for size in 16 32 128 256; do
    sips -z $size $size icon.png --out "dist/icon.iconset/icon_${size}x${size}.png" > /dev/null
done
sips -z 32 32 icon.png --out dist/icon.iconset/icon_16x16@2x.png > /dev/null
sips -z 64 64 icon.png --out dist/icon.iconset/icon_32x32@2x.png > /dev/null
sips -z 256 256 icon.png --out dist/icon.iconset/icon_128x128@2x.png > /dev/null
iconutil -c icns dist/icon.iconset -o "$app/Contents/Resources/Gaugee.icns"

# Signature locale : sans compte développeur Apple, macOS demande une confirmation au premier lancement.
codesign --force --sign - "$app"
codesign --verify --strict "$app"

mkdir dist/dmg
cp -R "$app" dist/dmg/
ln -s /Applications dist/dmg/Applications
rm -f "Gaugee-$version.dmg"
hdiutil create -volname "Gaugee $version" -srcfolder dist/dmg -fs HFS+ -format UDZO "Gaugee-$version.dmg"
