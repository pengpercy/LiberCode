#!/usr/bin/env bash
set -euo pipefail

arch=
appimage_arch=
target=
case "$RUNTIME" in
    linux-x64)
        arch=amd64
        appimage_arch=x86_64
        target=x86_64;;
    linux-arm64)
        arch=arm64
        appimage_arch=aarch64
        target=aarch64;;
    *)
        echo "Unknown runtime $RUNTIME"
        exit 1;;
esac

host_arch=$(uname -m)
case "$host_arch" in
    x86_64|aarch64) ;;
    *) echo "Unsupported packaging host architecture: $host_arch"; exit 1;;
esac
APPIMAGETOOL_URL="https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-$host_arch.AppImage"

cd build

ICON_SOURCE="../src/LiberCode/Assets/Branding/app_icon.png"
ICON_OUT="resources/_common/icons/LiberCode.png"
mkdir -p "resources/_common/icons"

if [[ -f "$ICON_SOURCE" ]]; then
    if command -v ffmpeg >/dev/null 2>&1; then
        ffmpeg -y -hide_banner -loglevel error -i "$ICON_SOURCE" -vf "scale=256:256:flags=lanczos" -frames:v 1 "$ICON_OUT"
    else
        cp "$ICON_SOURCE" "$ICON_OUT"
    fi
fi

if [[ ! -f "appimagetool" ]]; then
    curl -fL -o appimagetool "$APPIMAGETOOL_URL"
    chmod +x appimagetool
fi

rm -f LiberCode/*.dbg
chmod +x LiberCode/LiberCode

rm -rf LiberCode.AppDir
mkdir -p LiberCode.AppDir/opt LiberCode.AppDir/usr/share/metainfo LiberCode.AppDir/usr/share/applications
cp -r LiberCode LiberCode.AppDir/opt/LiberCode
desktop-file-install resources/_common/applications/LiberCode.desktop --dir LiberCode.AppDir/usr/share/applications \
    --set-icon dev.libercode.app --set-key=Exec --set-value=AppRun
mv LiberCode.AppDir/usr/share/applications/{LiberCode,dev.libercode.app}.desktop
cp resources/_common/icons/LiberCode.png LiberCode.AppDir/dev.libercode.app.png
ln -rsf LiberCode.AppDir/opt/LiberCode/LiberCode LiberCode.AppDir/AppRun
ln -rsf LiberCode.AppDir/usr/share/applications/dev.libercode.app.desktop LiberCode.AppDir
cp resources/appimage/LiberCode.appdata.xml LiberCode.AppDir/usr/share/metainfo/dev.libercode.app.appdata.xml

chmod -R a+rX LiberCode.AppDir
ARCH="$appimage_arch" ./appimagetool -v LiberCode.AppDir "LiberCode-$VERSION.linux.$appimage_arch.AppImage"

rm -rf resources/deb/opt resources/deb/usr
mkdir -p resources/deb/opt/LiberCode resources/deb/usr/bin resources/deb/usr/share/applications resources/deb/usr/share/icons
cp -a LiberCode/. resources/deb/opt/LiberCode/
ln -rsf resources/deb/opt/LiberCode/LiberCode resources/deb/usr/bin
cp -r resources/_common/applications resources/deb/usr/share
cp -r resources/_common/icons resources/deb/usr/share

installed_size=$(du -sk resources/deb | cut -f1)
sed -i -e "s/^Version:.*/Version: $VERSION/" \
    -e "s/^Architecture:.*/Architecture: $arch/" \
    -e "s/^Installed-Size:.*/Installed-Size: $installed_size/" \
    resources/deb/DEBIAN/control

dpkg-deb -Zxz --root-owner-group --build resources/deb "LiberCode_$VERSION-1_$arch.deb"

rpmbuild -bb --target="$target" resources/rpm/SPECS/build.spec --define "_topdir $(pwd)/resources/rpm" --define "_version $VERSION"
mv "resources/rpm/RPMS/$target/LiberCode-$VERSION-1.$target.rpm" ./
