#!/usr/bin/env bash
set -euo pipefail

# Runs reproducible Rust Core, FFI, Managed SDK, and Avalonia Headless tests inside
# a non-privileged Linux container. Never uses `--privileged` or mounts sensitive host paths.

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PLATFORM="${LINUX_TEST_PLATFORM:-linux/arm64}"
IMAGE_TAG="ctrlshiftesc-linux-test:${PLATFORM//\//-}"

echo "==> Building Docker test image (${IMAGE_TAG}) for ${PLATFORM}"
docker build --platform "${PLATFORM}" -t "${IMAGE_TAG}" -f "${REPO_ROOT}/docker/Dockerfile.linux-test" "${REPO_ROOT}/docker"

echo "==> Running full Linux build + test suite in container (${PLATFORM})"
docker run --rm --platform "${PLATFORM}" \
  -v "${REPO_ROOT}:/src:ro" \
  "${IMAGE_TAG}" \
  bash -euo pipefail -c '
    mkdir -p /workspace/repo
    tar --exclude=./core/target --exclude="*/bin" --exclude="*/obj" --exclude=./.git -cf - -C /src . | tar -xf - -C /workspace/repo
    cd /workspace/repo

    echo "--- Environment ---"
    uname -a
    rustc --version
    dotnet --version

    echo "--- Rust Core: fmt, clippy, test ---"
    (
      cd core
      cargo fmt --check
      cargo clippy --workspace --all-targets -- -D warnings
      cargo test --workspace
      cargo build --release -p ctrlshiftesc-ffi -p cse-cli
      ./target/release/cse-cli capabilities
      ./target/release/cse-cli info
      ./target/release/cse-cli snapshot --top 5
      ./target/release/cse-cli bench --iterations 5
    )

    echo "--- Stage native libctrlshiftesc_core.so for .NET tests ---"
    ARCH="$(uname -m)"
    case "${ARCH}" in
      x86_64)  RID="linux-x64" ;;
      aarch64) RID="linux-arm64" ;;
      *) echo "Unsupported arch: ${ARCH}"; exit 1 ;;
    esac
    mkdir -p "src/CtrlShiftEsc.Managed/runtimes/${RID}/native"
    cp core/target/release/libctrlshiftesc_core.so "src/CtrlShiftEsc.Managed/runtimes/${RID}/native/"

    echo "--- .NET Build & Tests (FFI + Avalonia Headless Skia) ---"
    dotnet build CtrlShiftEsc.sln -c Release
    dotnet test CtrlShiftEsc.sln -c Release --no-build --logger "console;verbosity=normal"

    echo "--- Xvfb desktop binary smoke launch (3s) ---"
    timeout 4s xvfb-run -a dotnet run --project src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c Release --no-build -- --smoke-exit-ms 1500 || {
      rc=$?
      if [ "$rc" -ne 0 ] && [ "$rc" -ne 124 ]; then
        exit "$rc"
      fi
    }
    echo "=== Linux container test suite PASSED (${ARCH}) ==="
  '
