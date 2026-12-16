#!/usr/bin/env bash
set -euo pipefail

cd build

case "$RUNTIME" in
    osx-arm64) arch=arm64;;
    osx-x64) arch=x86_64;;
    *) echo "Unknown runtime $RUNTIME"; exit 1;;
esac

rm -rf LiberCode.app
mkdir -p LiberCode.app/Contents/MacOS
mkdir -p LiberCode.app/Contents/Resources
cp -R LiberCode/ LiberCode.app/Contents/MacOS/
rm -rf LiberCode

rm -rf LiberCode.app/Contents/MacOS/*.dSYM LiberCode.app/Contents/MacOS/*.dsym LiberCode.app/Contents/MacOS/*.pdb LiberCode.app/Contents/MacOS/*.dbg

for lib in LiberCode.app/Contents/MacOS/*.dylib; do
    if [[ -f "$lib" ]] && [[ "$(lipo -archs "$lib")" == *" "* ]]; then
        lipo -thin "$arch" "$lib" -output "$lib.thin" && mv "$lib.thin" "$lib"
    fi
done

ICON_SOURCE="../src/LiberCode/Assets/Branding/app_icon_macos.png"
ICONSET_DIR="App.iconset"
rm -rf "$ICONSET_DIR"
mkdir -p "$ICONSET_DIR"
sips -z 16 16     "$ICON_SOURCE" --out "$ICONSET_DIR/icon_16x16.png" >/dev/null
sips -z 32 32     "$ICON_SOURCE" --out "$ICONSET_DIR/icon_16x16@2x.png" >/dev/null
sips -z 32 32     "$ICON_SOURCE" --out "$ICONSET_DIR/icon_32x32.png" >/dev/null
sips -z 64 64     "$ICON_SOURCE" --out "$ICONSET_DIR/icon_32x32@2x.png" >/dev/null
sips -z 128 128   "$ICON_SOURCE" --out "$ICONSET_DIR/icon_128x128.png" >/dev/null
sips -z 256 256   "$ICON_SOURCE" --out "$ICONSET_DIR/icon_128x128@2x.png" >/dev/null
sips -z 256 256   "$ICON_SOURCE" --out "$ICONSET_DIR/icon_256x256.png" >/dev/null
sips -z 512 512   "$ICON_SOURCE" --out "$ICONSET_DIR/icon_256x256@2x.png" >/dev/null
sips -z 512 512   "$ICON_SOURCE" --out "$ICONSET_DIR/icon_512x512.png" >/dev/null
sips -z 1024 1024 "$ICON_SOURCE" --out "$ICONSET_DIR/icon_512x512@2x.png" >/dev/null
iconutil -c icns "$ICONSET_DIR" -o LiberCode.app/Contents/Resources/App.icns
rm -rf "$ICONSET_DIR"
sed "s/LiberCode_VERSION/$VERSION/g" resources/app/App.plist > LiberCode.app/Contents/Info.plist
find resources/app -maxdepth 1 -type d -name "*.lproj" -exec cp -R {} LiberCode.app/Contents/Resources/ \;

sign_args=(--force --sign "${CODESIGN_IDENTITY:--}")
if [[ -n "${CODESIGN_IDENTITY:-}" ]]; then
    sign_args+=(--options runtime --timestamp)
fi
while IFS= read -r file; do
    if [[ "$file" != "LiberCode.app/Contents/MacOS/LiberCode" ]] && file -b "$file" | grep -q '^Mach-O'; then
        codesign "${sign_args[@]}" "$file"
    fi
done < <(find LiberCode.app/Contents -type f | awk '{ print gsub("/", "/"), $0 }' | sort -rn | cut -d' ' -f2-)
codesign "${sign_args[@]}" LiberCode.app
codesign --verify --deep --strict LiberCode.app

ditto -c -k --sequesterRsrc --keepParent LiberCode.app "LiberCode_$VERSION.$RUNTIME.zip"

DMG_NAME="LiberCode_$VERSION.$RUNTIME.dmg"
rm -f "$DMG_NAME"
DMG_SOURCE="$(mktemp -d "${TMPDIR:-/tmp}/libercode-dmg-source.XXXXXX")"
trap 'rm -rf "$DMG_SOURCE"' EXIT
mv "LiberCode.app" "$DMG_SOURCE/"
ln -s /Applications "$DMG_SOURCE/Applications"
DMG_SIZE_MB=$(( $(du -sm "$DMG_SOURCE" | awk '{print $1}') + 64 ))

hdiutil_attempt=1
hdiutil_max_attempts=5
while true; do
    rm -f "$DMG_NAME"
    if hdiutil create -volname "LiberCode" -srcfolder "$DMG_SOURCE" -size "${DMG_SIZE_MB}m" -ov -format ULMO "$DMG_NAME"; then
        break
    fi
    if (( hdiutil_attempt >= hdiutil_max_attempts )); then
        echo "hdiutil create failed after $hdiutil_max_attempts attempts" >&2
        exit 1
    fi
    echo "hdiutil create failed (attempt $hdiutil_attempt/$hdiutil_max_attempts); retrying in $((hdiutil_attempt * 3))s..." >&2
    sleep $((hdiutil_attempt * 3))
    hdiutil_attempt=$((hdiutil_attempt + 1))
done
if [[ -n "${CODESIGN_IDENTITY:-}" ]]; then
    codesign --force --timestamp --sign "$CODESIGN_IDENTITY" "$DMG_NAME"
fi
