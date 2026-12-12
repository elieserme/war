#!/bin/bash
# The package of the Mac App Store (docs/12 §11), from the decisao.app of bundle.sh, on macOS:
#
#   APP_IDENTITY="Apple Distribution: ..." INSTALLER_IDENTITY="3rd Party Mac Developer Installer: ..." \
#   TEAM_ID=ABCDE12345 PROFILE=decisao.provisionprofile \
#   desktop/packaging/macos/appstore.sh <decisao.app> <out.pkg>
#
# The identities are certificates in a keychain of this Mac (the CI imports them); PROFILE is the
# provisioning profile "Mac App Store" of net.decisao.desktop. The app goes into the sandbox
# (entitlements.plist), each piece of code inside it is signed, then the app with the entitlements,
# and productbuild wraps it in the signed .pkg that App Store Connect takes.
set -euo pipefail
app=$1
pkg=$2
here=$(cd "$(dirname "$0")" && pwd)
: "${APP_IDENTITY:?}" "${INSTALLER_IDENTITY:?}" "${TEAM_ID:?}" "${PROFILE:?}"

# createdump (the crash dumps of .NET) is a second executable the sandbox would need to inherit: out
rm -f "$app/Contents/MacOS/createdump"
cp "$PROFILE" "$app/Contents/embedded.provisionprofile"
entitlements=$(mktemp)
sed "s/{TEAM_ID}/$TEAM_ID/g" "$here/entitlements.plist" > "$entitlements"

# The libraries and the assemblies first (inside out), without entitlements; then the app
find "$app/Contents/MacOS" -type f ! -name decisao -print0 |
  xargs -0 codesign --force --timestamp=none --sign "$APP_IDENTITY"
codesign --force --timestamp=none --sign "$APP_IDENTITY" --entitlements "$entitlements" "$app"
codesign --verify --deep --strict --verbose=2 "$app"
codesign --display --entitlements - "$app"

productbuild --component "$app" /Applications --sign "$INSTALLER_IDENTITY" "$pkg"
pkgutil --check-signature "$pkg"
echo "$pkg"
