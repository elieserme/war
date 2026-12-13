#!/bin/bash
# decisao.app from the output of dotnet publish (docs/12 §11), on macOS (sips, iconutil, codesign, ditto):
#
#   desktop/packaging/macos/bundle.sh <version> <publish dir> <out dir> <arch>
#
# Writes <out dir>/decisao.app, signed ad hoc (Apple Silicon runs no unsigned code), and
# <out dir>/decisao-<version>-macos-<arch>.zip to try it on a Mac (right click, Open: it is not
# notarized). The package of the Mac App Store comes from this app, by appstore.sh.
set -euo pipefail
version=$1
publish=$2
out=$3
arch=$4
here=$(cd "$(dirname "$0")" && pwd)

app="$out/decisao.app"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp -R "$publish"/. "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/decisao"
sed "s/{VERSION}/$version/g" "$here/Info.plist" > "$app/Contents/Info.plist"

# The icon: every size of the iconset, from the 1024 px one (docs/branding/app-icons.mjs)
iconset=$(mktemp -d)/decisao.iconset
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  sips -z $size $size "$here/icon-1024.png" --out "$iconset/icon_${size}x${size}.png" > /dev/null
  sips -z $((size * 2)) $((size * 2)) "$here/icon-1024.png" --out "$iconset/icon_${size}x${size}@2x.png" > /dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/decisao.icns"

codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

ditto -c -k --keepParent "$app" "$out/decisao-$version-macos-$arch.zip"
echo "$out/decisao-$version-macos-$arch.zip"
