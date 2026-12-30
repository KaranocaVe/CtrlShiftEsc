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
    rm -f "${DMG_PATH}"
    hdiutil create -volname "CtrlShiftEsc ${VERSION}" \
      -srcfolder "${DMG_STAGE}" \
      -ov -format UDZO \
      "${DMG_PATH}"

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
    Depends: libx11-6, libice6, libsm6, libfontconfig1, libfreetype6, libicu76 | libicu74 | libicu72 | libicu70 | libicu67 | libicu66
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
      git clone "https://x-access-token:${HOMEBREW_TAP_TOKEN}@github.com/${TAP_REPO}.git" "${TMP_TAP}"
    else
      gh repo clone "${TAP_REPO}" "${TMP_TAP}"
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

    cat > "${TMP_TAP}/README.md" <<'EOF'
    # KaranocaVe Homebrew Tap

    Official Homebrew Tap for [CtrlShiftEsc](https://github.com/KaranocaVe/CtrlShiftEsc) — Windows 11 Task Manager for macOS.

    ## Install

    ```bash
    brew install --cask karanocave/tap/ctrlshiftesc
    ```

    ## Upgrade

    ```bash
    brew upgrade --cask ctrlshiftesc
    ```

    ## Uninstall

    ```bash
    brew uninstall --cask ctrlshiftesc
    ```
    EOF

    cd "${TMP_TAP}"
    git config user.name "${GIT_AUTHOR_NAME:-github-actions[bot]}"
    git config user.email "${GIT_AUTHOR_EMAIL:-41898282+github-actions[bot]@users.noreply.github.com}"
    git add Casks/ctrlshiftesc.rb README.md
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
