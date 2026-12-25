#!/usr/bin/env bash
set -euo pipefail

VERSION="${1:-0.1.0}"
RID="${2:-linux-x64}"
PUBLISH_DIR="${3:?publish dir required}"
OUT_DIR="${4:-dist/release}"

mkdir -p "${OUT_DIR}"

STAGE="$(mktemp -d)"
trap 'rm -rf "${STAGE}"' EXIT

PKG_DIR="${STAGE}/CtrlShiftEsc-${VERSION}-${RID}"
mkdir -p "${PKG_DIR}"
cp -a "${PUBLISH_DIR}/." "${PKG_DIR}/"
find "${PKG_DIR}" -type f \( -name '*.pdb' -o -name '*.dbg' \) -delete
if [ -f "${PKG_DIR}/CtrlShiftEsc" ] && [ ! -f "${PKG_DIR}/ctrlshiftesc" ]; then
  ln -sf CtrlShiftEsc "${PKG_DIR}/ctrlshiftesc"
elif [ -f "${PKG_DIR}/CtrlShiftEsc.App" ] && [ ! -f "${PKG_DIR}/ctrlshiftesc" ]; then
  mv "${PKG_DIR}/CtrlShiftEsc.App" "${PKG_DIR}/ctrlshiftesc"
fi
chmod +x "${PKG_DIR}/CtrlShiftEsc" "${PKG_DIR}/ctrlshiftesc" 2>/dev/null || true

# Portable tar.gz
tar -C "${STAGE}" -czf "${OUT_DIR}/CtrlShiftEsc-${VERSION}-${RID}-portable.tar.gz" "CtrlShiftEsc-${VERSION}-${RID}"

# Native Debian .deb package (no external Ruby/fpm needed — uses standard dpkg-deb when available)
if command -v dpkg-deb >/dev/null 2>&1; then
  case "${RID}" in
    linux-x64)   DEB_ARCH="amd64" ;;
    linux-arm64) DEB_ARCH="arm64" ;;
    *)           DEB_ARCH="amd64" ;;
  esac
  DEB_ROOT="${STAGE}/deb"
  mkdir -p "${DEB_ROOT}/DEBIAN" \
           "${DEB_ROOT}/usr/lib/ctrlshiftesc" \
           "${DEB_ROOT}/usr/bin" \
           "${DEB_ROOT}/usr/share/applications"

  cp -a "${PKG_DIR}/." "${DEB_ROOT}/usr/lib/ctrlshiftesc/"
  ln -s /usr/lib/ctrlshiftesc/ctrlshiftesc "${DEB_ROOT}/usr/bin/ctrlshiftesc"

  cat > "${DEB_ROOT}/usr/share/applications/ctrlshiftesc.desktop" <<EOF
[Desktop Entry]
Name=CtrlShiftEsc
Comment=Cross-platform system monitor and task manager
Exec=/usr/bin/ctrlshiftesc
Terminal=false
Type=Application
Categories=System;Monitor;
EOF

  cat > "${DEB_ROOT}/DEBIAN/control" <<EOF
Package: ctrlshiftesc
Version: ${VERSION}
Section: utils
Priority: optional
Architecture: ${DEB_ARCH}
Depends: libx11-6, libice6, libsm6, libfontconfig1, libfreetype6
Maintainer: CtrlShiftEsc Contributors <noreply@github.com>
Description: Modern cross-platform desktop task manager
 CtrlShiftEsc is an open-source, high-performance desktop task manager
 powered by a Rust telemetry core and Avalonia Fluent 2 UI.
EOF

  dpkg-deb --build --root-owner-group "${DEB_ROOT}" "${OUT_DIR}/ctrlshiftesc_${VERSION}_${DEB_ARCH}.deb"
fi

ls -lh "${OUT_DIR}"
