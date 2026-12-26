#!/usr/bin/env bash
set -euo pipefail

# Packages a published macOS .NET + Rust directory into CtrlShiftEsc.app and a compressed .dmg.
# Note: Code signing & notarization require a Developer ID Application certificate; when
# CODESIGN_IDENTITY is unset, the bundle is ad-hoc signed and clearly logged as unsigned/unnotarized.

VERSION="${1:-0.1.0}"
RID="${2:-osx-arm64}"
PUBLISH_DIR="${3:?publish dir required}"
OUT_DIR="${4:-dist/release}"

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
APP_NAME="CtrlShiftEsc.app"
STAGE_DIR="$(mktemp -d)"
trap 'rm -rf "${STAGE_DIR}"' EXIT

APP_DIR="${STAGE_DIR}/${APP_NAME}"
mkdir -p "${APP_DIR}/Contents/MacOS" "${APP_DIR}/Contents/Resources" "${OUT_DIR}"

cp -a "${PUBLISH_DIR}/." "${APP_DIR}/Contents/MacOS/"
if [ -f "${REPO_ROOT}/src/CtrlShiftEsc.App/Assets/CtrlShiftEsc.icns" ]; then
  cp "${REPO_ROOT}/src/CtrlShiftEsc.App/Assets/CtrlShiftEsc.icns" "${APP_DIR}/Contents/Resources/CtrlShiftEsc.icns"
fi
# Strip debug symbols not meant for release .app bundles (also avoids unsigned subcomponent errors in codesign)
find "${APP_DIR}/Contents/MacOS" -type f -name "*.pdb" -delete

# Normalize executable name if assembly output differed
if [ -f "${APP_DIR}/Contents/MacOS/CtrlShiftEsc.App" ] && [ ! -f "${APP_DIR}/Contents/MacOS/CtrlShiftEsc" ]; then
  mv "${APP_DIR}/Contents/MacOS/CtrlShiftEsc.App" "${APP_DIR}/Contents/MacOS/CtrlShiftEsc"
fi
chmod +x "${APP_DIR}/Contents/MacOS/CtrlShiftEsc"

cat > "${APP_DIR}/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleExecutable</key>
  <string>CtrlShiftEsc</string>
  <key>CFBundleIconFile</key>
  <string>CtrlShiftEsc.icns</string>
  <key>CFBundleIdentifier</key>
  <string>io.github.karanocave.ctrlshiftesc</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>CFBundleName</key>
  <string>CtrlShiftEsc</string>
  <key>CFBundleDisplayName</key>
  <string>CtrlShiftEsc</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${VERSION}</string>
  <key>CFBundleVersion</key>
  <string>${VERSION}</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>NSSupportsAutomaticGraphicsSwitching</key>
  <true/>
</dict>
</plist>
EOF

# Bottom-up signing (never `codesign --deep`): macOS codesign treats all files in Contents/MacOS/
# as code subcomponents, so sign every nested file before the main executable and outer .app bundle.
SIGN_ID="${CODESIGN_IDENTITY:--}"
if [ "${SIGN_ID}" = "-" ]; then
  echo "INFO: CODESIGN_IDENTITY not set — applying ad-hoc signature (not notarized for Gatekeeper)."
  # Strip any pre-existing upstream CMS timestamps (e.g. .NET runtime dylibs) before ad-hoc signing
  # to avoid macOS 15 codesign's "timestamps differ by N seconds" rejection on upstream signatures.
  while IFS= read -r -d '' f; do
    codesign --remove-signature "$f" 2>/dev/null || true
  done < <(find "${APP_DIR}/Contents/MacOS" -type f -name "*.dylib" -print0)
  find "${APP_DIR}/Contents/MacOS" -type f ! -name "CtrlShiftEsc" -exec codesign --force --timestamp=none --sign - {} +
  codesign --force --timestamp=none --sign - "${APP_DIR}/Contents/MacOS/CtrlShiftEsc"
  codesign --force --timestamp=none --sign - "${APP_DIR}"
else
  find "${APP_DIR}/Contents/MacOS" -type f ! -name "CtrlShiftEsc" -exec codesign --force --options runtime --timestamp --sign "${SIGN_ID}" {} +
  codesign --force --options runtime --timestamp --sign "${SIGN_ID}" "${APP_DIR}/Contents/MacOS/CtrlShiftEsc"
  codesign --force --options runtime --timestamp --sign "${SIGN_ID}" "${APP_DIR}"
fi

# Preserve .app tarball and build compressed .dmg
tar -C "${STAGE_DIR}" -czf "${OUT_DIR}/CtrlShiftEsc-${VERSION}-${RID}.app.tar.gz" "${APP_NAME}"

DMG_STAGE="${STAGE_DIR}/dmg-root"
mkdir -p "${DMG_STAGE}"
cp -a "${APP_DIR}" "${DMG_STAGE}/"
ln -s /Applications "${DMG_STAGE}/Applications"

DMG_PATH="${OUT_DIR}/CtrlShiftEsc-${VERSION}-${RID}.dmg"
rm -f "${DMG_PATH}"
hdiutil create -volname "CtrlShiftEsc ${VERSION}" \
  -srcfolder "${DMG_STAGE}" \
  -ov -format UDZO \
  "${DMG_PATH}"

echo "Built macOS artifacts:"
ls -lh "${OUT_DIR}/CtrlShiftEsc-${VERSION}-${RID}."*
