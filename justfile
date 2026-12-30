set shell := ["bash", "-euo", "pipefail", "-c"]
set windows-shell := ["pwsh", "-NoLogo", "-NoProfile", "-Command"]

dotnet := env("DOTNET", "dotnet")
config := env("CONFIGURATION", "Release")
default_rid := if os() == "macos" { if arch() == "aarch64" { "osx-arm64" } else { "osx-x64" } } else if os() == "windows" { if arch() == "aarch64" { "win-arm64" } else { "win-x64" } } else if arch() == "aarch64" { "linux-arm64" } else { "linux-x64" }
default_target := if os() == "macos" { if arch() == "aarch64" { "aarch64-apple-darwin" } else { "x86_64-apple-darwin" } } else if os() == "windows" { if arch() == "aarch64" { "aarch64-pc-windows-msvc" } else { "x86_64-pc-windows-msvc" } } else if arch() == "aarch64" { "aarch64-unknown-linux-gnu" } else { "x86_64-unknown-linux-gnu" }
default_lib := if os() == "macos" { "libctrlshiftesc_core.dylib" } else if os() == "windows" { "ctrlshiftesc_core.dll" } else { "libctrlshiftesc_core.so" }
exe_ext := if os() == "windows" { ".exe" } else { "" }

# List available recipes
default:
    @just --list --unsorted

# Format justfile, Rust workspace, and .NET solution
[group('lint')]
fmt:
    just --unstable --fmt
    cargo fmt --manifest-path core/Cargo.toml --all
    {{ dotnet }} format whitespace CtrlShiftEsc.sln

# Verify formatting across justfile, Rust, and .NET without modifying files
[group('lint')]
fmt-check:
    just --unstable --fmt --check
    cargo fmt --manifest-path core/Cargo.toml --all -- --check
    {{ dotnet }} format whitespace CtrlShiftEsc.sln --verify-no-changes

# Run strict Rust Clippy on the host target
[group('lint')]
[working-directory('core')]
clippy-host:
    cargo clippy --workspace --all-targets -- -D warnings

# Run strict Rust Clippy for a specific Rust target triple
[group('lint')]
[working-directory('core')]
clippy target=default_target:
    cargo clippy --workspace --all-targets --target {{ target }} -- -D warnings

# Cross-check Windows x64 Rust code with Clippy from macOS/Linux
[group('lint')]
[working-directory('core')]
clippy-win:
    cargo clippy --workspace --all-targets --target x86_64-pc-windows-msvc -- -D warnings

# Enforce MIT-compatible licenses, crate bans, and Rust security advisories
[group('lint')]
[working-directory('core')]
deny:
    cargo deny --config deny.toml check licenses advisories bans sources

# Restore .NET NuGet dependencies (also enforces MSBuild NuGetAudit)
[group('build')]
restore-dotnet:
    {{ dotnet }} restore CtrlShiftEsc.sln

# Report vulnerable direct and transitive NuGet packages
[group('lint')]
audit-dotnet: restore-dotnet
    {{ dotnet }} list CtrlShiftEsc.sln package --vulnerable --include-transitive

# Run all static lint, formatting, and license/advisory checks
[group('lint')]
lint: restore-dotnet fmt-check clippy-host deny audit-dotnet

# Install Linux build and Avalonia runtime system libraries (Debian/Ubuntu)
[group('setup')]
[linux]
install-linux-deps:
    sudo apt-get update
    sudo apt-get install -y --no-install-recommends pkg-config libssl-dev libdbus-1-dev libx11-6 libice6 libsm6 libfontconfig1 libfreetype6

# Build release Rust FFI library and cse-cli for a target triple
[group('build')]
[working-directory('core')]
build-rust target=default_target:
    cargo build --release --target {{ target }} -p ctrlshiftesc-ffi -p cse-cli

# Stage compiled native FFI library into Managed runtimes/<rid>/native/
[group('build')]
[unix]
stage rid=default_rid target=default_target lib=default_lib:
    mkdir -p "src/CtrlShiftEsc.Managed/runtimes/{{ rid }}/native"
    cp "core/target/{{ target }}/release/{{ lib }}" "src/CtrlShiftEsc.Managed/runtimes/{{ rid }}/native/"

# Stage compiled native FFI library into Managed runtimes/<rid>/native/
[group('build')]
[windows]
stage rid=default_rid target=default_target lib=default_lib:
    New-Item -ItemType Directory -Force -Path "src/CtrlShiftEsc.Managed/runtimes/{{ rid }}/native" | Out-Null
    Copy-Item -Force "core/target/{{ target }}/release/{{ lib }}" "src/CtrlShiftEsc.Managed/runtimes/{{ rid }}/native/"

# Build the .NET solution
[group('build')]
build-dotnet:
    {{ dotnet }} build CtrlShiftEsc.sln -c {{ config }}

# Build Rust FFI, stage native library, and build the .NET solution
[group('build')]
build rid=default_rid target=default_target lib=default_lib: (build-rust target) (stage rid target lib) build-dotnet

# Build and launch the Avalonia desktop application natively
[group('dev')]
run rid=default_rid target=default_target lib=default_lib: (build-rust target) (stage rid target lib)
    {{ dotnet }} run --project src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c {{ config }}

# Run Rust core, platform, FFI, and CLI unit/integration tests
[group('test')]
[working-directory('core')]
test-rust target=default_target:
    cargo test --workspace --target {{ target }}

# Run live cse-cli smoke checks (capabilities, info, snapshot)
[group('test')]
smoke-cli target=default_target:
    ./core/target/{{ target }}/release/cse-cli{{ exe_ext }} capabilities
    ./core/target/{{ target }}/release/cse-cli{{ exe_ext }} info
    ./core/target/{{ target }}/release/cse-cli{{ exe_ext }} snapshot --top 5

# Run .NET FFI and Avalonia Headless tests (assumes build-dotnet already ran)
[group('test')]
test-dotnet:
    {{ dotnet }} test CtrlShiftEsc.sln -c {{ config }} --no-build --logger "trx;LogFileName=test-results.trx"

# Run .NET tests with verbose console output (ideal for containers and local debugging)
[group('test')]
test-dotnet-verbose:
    {{ dotnet }} test CtrlShiftEsc.sln -c {{ config }} --no-build --logger "console;verbosity=normal"

# Run Rust + FFI + Avalonia Headless test suite end-to-end
[group('test')]
test rid=default_rid target=default_target lib=default_lib: (build-rust target) (test-rust target) (stage rid target lib) build-dotnet test-dotnet

# Benchmark steady-state Rust Core telemetry collection via cse-cli
[group('test')]
bench iterations="50" interval_ms="100" target=default_target: (build-rust target)
    ./core/target/{{ target }}/release/cse-cli{{ exe_ext }} bench --iterations {{ iterations }} --interval-ms {{ interval_ms }}

# Regenerate deterministic documentation screenshots via Avalonia Headless Skia
[group('dev')]
[unix]
screenshots out_dir="docs/assets/screenshots" rid=default_rid target=default_target lib=default_lib: (build rid target lib)
    CSE_EXPORT_DOCS_SCREENSHOTS="{{ justfile_directory() }}/{{ out_dir }}" {{ dotnet }} test tests/gui/CtrlShiftEsc.UI.Tests/CtrlShiftEsc.UI.Tests.csproj -c {{ config }} --no-build --filter "FullyQualifiedName~HeadlessVisualRegressionTests"

# Run the complete local/CI build, lint, CLI smoke, and test pipeline
[group('test')]
ci rid=default_rid target=default_target lib=default_lib: (clippy target) (build-rust target) (test-rust target) (smoke-cli target) (stage rid target lib) build-dotnet test-dotnet

# Run reproducible Linux build, test, and Xvfb smoke suite in a non-privileged Docker container
[group('test')]
[unix]
docker-test platform="linux/arm64":
    #!/usr/bin/env bash
    set -euo pipefail
    PLATFORM="{{ platform }}"
    IMAGE_TAG="ctrlshiftesc-linux-test:${PLATFORM//\//-}"
    echo "==> Building Docker test image (${IMAGE_TAG}) for ${PLATFORM}"
    docker build --platform "${PLATFORM}" -t "${IMAGE_TAG}" -f docker/Dockerfile.linux-test docker
    echo "==> Running full Linux suite in non-privileged container (${PLATFORM})"
    docker run --rm --platform "${PLATFORM}" \
      -v "{{ justfile_directory() }}:/src:ro" \
      "${IMAGE_TAG}" \
      bash -euo pipefail -c '
        mkdir -p /workspace/repo
        tar --exclude=./core/target --exclude="*/bin" --exclude="*/obj" --exclude=./.git -cf - -C /src . | tar -xf - -C /workspace/repo
        cd /workspace/repo
        uname -a && rustc --version && dotnet --version && just --version
        just restore-dotnet
        just fmt-check
        just clippy
        just build-rust
        just test-rust
        just smoke-cli
        just bench 5
        just stage
        just build-dotnet
        just test-dotnet-verbose
        echo "--- Xvfb desktop binary smoke launch ---"
        timeout 4s xvfb-run -a dotnet run --project src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c Release --no-build -- --smoke-exit-ms 1500 || {
          rc=$?
          if [ "$rc" -ne 0 ] && [ "$rc" -ne 124 ]; then exit "$rc"; fi
        }
        echo "=== Linux container test suite PASSED ($(uname -m)) ==="
      '

# Verify tag version matches core/Cargo.toml, Directory.Build.props, and CHANGELOG.md
[group('release')]
[unix]
verify-version tag:
    #!/usr/bin/env bash
    set -euo pipefail
    TAG="{{ tag }}"
    if [[ ! "${TAG}" =~ ^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]; then
      echo "ERROR: Release tag '${TAG}' must match vX.Y.Z (optional SemVer pre-release)." >&2
      exit 1
    fi
    VERSION="${TAG#v}"
    CARGO_VER="$(awk -F'"' '/^\[workspace\.package\]/{in_pkg=1; next} /^\[/{in_pkg=0} in_pkg && /^version = /{print $2; exit}' core/Cargo.toml)"
    DOTNET_VER="$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' Directory.Build.props | head -n 1)"
    echo "Tag version:    ${VERSION}"
    echo "Cargo.toml:     ${CARGO_VER}"
    echo "Build.props:    ${DOTNET_VER}"
    if [ "${CARGO_VER}" != "${VERSION}" ]; then
      echo "ERROR: core/Cargo.toml version (${CARGO_VER}) != tag version (${VERSION})" >&2
      exit 1
    fi
    if [ "${DOTNET_VER}" != "${VERSION}" ]; then
      echo "ERROR: Directory.Build.props Version (${DOTNET_VER}) != tag version (${VERSION})" >&2
      exit 1
    fi
    if [ -f .release-please-manifest.json ]; then
      MANIFEST_VER="$(sed -n 's/.*"\." *: *"\([^"]*\)".*/\1/p' .release-please-manifest.json | head -n 1)"
      echo "RP manifest:    ${MANIFEST_VER}"
      if [ "${MANIFEST_VER}" != "${VERSION}" ]; then
        echo "ERROR: .release-please-manifest.json version (${MANIFEST_VER}) != tag version (${VERSION})" >&2
        exit 1
      fi
    fi
    VERSION_RE="${VERSION//./\\.}"
    if ! grep -Eq "^## (\[${VERSION_RE}\]|${VERSION_RE}([^0-9A-Za-z.-]|$))" CHANGELOG.md; then
      echo "ERROR: CHANGELOG.md is missing section for '${VERSION}'" >&2
      exit 1
    fi
    echo "Version metadata verified cleanly for ${TAG}."

# Publish self-contained, trimmed, ReadyToRun .NET desktop app for a Unix target RID
[group('release')]
[unix]
publish version rid=default_rid out_dir="":
    {{ dotnet }} publish src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c {{ config }} -r {{ rid }} --self-contained true -p:PublishSingleFile=false -p:PublishReadyToRun=true -p:PublishTrimmed=true -p:TrimMode=partial -p:Version={{ version }} -o "{{ if out_dir == "" { "dist/publish-" + rid } else { out_dir } }}"

# Publish single-file, trimmed, ReadyToRun Windows .exe (uncompressed for OS mmap cold-start speed)
[group('release')]
[windows]
publish version rid=default_rid out_dir="":
    {{ dotnet }} publish src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c {{ config }} -r {{ rid }} --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=true -p:PublishTrimmed=true -p:TrimMode=partial -p:Version={{ version }} -o "{{ if out_dir == "" { "dist/publish-" + rid } else { out_dir } }}"

# Compile macOS Liquid Glass icon bundle (assets/icons/CtrlShiftEsc.icon) with Xcode actool
[group('dev')]
[macos]
compile-icon:
    #!/usr/bin/env bash
    set -euo pipefail
    REPO_ROOT="{{ justfile_directory() }}"
    OUT_DIR="${REPO_ROOT}/src/CtrlShiftEsc.App/Assets"
    TMP_PLIST="$(mktemp)"
    trap 'rm -f "${TMP_PLIST}"' EXIT
    xcrun actool "${REPO_ROOT}/assets/icons/CtrlShiftEsc.icon" \
      --compile "${OUT_DIR}" \
      --output-format human-readable-text \
      --notices --warnings --errors \
      --output-partial-info-plist "${TMP_PLIST}" \
      --app-icon CtrlShiftEsc \
      --include-all-app-icons \
      --enable-on-demand-resources NO \
      --development-region en \
      --target-device mac \
      --minimum-deployment-target 13.0 \
      --platform macosx
    ls -lh "${OUT_DIR}/Assets.car" "${OUT_DIR}/CtrlShiftEsc.icns"

# Package macOS release artifact (compressed .dmg only, bottom-up codesign + Liquid Glass Assets.car)
[group('release')]
[macos]
package version rid=default_rid publish_dir="" out_dir="dist/release":
    #!/usr/bin/env bash
    set -euo pipefail
    VERSION="{{ version }}"
    RID="{{ rid }}"
    PUBLISH_DIR="{{ if publish_dir == "" { "dist/publish-" + rid } else { publish_dir } }}"
    OUT_DIR="{{ out_dir }}"
    REPO_ROOT="{{ justfile_directory() }}"
    APP_NAME="CtrlShiftEsc.app"
    STAGE_DIR="$(mktemp -d)"
    trap 'rm -rf "${STAGE_DIR}"' EXIT

    APP_DIR="${STAGE_DIR}/${APP_NAME}"
    mkdir -p "${APP_DIR}/Contents/MacOS" "${APP_DIR}/Contents/Resources" "${OUT_DIR}"

    cp -a "${PUBLISH_DIR}/." "${APP_DIR}/Contents/MacOS/"
    if [ -f "${REPO_ROOT}/src/CtrlShiftEsc.App/Assets/CtrlShiftEsc.icns" ]; then
      cp "${REPO_ROOT}/src/CtrlShiftEsc.App/Assets/CtrlShiftEsc.icns" "${APP_DIR}/Contents/Resources/CtrlShiftEsc.icns"
    fi
    if [ -f "${REPO_ROOT}/src/CtrlShiftEsc.App/Assets/Assets.car" ]; then
      cp "${REPO_ROOT}/src/CtrlShiftEsc.App/Assets/Assets.car" "${APP_DIR}/Contents/Resources/Assets.car"
    fi
    find "${APP_DIR}/Contents/MacOS" -type f -name "*.pdb" -delete

    if [ -f "${APP_DIR}/Contents/MacOS/CtrlShiftEsc.App" ] && [ ! -f "${APP_DIR}/Contents/MacOS/CtrlShiftEsc" ]; then
      mv "${APP_DIR}/Contents/MacOS/CtrlShiftEsc.App" "${APP_DIR}/Contents/MacOS/CtrlShiftEsc"
    fi
    chmod +x "${APP_DIR}/Contents/MacOS/CtrlShiftEsc"

    CF_BUNDLE_VER="${VERSION%%-*}"

    cat > "${APP_DIR}/Contents/Info.plist" <<EOF
    <?xml version="1.0" encoding="UTF-8"?>
    <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
    <plist version="1.0">
    <dict>
      <key>CFBundleDevelopmentRegion</key>
      <string>en</string>
      <key>CFBundleLocalizations</key>
      <array>
        <string>en</string>
        <string>zh-Hans</string>
        <string>zh-Hant</string>
        <string>ja</string>
        <string>ko</string>
        <string>de</string>
        <string>fr</string>
        <string>es</string>
      </array>
      <key>CFBundleExecutable</key>
      <string>CtrlShiftEsc</string>
      <key>CFBundleIconFile</key>
      <string>CtrlShiftEsc</string>
      <key>CFBundleIconName</key>
      <string>CtrlShiftEsc</string>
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
      <string>${CF_BUNDLE_VER}</string>
      <key>LSApplicationCategoryType</key>
      <string>public.app-category.utilities</string>
      <key>LSMinimumSystemVersion</key>
      <string>13.0</string>
      <key>NSHighResolutionCapable</key>
      <true/>
      <key>NSHumanReadableCopyright</key>
      <string>Copyright © 2026 CtrlShiftEsc Contributors. MIT License.</string>
      <key>NSPrincipalClass</key>
      <string>NSApplication</string>
      <key>NSSupportsAutomaticGraphicsSwitching</key>
      <true/>
    </dict>
    </plist>
    EOF

    # Bottom-up signing (never codesign --deep); strip upstream .dylib timestamps before ad-hoc signing
    SIGN_ID="${CODESIGN_IDENTITY:--}"
    if [ "${SIGN_ID}" = "-" ]; then
      echo "INFO: CODESIGN_IDENTITY not set — applying ad-hoc signature (not notarized for Gatekeeper)."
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

    DMG_STAGE="${STAGE_DIR}/dmg-root"
    mkdir -p "${DMG_STAGE}"
    cp -a "${APP_DIR}" "${DMG_STAGE}/"
    ln -s /Applications "${DMG_STAGE}/Applications"

    DMG_PATH="${OUT_DIR}/CtrlShiftEsc-${RID}.dmg"
    for attempt in 1 2 3 4 5; do
      rm -f "${DMG_PATH}"
      if hdiutil create -volname "CtrlShiftEsc ${VERSION}" \
        -srcfolder "${DMG_STAGE}" \
        -ov -format UDZO \
        "${DMG_PATH}"; then
        break
      fi
      if [ "${attempt}" -eq 5 ]; then
        echo "ERROR: hdiutil create failed after 5 attempts" >&2
        exit 1
      fi
      echo "WARN: hdiutil create failed (attempt ${attempt}/5), retrying after Spotlight settle..." >&2
      sleep 3
    done

    echo "Built macOS DMG:"
    ls -lh "${DMG_PATH}"

# Package Linux release artifacts (portable .tar.gz and Debian .deb)
[group('release')]
[linux]
package version rid=default_rid publish_dir="" out_dir="dist/release":
    #!/usr/bin/env bash
    set -euo pipefail
    VERSION="{{ version }}"
    RID="{{ rid }}"
    PUBLISH_DIR="{{ if publish_dir == "" { "dist/publish-" + rid } else { publish_dir } }}"
    OUT_DIR="{{ out_dir }}"
    mkdir -p "${OUT_DIR}"

    STAGE="$(mktemp -d)"
    trap 'rm -rf "${STAGE}"' EXIT

    PKG_DIR="${STAGE}/CtrlShiftEsc-${RID}"
    mkdir -p "${PKG_DIR}"
    cp -a "${PUBLISH_DIR}/." "${PKG_DIR}/"
    find "${PKG_DIR}" -type f \( -name '*.pdb' -o -name '*.dbg' \) -delete
    if [ -f "${PKG_DIR}/CtrlShiftEsc" ] && [ ! -f "${PKG_DIR}/ctrlshiftesc" ]; then
      ln -sf CtrlShiftEsc "${PKG_DIR}/ctrlshiftesc"
    elif [ -f "${PKG_DIR}/CtrlShiftEsc.App" ] && [ ! -f "${PKG_DIR}/ctrlshiftesc" ]; then
      mv "${PKG_DIR}/CtrlShiftEsc.App" "${PKG_DIR}/ctrlshiftesc"
    fi
    chmod +x "${PKG_DIR}/CtrlShiftEsc" "${PKG_DIR}/ctrlshiftesc" 2>/dev/null || true

    tar -C "${STAGE}" -czf "${OUT_DIR}/CtrlShiftEsc-${RID}.tar.gz" "CtrlShiftEsc-${RID}"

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
               "${DEB_ROOT}/usr/share/applications" \
               "${DEB_ROOT}/usr/share/metainfo" \
               "${DEB_ROOT}/usr/share/icons/hicolor/scalable/apps"

      cp -a "${PKG_DIR}/." "${DEB_ROOT}/usr/lib/ctrlshiftesc/"
      ln -s /usr/lib/ctrlshiftesc/ctrlshiftesc "${DEB_ROOT}/usr/bin/ctrlshiftesc"
      if [ -f "{{ justfile_directory() }}/assets/icons/app-icon.svg" ]; then
        cp "{{ justfile_directory() }}/assets/icons/app-icon.svg" "${DEB_ROOT}/usr/share/icons/hicolor/scalable/apps/ctrlshiftesc.svg"
      fi

      cat > "${DEB_ROOT}/usr/share/applications/ctrlshiftesc.desktop" <<EOF
    [Desktop Entry]
    Name=CtrlShiftEsc
    GenericName=Task Manager
    GenericName[zh_CN]=任务管理器
    Comment=Cross-platform system monitor and task manager
    Comment[zh_CN]=跨平台系统监视器与任务管理器
    Exec=/usr/bin/ctrlshiftesc
    Icon=ctrlshiftesc
    StartupWMClass=CtrlShiftEsc
    StartupNotify=true
    SingleMainWindow=true
    Terminal=false
    Type=Application
    Categories=System;Monitor;
    Keywords=task;manager;process;monitor;cpu;memory;gpu;disk;network;system;performance;services;
    EOF

      cat > "${DEB_ROOT}/usr/share/metainfo/io.github.karanocave.ctrlshiftesc.metainfo.xml" <<EOF
    <?xml version="1.0" encoding="UTF-8"?>
    <component type="desktop-application">
      <id>io.github.karanocave.ctrlshiftesc</id>
      <name>CtrlShiftEsc</name>
      <summary>Cross-platform Windows 11 Task Manager clone</summary>
      <metadata_license>MIT</metadata_license>
      <project_license>MIT</project_license>
      <launchable type="desktop-id">ctrlshiftesc.desktop</launchable>
      <url type="homepage">https://github.com/KaranocaVe/CtrlShiftEsc</url>
    </component>
    EOF

      cat > "${DEB_ROOT}/DEBIAN/control" <<EOF
    Package: ctrlshiftesc
    Version: ${VERSION}
    Section: utils
    Priority: optional
    Architecture: ${DEB_ARCH}
    Depends: libx11-6, libice6, libsm6, libfontconfig1, libfreetype6, libicu80 | libicu79 | libicu78 | libicu76 | libicu74 | libicu72 | libicu70 | libicu67 | libicu66
    Maintainer: CtrlShiftEsc Contributors <noreply@github.com>
    Description: Modern cross-platform desktop task manager
     CtrlShiftEsc is an open-source, high-performance desktop task manager
     powered by a Rust telemetry core and Avalonia Fluent 2 UI.
    EOF

      dpkg-deb --build --root-owner-group "${DEB_ROOT}" "${OUT_DIR}/ctrlshiftesc-${DEB_ARCH}.deb"
    fi

    ls -lh "${OUT_DIR}"

# Package Windows release artifact (single standalone self-contained .exe)
[extension('.ps1')]
[group('release')]
[windows]
package version rid=default_rid publish_dir="" out_dir="dist/release":
    #!/usr/bin/env pwsh
    $ErrorActionPreference = "Stop"
    $Rid = "{{ rid }}"
    $PublishDir = "{{ if publish_dir == "" { "dist/publish-" + rid } else { publish_dir } }}"
    $OutDir = "{{ out_dir }}"

    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    $SrcExe = Join-Path $PublishDir "CtrlShiftEsc.exe"
    if (-not (Test-Path $SrcExe)) {
        throw "Expected single-file binary not found at $SrcExe"
    }
    $OutExe = Join-Path $OutDir "CtrlShiftEsc-$Rid.exe"
    Copy-Item -Path $SrcExe -Destination $OutExe -Force

    Write-Host "Built Windows single-file binary: $OutExe"
    Get-Item $OutExe | Format-Table Name, Length

# Update Homebrew Tap cask (KaranocaVe/homebrew-tap) for a released version and DMG checksums
[group('release')]
[unix]
update-tap version arm64_sha x64_sha tap_repo="KaranocaVe/homebrew-tap":
    #!/usr/bin/env bash
    set -euo pipefail
    VERSION="{{ version }}"
    ARM64_SHA="{{ arm64_sha }}"
    X64_SHA="{{ x64_sha }}"
    TAP_REPO="{{ tap_repo }}"
    TMP_TAP="$(mktemp -d)"
    trap 'rm -rf "${TMP_TAP}"' EXIT

    if [ -n "${HOMEBREW_TAP_TOKEN:-}" ]; then
      git clone --depth 1 "https://x-access-token:${HOMEBREW_TAP_TOKEN}@github.com/${TAP_REPO}.git" "${TMP_TAP}"
    else
      gh repo clone "${TAP_REPO}" "${TMP_TAP}" -- --depth 1
    fi

    mkdir -p "${TMP_TAP}/Casks"
    cat > "${TMP_TAP}/Casks/ctrlshiftesc.rb" <<EOF
    cask "ctrlshiftesc" do
      arch arm: "arm64", intel: "x64"

      version "${VERSION}"
      sha256 arm:   "${ARM64_SHA}",
             intel: "${X64_SHA}"

      url "https://github.com/KaranocaVe/CtrlShiftEsc/releases/download/v#{version}/CtrlShiftEsc-osx-#{arch}.dmg"
      name "CtrlShiftEsc"
      desc "Windows 11 Task Manager for macOS — yes, really"
      homepage "https://github.com/KaranocaVe/CtrlShiftEsc"

      livecheck do
        url :url
        strategy :github_latest
      end

      depends_on macos: ">= :ventura"

      app "CtrlShiftEsc.app"

      postflight do
        system_command "/usr/bin/xattr",
                       args: ["-cr", "#{appdir}/CtrlShiftEsc.app"],
                       sudo: false
      end

      zap trash: [
        "~/Library/Application Support/CtrlShiftEsc",
        "~/Library/Saved Application State/io.github.karanocave.ctrlshiftesc.savedState",
      ]
    end
    EOF

    cd "${TMP_TAP}"
    git config user.name "${GIT_AUTHOR_NAME:-github-actions[bot]}"
    git config user.email "${GIT_AUTHOR_EMAIL:-41898282+github-actions[bot]@users.noreply.github.com}"
    git add Casks/ctrlshiftesc.rb
    if git diff --cached --quiet; then
      echo "Homebrew tap already up to date for v${VERSION}."
      exit 0
    fi
    git commit -m "chore(ctrlshiftesc): update cask to ${VERSION}"
    GIT_SSH_COMMAND="ssh -o ClearAllForwardings=yes" git push origin HEAD:main
    echo "Updated ${TAP_REPO} to v${VERSION}."

# Build, stage, publish, and package native release artifacts in one step
[group('release')]
release-package version rid=default_rid target=default_target lib=default_lib out_dir="dist/release": (build-rust target) (stage rid target lib) (publish version rid) (package version rid "" out_dir)

# Generate SHA256SUMS.txt for release artifacts in a directory
[group('release')]
[unix]
checksums dir="dist/all":
    #!/usr/bin/env bash
    set -euo pipefail
    cd "{{ dir }}"
    rm -f SHA256SUMS.txt
    if command -v sha256sum >/dev/null 2>&1; then
      sha256sum * > SHA256SUMS.txt
    else
      shasum -a 256 * > SHA256SUMS.txt
    fi
    cat SHA256SUMS.txt

# End-to-end verification of a packaged macOS release DMG (checksum, mount, codesign, arch, live --self-test)
[group('release')]
[macos]
verify-package rid=default_rid artifacts_dir="dist/release" out_dir="dist/verify":
    #!/usr/bin/env bash
    set -euo pipefail
    RID="{{ rid }}"
    ART_DIR="$(cd "{{ artifacts_dir }}" && pwd)"
    mkdir -p "{{ out_dir }}"
    OUT_DIR="$(cd "{{ out_dir }}" && pwd)"
    DMG="${ART_DIR}/CtrlShiftEsc-${RID}.dmg"

    if [ ! -f "${DMG}" ]; then
      echo "ERROR: Missing macOS DMG artifact: ${DMG}" >&2
      exit 1
    fi

    SHA_OK="skipped"
    if [ -f "${ART_DIR}/SHA256SUMS.txt" ]; then
      EXPECTED_SHA="$(awk -v f="CtrlShiftEsc-${RID}.dmg" '$2 == f { print $1 }' "${ART_DIR}/SHA256SUMS.txt")"
      ACTUAL_SHA="$(shasum -a 256 "${DMG}" | awk '{ print $1 }')"
      if [ -z "${EXPECTED_SHA}" ] || [ "${EXPECTED_SHA}" != "${ACTUAL_SHA}" ]; then
        echo "ERROR: SHA-256 mismatch for ${DMG} (expected=${EXPECTED_SHA}, actual=${ACTUAL_SHA})" >&2
        exit 1
      fi
      SHA_OK="verified"
    fi

    TMP_WORK="$(mktemp -d)"
    MNT_DIR="${TMP_WORK}/mnt"
    mkdir -p "${MNT_DIR}"
    cleanup() {
      hdiutil detach "${MNT_DIR}" -force >/dev/null 2>&1 || true
      rm -rf "${TMP_WORK}"
    }
    trap cleanup EXIT

    for attempt in 1 2 3 4 5; do
      if hdiutil attach "${DMG}" -noverify -noautoopen -nobrowse -readonly -mountpoint "${MNT_DIR}"; then
        break
      fi
      if [ "${attempt}" -eq 5 ]; then
        echo "ERROR: hdiutil attach failed after 5 attempts" >&2
        exit 1
      fi
      echo "WARN: hdiutil attach failed (attempt ${attempt}/5), retrying..." >&2
      hdiutil detach "${MNT_DIR}" -force >/dev/null 2>&1 || true
      sleep 2
    done
    if [ ! -d "${MNT_DIR}/CtrlShiftEsc.app" ] || [ ! -L "${MNT_DIR}/Applications" ]; then
      echo "ERROR: DMG layout invalid (expected CtrlShiftEsc.app and Applications symlink)" >&2
      ls -la "${MNT_DIR}" >&2
      exit 1
    fi

    cp -a "${MNT_DIR}/CtrlShiftEsc.app" "${TMP_WORK}/CtrlShiftEsc.app"
    hdiutil detach "${MNT_DIR}" >/dev/null 2>&1 || hdiutil detach "${MNT_DIR}" -force >/dev/null 2>&1 || true

    APP_BUNDLE="${TMP_WORK}/CtrlShiftEsc.app"
    APP_BIN="${APP_BUNDLE}/Contents/MacOS/CtrlShiftEsc"
    test -f "${APP_BUNDLE}/Contents/Resources/CtrlShiftEsc.icns"
    test -f "${APP_BUNDLE}/Contents/Resources/Assets.car"
    codesign --verify --deep --strict --verbose=1 "${APP_BUNDLE}"

    FILE_INFO="$(file "${APP_BIN}")"
    echo "Binary info: ${FILE_INFO}"
    EXPECTED_ARCH="$( [ "${RID}" = "osx-arm64" ] && echo "arm64" || echo "x86_64" )"
    if ! echo "${FILE_INFO}" | grep -q "${EXPECTED_ARCH}"; then
      echo "ERROR: Expected architecture '${EXPECTED_ARCH}' in ${APP_BIN}, got: ${FILE_INFO}" >&2
      exit 1
    fi

    CRASH_DIR="${HOME}/Library/Logs/DiagnosticReports"
    BEFORE_CRASHES="$(find "${CRASH_DIR}" -maxdepth 1 -name 'CtrlShiftEsc*' 2>/dev/null | wc -l | tr -d ' ')"

    # Run packaged binary with hard 90s watchdog timeout
    "${APP_BIN}" --self-test "${OUT_DIR}" &
    APP_PID=$!
    (
      sleep 90
      if kill -0 "${APP_PID}" 2>/dev/null; then
        echo "ERROR: Packaged app timed out after 90s during --self-test" >&2
        kill -9 "${APP_PID}" 2>/dev/null || true
      fi
    ) &
    WATCHDOG_PID=$!
    set +e
    wait "${APP_PID}"
    APP_EXIT=$?
    set -e
    kill "${WATCHDOG_PID}" 2>/dev/null || true
    wait "${WATCHDOG_PID}" 2>/dev/null || true

    AFTER_CRASHES="$(find "${CRASH_DIR}" -maxdepth 1 -name 'CtrlShiftEsc*' 2>/dev/null | wc -l | tr -d ' ')"
    NEW_CRASHES=$((AFTER_CRASHES - BEFORE_CRASHES))
    if [ "${NEW_CRASHES}" -gt 0 ]; then
      echo "ERROR: ${NEW_CRASHES} macOS crash report(s) generated in ${CRASH_DIR}!" >&2
      find "${CRASH_DIR}" -maxdepth 1 -name 'CtrlShiftEsc*' -ls >&2 || true
    fi

    SIZE_BYTES="$(stat -f%z "${DMG}")"
    python3 - "${OUT_DIR}" "${RID}" "CtrlShiftEsc-${RID}.dmg" "${SIZE_BYTES}" "${SHA_OK}" "${APP_EXIT}" "${NEW_CRASHES}" << 'PYEOF'
    import json, os, sys
    out_dir, rid, artifact, size_bytes, sha_ok, app_exit, new_crashes = sys.argv[1:]
    app_exit, new_crashes = int(app_exit), int(new_crashes)
    meta = {
        "rid": rid,
        "artifact": artifact,
        "packageSizeMb": round(int(size_bytes) / (1024 * 1024), 1),
        "checksumStatus": sha_ok,
        "installerCheck": "dmg-mount + codesign-strict + assets-car",
        "exitCode": app_exit if new_crashes == 0 else (app_exit or 139),
        "crashReports": new_crashes,
    }
    with open(os.path.join(out_dir, "package-meta.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, indent=2)
    report_path = os.path.join(out_dir, "report.json")
    if app_exit != 0 or new_crashes > 0 or not os.path.isfile(report_path):
        print(f"ERROR: Self-test failed (exit={app_exit}, crashes={new_crashes}, report_exists={os.path.isfile(report_path)})", file=sys.stderr)
        sys.exit(1)
    with open(report_path, encoding="utf-8") as f:
        rep = json.load(f)
    if not rep.get("passed"):
        print("ERROR: report.json indicates passed=false:", rep.get("errors"), file=sys.stderr)
        sys.exit(1)
    print(f"Verified {artifact} cleanly ({meta['packageSizeMb']} MB, start={rep['coldStartToFirstFrameMs']}ms, ws={rep['workingSetMb']}MB).")
    PYEOF

# End-to-end verification of packaged Linux release artifacts (.deb clean install + .tar.gz + xvfb --self-test)
[group('release')]
[linux]
verify-package rid=default_rid artifacts_dir="dist/release" out_dir="dist/verify":
    #!/usr/bin/env bash
    set -euo pipefail
    RID="{{ rid }}"
    ART_DIR="$(cd "{{ artifacts_dir }}" && pwd)"
    mkdir -p "{{ out_dir }}"
    OUT_DIR="$(cd "{{ out_dir }}" && pwd)"
    DEB_ARCH="$( [ "${RID}" = "linux-arm64" ] && echo "arm64" || echo "amd64" )"
    TARBALL="${ART_DIR}/CtrlShiftEsc-${RID}.tar.gz"
    DEB_PKG="${ART_DIR}/ctrlshiftesc-${DEB_ARCH}.deb"

    if [ ! -f "${TARBALL}" ] || [ ! -f "${DEB_PKG}" ]; then
      echo "ERROR: Missing Linux release artifacts (${TARBALL} / ${DEB_PKG})" >&2
      ls -la "${ART_DIR}" >&2
      exit 1
    fi

    SHA_OK="skipped"
    if [ -f "${ART_DIR}/SHA256SUMS.txt" ]; then
      for fname in "CtrlShiftEsc-${RID}.tar.gz" "ctrlshiftesc-${DEB_ARCH}.deb"; do
        EXPECTED_SHA="$(awk -v f="${fname}" '$2 == f { print $1 }' "${ART_DIR}/SHA256SUMS.txt")"
        ACTUAL_SHA="$(sha256sum "${ART_DIR}/${fname}" | awk '{ print $1 }')"
        if [ -z "${EXPECTED_SHA}" ] || [ "${EXPECTED_SHA}" != "${ACTUAL_SHA}" ]; then
          echo "ERROR: SHA-256 mismatch for ${fname}" >&2
          exit 1
        fi
      done
      SHA_OK="verified"
    fi

    TMP_WORK="$(mktemp -d)"
    trap 'rm -rf "${TMP_WORK}"' EXIT

    # 1. Install .deb FIRST on a clean runner so DEBIAN/control Depends are genuinely exercised
    DEB_EXIT=0
    DEB_OK=false
    INSTALL_ERR=""
    if command -v apt-get >/dev/null 2>&1; then
      sudo apt-get update -qq
      set +e
      sudo apt-get install -y --no-install-recommends "${DEB_PKG}" > "${OUT_DIR}/deb-install.log" 2>&1
      APT_EXIT=$?
      set -e
      cat "${OUT_DIR}/deb-install.log"
      if [ "${APT_EXIT}" -ne 0 ]; then
        DEB_EXIT="${APT_EXIT}"
        INSTALL_ERR="$(grep -E '(Depends:|Unable to satisfy|E: )' "${OUT_DIR}/deb-install.log" | tr '\n' ' ' | sed 's/  */ /g' | cut -c1-300)"
        if [ -z "${INSTALL_ERR}" ]; then
          INSTALL_ERR="apt-get install failed with exit code ${APT_EXIT}"
        fi
      else
        test -x /usr/bin/ctrlshiftesc
        test -f /usr/share/applications/ctrlshiftesc.desktop
        test -f /usr/share/icons/hicolor/scalable/apps/ctrlshiftesc.svg
        set +e
        timeout 90s xvfb-run -a -s "-screen 0 1280x800x24" /usr/bin/ctrlshiftesc --self-test "${OUT_DIR}"
        DEB_EXIT=$?
        set -e
        if [ "${DEB_EXIT}" -eq 0 ] && grep -q '"passed": true' "${OUT_DIR}/report.json" 2>/dev/null; then
          DEB_OK=true
        fi
      fi
    fi

    # 2. Also verify portable .tar.gz archive under Xvfb
    tar -xzf "${TARBALL}" -C "${TMP_WORK}"
    TAR_BIN="${TMP_WORK}/CtrlShiftEsc-${RID}/ctrlshiftesc"
    if [ ! -x "${TAR_BIN}" ]; then
      echo "ERROR: Missing executable ${TAR_BIN}" >&2
      exit 1
    fi
    TAR_OUT="${TMP_WORK}/tar-verify"
    mkdir -p "${TAR_OUT}"
    # If .deb failed or wasn't run, write primary report directly into OUT_DIR for diagnostics
    if [ "${DEB_OK}" != "true" ] && [ ! -f "${OUT_DIR}/report.json" ]; then
      TAR_OUT="${OUT_DIR}"
    fi
    set +e
    timeout 90s xvfb-run -a -s "-screen 0 1280x800x24" "${TAR_BIN}" --self-test "${TAR_OUT}"
    TAR_EXIT=$?
    set -e
    TAR_OK=false
    if [ "${TAR_EXIT}" -eq 0 ] && grep -q '"passed": true' "${TAR_OUT}/report.json" 2>/dev/null; then
      TAR_OK=true
    fi

    INST_CHECK="deb-install=${DEB_OK}, tar.gz=${TAR_OK}"
    SIZE_BYTES="$(stat -c%s "${TARBALL}")"
    python3 - "${OUT_DIR}" "${RID}" "CtrlShiftEsc-${RID}.tar.gz + ctrlshiftesc-${DEB_ARCH}.deb" "${SIZE_BYTES}" "${SHA_OK}" "${INST_CHECK}" "${DEB_EXIT}" "${TAR_EXIT}" "${DEB_OK}" "${TAR_OK}" "${INSTALL_ERR}" << 'PYEOF'
    import json, os, sys
    out_dir, rid, artifact, size_bytes, sha_ok, inst_check, deb_exit, tar_exit, deb_ok, tar_ok, install_err = sys.argv[1:]
    deb_exit, tar_exit = int(deb_exit), int(tar_exit)
    all_ok = (deb_ok == "true") and (tar_ok == "true")
    meta = {
        "rid": rid,
        "artifact": artifact,
        "packageSizeMb": round(int(size_bytes) / (1024 * 1024), 1),
        "checksumStatus": sha_ok,
        "installerCheck": inst_check,
        "exitCode": 0 if all_ok else (deb_exit or tar_exit or 1),
    }
    if install_err:
        meta["installerError"] = install_err
    with open(os.path.join(out_dir, "package-meta.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, indent=2)
    report_path = os.path.join(out_dir, "report.json")
    if not all_ok or not os.path.isfile(report_path):
        print(f"ERROR: Linux package verification failed ({inst_check}, deb_exit={deb_exit}, tar_exit={tar_exit}, install_err={install_err})", file=sys.stderr)
        sys.exit(1)
    with open(report_path, encoding="utf-8") as f:
        rep = json.load(f)
    if not rep.get("passed"):
        print("ERROR: report.json indicates passed=false:", rep.get("errors"), file=sys.stderr)
        sys.exit(1)
    print(f"Verified {artifact} cleanly ({meta['packageSizeMb']} MB, start={rep['coldStartToFirstFrameMs']}ms, ws={rep['workingSetMb']}MB).")
    PYEOF

# End-to-end verification of packaged Windows standalone .exe (checksum, PE arch, live --self-test)
[extension('.ps1')]
[group('release')]
[windows]
verify-package rid=default_rid artifacts_dir="dist/release" out_dir="dist/verify":
    #!/usr/bin/env pwsh
    $ErrorActionPreference = "Stop"
    $Rid = "{{ rid }}"
    $ArtDir = [System.IO.Path]::GetFullPath("{{ artifacts_dir }}")
    $OutDir = [System.IO.Path]::GetFullPath("{{ out_dir }}")
    $ExeName = "CtrlShiftEsc-$Rid.exe"
    $ExePath = Join-Path $ArtDir $ExeName
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

    if (-not (Test-Path $ExePath)) {
        throw "Missing Windows release artifact: $ExePath"
    }

    $ShaStatus = "skipped"
    $SumsPath = Join-Path $ArtDir "SHA256SUMS.txt"
    if (Test-Path $SumsPath) {
        $Line = Get-Content $SumsPath | Where-Object { $_ -match "\s+$([regex]::Escape($ExeName))$" } | Select-Object -First 1
        if (-not $Line) { throw "SHA256SUMS.txt missing entry for $ExeName" }
        $Expected = ($Line -split '\s+')[0].ToLowerInvariant()
        $Actual = (Get-FileHash -Algorithm SHA256 -Path $ExePath).Hash.ToLowerInvariant()
        if ($Expected -ne $Actual) {
            throw "SHA-256 mismatch for $ExeName (expected=$Expected, actual=$Actual)"
        }
        $ShaStatus = "verified"
    }

    # Verify PE machine architecture (0x8664 = AMD64, 0xAA64 = ARM64)
    $fs = [System.IO.File]::OpenRead($ExePath)
    try {
        $br = [System.IO.BinaryReader]::new($fs)
        $fs.Seek(0x3C, [System.IO.SeekOrigin]::Begin) | Out-Null
        $peOffset = $br.ReadInt32()
        $fs.Seek($peOffset, [System.IO.SeekOrigin]::Begin) | Out-Null
        $peSig = $br.ReadUInt32()
        if ($peSig -ne 0x00004550) { throw "Invalid PE signature in $ExeName" }
        $machine = $br.ReadUInt16()
    } finally {
        $fs.Dispose()
    }
    $ExpectedMachine = if ($Rid -eq "win-arm64") { [uint16]0xAA64 } else { [uint16]0x8664 }
    if ($machine -ne $ExpectedMachine) {
        throw ("PE architecture mismatch in {0}: expected 0x{1:X4}, got 0x{2:X4}" -f $ExeName, $ExpectedMachine, $machine)
    }

    $FileInfo = Get-Item $ExePath
    $SizeMb = [Math]::Round($FileInfo.Length / 1MB, 1)
    Write-Host ("Launching packaged Windows single-file binary: {0} ({1} MB, PE=0x{2:X4})" -f $ExePath, $SizeMb, $machine)

    $StdoutLog = Join-Path $OutDir "stdout.log"
    $StderrLog = Join-Path $OutDir "stderr.log"
    $Proc = Start-Process -FilePath $ExePath -ArgumentList @("--self-test", $OutDir) -PassThru -NoNewWindow -RedirectStandardOutput $StdoutLog -RedirectStandardError $StderrLog
    $null = $Proc.Handle
    $Finished = $Proc.WaitForExit(90000)
    $ExitCode = -1
    if (-not $Finished) {
        try { $Proc.Kill($true) } catch {}
        $ExitCode = 124
        Write-Warning "Packaged Windows binary timed out after 90s during --self-test"
    } else {
        $Proc.WaitForExit()
        $ExitCode = $Proc.ExitCode
    }

    if (Test-Path $StdoutLog) { Get-Content $StdoutLog | ForEach-Object { Write-Host $_ } }
    if (Test-Path $StderrLog) { Get-Content $StderrLog | ForEach-Object { Write-Host "[stderr] $_" } }

    $Meta = @{
        rid = $Rid
        artifact = $ExeName
        packageSizeMb = $SizeMb
        checksumStatus = $ShaStatus
        installerCheck = ("standalone-exe + pe-0x{0:X4}" -f $machine)
        exitCode = $ExitCode
    }
    $Meta | ConvertTo-Json -Depth 4 | Set-Content -Encoding UTF8 (Join-Path $OutDir "package-meta.json")

    $ReportPath = Join-Path $OutDir "report.json"
    if ($ExitCode -ne 0 -or -not (Test-Path $ReportPath)) {
        throw "Windows self-test failed (exit=$ExitCode, report_exists=$(Test-Path $ReportPath))"
    }
    $Report = Get-Content -Raw $ReportPath | ConvertFrom-Json
    if (-not $Report.passed) {
        throw "report.json indicates passed=false: $($Report.errors -join '; ')"
    }
    Write-Host "Verified $ExeName cleanly ($SizeMb MB, start=$($Report.coldStartToFirstFrameMs)ms, ws=$($Report.workingSetMb)MB)."

# Aggregate per-platform verification reports into Markdown summary and machine-readable summary.json
[group('release')]
[unix]
verify-report reports_dir tag out_md="dist/verification-summary.md" run_url="" failure_headline="VERIFICATION FAILED — RELEASE WITHDRAWN":
    #!/usr/bin/env bash
    set -euo pipefail
    python3 - "{{ reports_dir }}" "{{ tag }}" "{{ out_md }}" "{{ run_url }}" "{{ failure_headline }}" << 'PYEOF'
    import json, os, sys

    reports_dir, tag, out_md, run_url, failure_headline = sys.argv[1:]
    expected_rids = ["osx-arm64", "osx-x64", "win-x64", "win-arm64", "linux-x64", "linux-arm64"]

    rows = []
    shot_rows = []
    all_passed = True
    failures = []
    platform_results = {}

    for rid in expected_rids:
        sub = os.path.join(reports_dir, rid)
        if not os.path.isdir(sub):
            alt = os.path.join(reports_dir, f"verify-result-{rid}")
            if os.path.isdir(alt):
                sub = alt
        meta_path = os.path.join(sub, "package-meta.json")
        rep_path = os.path.join(sub, "report.json")
        meta = json.load(open(meta_path, encoding="utf-8")) if os.path.isfile(meta_path) else {}
        rep = json.load(open(rep_path, encoding="utf-8")) if os.path.isfile(rep_path) else None

        passed = bool(rep and rep.get("passed") and meta.get("exitCode", 0) == 0 and meta.get("crashReports", 0) == 0)
        platform_results[rid] = passed
        if not passed:
            all_passed = False
            errs = list(rep.get("errors") or []) if rep else []
            if meta.get("installerError"):
                errs.append(f"Installer check failed ({meta.get('installerCheck', 'install')}): {meta['installerError']}")
            if meta.get("crashReports", 0) > 0:
                errs.append(f"Detected {meta['crashReports']} native crash report(s)")
            if not errs:
                errs.append(f"Exit code {meta.get('exitCode', 'missing')} or missing report.json")
            failures.append((rid, errs))

        status = "✅ PASS" if passed else "❌ FAIL"
        artifact = meta.get("artifact", "—")
        size_s = f"{meta['packageSizeMb']:.1f} MB" if "packageSizeMb" in meta else "—"
        sha_s = meta.get("checksumStatus", "—")
        if rep:
            start_s = f"{rep.get('coldStartToFirstFrameMs', 0):.0f} ms"
            p50_s = f"{rep.get('sampleP50Ms', 0):.1f} / {rep.get('sampleMaxMs', 0):.1f} ms"
            ws_s = f"{rep.get('workingSetMb', 0):.1f} MB (GC {rep.get('gcHeapMb', 0):.1f} MB)"
            tele_s = f"{rep.get('processCount', 0)} procs · {rep.get('logicalCores', 0)} cores · {rep.get('totalMemoryGb', 0):.0f} GB"
            shots = rep.get("screenshots", [])
            valid_shots = sum(1 for s in shots if s.get("valid"))
            shot_s = f"{valid_shots}/{len(shots)} valid"
            for s in shots:
                shot_rows.append(
                    f"| `{rid}` | {s.get('page', '?')} | `{s.get('fileName', '?')}` | "
                    f"{s.get('width', 0)}×{s.get('height', 0)} | {s.get('luminanceStdDev', 0):.1f} | "
                    f"{s.get('distinctColors', 0)} | {'✅' if s.get('valid') else '❌'} |"
                )
        else:
            start_s = p50_s = ws_s = tele_s = shot_s = "—"

        rows.append(f"| `{rid}` | {status} | `{artifact}` ({size_s}) | {sha_s} | {start_s} | {p50_s} | {ws_s} | {tele_s} | {shot_s} |")

    passed_count = sum(1 for v in platform_results.values() if v)
    lines = [
        f"## Release Verification Report — `{tag}`",
        "",
        f"**Overall Result:** {'✅ ALL 6/6 PLATFORMS PASSED' if all_passed else f'❌ {passed_count}/6 PASSED — {failure_headline}'}",
    ]
    if run_url:
        lines.append(f"**Workflow Run & Screenshots Bundle:** [View run & download `release-verification-report-{tag}`]({run_url})")
    lines.extend([
        "",
        "| Platform | Status | Artifact | SHA-256 | Cold Start | FFI Sample (p50 / max) | Memory (Working Set / GC) | Live Telemetry | Screenshots |",
        "|---|---|---|---|---:|---:|---:|---|---|",
        *rows,
        "",
    ])

    if failures:
        lines.append("### Failure Diagnostics")
        lines.append("")
        for rid, errs in failures:
            lines.append(f"- **`{rid}`**:")
            for e in errs:
                lines.append(f"  - {e}")
        lines.append("")

    if shot_rows:
        shot_platforms = len({r.split("|")[1].strip() for r in shot_rows})
        lines.extend([
            "<details>",
            f"<summary>Captured Screenshot Pixel Integrity ({len(shot_rows)} screenshots across {shot_platforms}/{len(expected_rids)} native OS runners)</summary>",
            "",
            "| Platform | Page | File | Resolution | Lum StdDev | Distinct Colors | Valid |",
            "|---|---|---|---:|---:|---:|:---:|",
            *shot_rows,
            "",
            "</details>",
            "",
        ])

    out_abs = os.path.abspath(out_md)
    os.makedirs(os.path.dirname(out_abs), exist_ok=True)
    md_text = "\n".join(lines) + "\n"
    with open(out_abs, "w", encoding="utf-8") as f:
        f.write(md_text)

    summary_json = {
        "tag": tag,
        "allPassed": all_passed,
        "passedCount": passed_count,
        "totalCount": len(expected_rids),
        "platforms": platform_results,
        "failures": {rid: errs for rid, errs in failures},
    }
    with open(os.path.join(os.path.dirname(out_abs), "summary.json"), "w", encoding="utf-8") as f:
        json.dump(summary_json, f, indent=2)

    print(md_text)
    PYEOF

# Withdraw a failed release (draft or published when mutable) and file a GitHub rollback alert issue
[group('release')]
[unix]
rollback-release tag summary_md="" run_url="":
    #!/usr/bin/env bash
    set -euo pipefail
    TAG="{{ tag }}"
    SUMMARY_MD="{{ summary_md }}"
    RUN_URL="{{ run_url }}"

    RELEASE_STATE="$(gh release view "${TAG}" --json isDraft --jq '.isDraft' 2>/dev/null || echo "missing")"
    if [ "${RELEASE_STATE}" = "true" ]; then
      echo "Withdrawing unverified draft release ${TAG}..."
      gh release delete "${TAG}" --yes
      ROLLBACK_ACTION="Draft release \`${TAG}\` was **automatically withdrawn before publication** (no public release or git tag was exposed, and Homebrew Tap was not updated). After fixing the root cause, revert the unpublished \`chore(release)\` commit (or reset \`.release-please-manifest.json\` to the last published tag) so Release Please generates a clean changelog diff."
    elif [ "${RELEASE_STATE}" = "false" ]; then
      echo "Attempting to withdraw published release ${TAG}..."
      if gh release delete "${TAG}" --yes --cleanup-tag 2>/tmp/rollback-delete.err; then
        ROLLBACK_ACTION="Published release \`${TAG}\` and git tag were **automatically withdrawn**."
      else
        ERR_MSG="$(cat /tmp/rollback-delete.err 2>/dev/null || true)"
        rm -f /tmp/rollback-delete.err
        ROLLBACK_ACTION="Automatic deletion of already-published release \`${TAG}\` was **blocked by GitHub Immutable Releases protection** (\`${ERR_MSG}\`). Manual triage and a hotfix release are required."
      fi
    else
      ROLLBACK_ACTION="No GitHub Release object was found for \`${TAG}\` (already withdrawn or not yet created)."
    fi

    BODY_FILE="$(mktemp)"
    trap 'rm -f "${BODY_FILE}"' EXIT
    {
      echo "Automated multi-platform release verification **failed** for \`${TAG}\`."
      echo ""
      echo "### Rollback Action"
      echo "${ROLLBACK_ACTION}"
      if [ -n "${RUN_URL}" ]; then
        echo ""
        echo "### Diagnostics & Screenshots"
        echo "- Actions Run: ${RUN_URL}"
        echo "- Download artifact \`release-verification-report-${TAG}\` from the run above to inspect per-platform \`report.json\`, logs, and captured screenshots."
      fi
      if [ -n "${SUMMARY_MD}" ] && [ -f "${SUMMARY_MD}" ]; then
        echo ""
        echo "---"
        echo ""
        cat "${SUMMARY_MD}"
      fi
    } > "${BODY_FILE}"

    TITLE="[Release Rollback] ${TAG} failed automated package verification"
    EXISTING_ISSUE="$(gh issue list --state open --search "\"${TITLE}\" in:title" --json number --jq '.[0].number // empty' 2>/dev/null || true)"
    if [ -n "${EXISTING_ISSUE}" ]; then
      gh issue comment "${EXISTING_ISSUE}" --body-file "${BODY_FILE}"
      echo "Updated existing rollback issue #${EXISTING_ISSUE}."
    else
      gh issue create --title "${TITLE}" --body-file "${BODY_FILE}"
      echo "Created rollback alert issue for ${TAG}."
    fi

# Clean Rust, .NET, staged native binaries, and dist outputs
[group('dev')]
[unix]
clean:
    rm -rf core/target dist src/CtrlShiftEsc.Managed/runtimes
    find src tests -type d \( -name bin -o -name obj -o -name TestResults \) -prune -exec rm -rf {} +

# Clean Rust, .NET, staged native binaries, and dist outputs
[extension('.ps1')]
[group('dev')]
[windows]
clean:
    #!/usr/bin/env pwsh
    $ErrorActionPreference = "Stop"
    foreach ($p in @("core/target", "dist", "src/CtrlShiftEsc.Managed/runtimes")) {
        if (Test-Path $p) { Remove-Item -Recurse -Force $p }
    }
    Get-ChildItem -Path src, tests -Directory -Recurse | Where-Object { $_.Name -in @("bin", "obj", "TestResults") } | Remove-Item -Recurse -Force
