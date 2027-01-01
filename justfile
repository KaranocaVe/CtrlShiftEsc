set shell := ["bash", "-euo", "pipefail", "-c"]
set windows-shell := ["pwsh", "-NoLogo", "-NoProfile", "-Command"]

dotnet := env("DOTNET", "dotnet")
config := env("CONFIGURATION", "Release")
cargo_locked := env("CARGO_LOCKED", "--locked")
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
    cargo clippy {{ cargo_locked }} --workspace --all-targets -- -D warnings

# Run strict Rust Clippy for a specific Rust target triple
[group('lint')]
[working-directory('core')]
clippy target=default_target:
    cargo clippy {{ cargo_locked }} --workspace --all-targets --target {{ target }} -- -D warnings

# Cross-check Windows x64 Rust code with Clippy from macOS/Linux
[group('lint')]
[working-directory('core')]
clippy-win:
    cargo clippy {{ cargo_locked }} --workspace --all-targets --target x86_64-pc-windows-msvc -- -D warnings

# Enforce MIT-compatible licenses, crate bans, and Rust security advisories
[group('lint')]
[working-directory('core')]
deny:
    cargo deny {{ cargo_locked }} --config deny.toml check licenses advisories bans sources

# Restore .NET NuGet dependencies (also enforces MSBuild NuGetAudit at level=low)
[group('build')]
restore-dotnet:
    {{ dotnet }} restore CtrlShiftEsc.sln

# Fail if any direct or transitive NuGet package has a known vulnerability
[group('lint')]
[unix]
audit-dotnet:
    #!/usr/bin/env bash
    set -euo pipefail
    OUT="$({{ dotnet }} list CtrlShiftEsc.sln package --vulnerable --include-transitive --format json)"
    python3 - "${OUT}" << 'PYEOF'
    import json, sys
    data = json.loads(sys.argv[1])
    vulns = []
    for proj in data.get("projects", []):
        for fw in proj.get("frameworks", []):
            for bucket in ("topLevelPackages", "transitivePackages"):
                for pkg in fw.get(bucket, []) or []:
                    for v in pkg.get("vulnerabilities", []) or []:
                        vulns.append(f"{proj.get('path')}: {pkg.get('id')} {pkg.get('resolvedVersion')} ({v.get('severity')}) {v.get('advisoryurl')}")
    if vulns:
        print("ERROR: Vulnerable NuGet packages detected:", file=sys.stderr)
        for line in vulns:
            print(f"  - {line}", file=sys.stderr)
        sys.exit(1)
    print("NuGet vulnerability audit passed: 0 vulnerable packages.")
    PYEOF

# Fail if any direct or transitive NuGet package has a known vulnerability
[group('lint')]
[windows]
audit-dotnet:
    {{ dotnet }} list CtrlShiftEsc.sln package --vulnerable --include-transitive

# Verify csbindgen generated C# interop bindings have no uncommitted drift
[group('lint')]
[unix]
check-bindgen:
    git diff --exit-code src/CtrlShiftEsc.Managed/Interop/NativeMethods.g.cs

# Audit GitHub Actions workflows for YAML validity, permissions, SHA pinning, and security hazards
[group('lint')]
[unix]
lint-workflows:
    #!/usr/bin/env bash
    set -euo pipefail
    ruby -ryaml -e 'Dir.glob(".github/workflows/*.yml").sort.each { |f| d = YAML.safe_load(File.read(f)); raise "Invalid workflow YAML: #{f}" unless d.is_a?(Hash) && d["jobs"]; puts "YAML OK: #{f}" }'
    if command -v zizmor >/dev/null 2>&1; then
      zizmor --offline .github/workflows/
    else
      echo "WARN: zizmor not installed locally (enforced strictly in CI)."
    fi

# Audit GitHub Actions workflows (Windows stub; full zizmor audit runs on Linux CI)
[group('lint')]
[windows]
lint-workflows:
    @Write-Host "Workflow security audit (zizmor) runs on Linux CI."

# Sync core/Cargo.lock workspace crate versions to match core/Cargo.toml without touching external crates
[group('release')]
[unix]
sync-cargo-lock:
    #!/usr/bin/env bash
    set -euo pipefail
    python3 - << 'PYEOF'
    import re
    with open("core/Cargo.toml", encoding="utf-8") as f:
        m = re.search(r'(?ms)^\[workspace\.package\].*?^version\s*=\s*"([^"]+)"', f.read())
    assert m, "Could not find [workspace.package] version in core/Cargo.toml"
    ver = m.group(1)
    crates = {"cse-cli", "ctrlshiftesc-core", "ctrlshiftesc-ffi", "ctrlshiftesc-platform"}
    with open("core/Cargo.lock", encoding="utf-8") as f:
        text = f.read()
    blocks = text.split("\n[[package]]\n")
    updated = [blocks[0]]
    changed = 0
    for b in blocks[1:]:
        nm = re.match(r'^name = "([^"]+)"\nversion = "([^"]+)"', b)
        if nm and nm.group(1) in crates and "\nsource = " not in b:
            if nm.group(2) != ver:
                b = re.sub(r'^version = "[^"]+"', f'version = "{ver}"', b, count=1, flags=re.M)
                changed += 1
        updated.append(b)
    with open("core/Cargo.lock", "w", encoding="utf-8") as f:
        f.write("\n[[package]]\n".join(updated))
    print(f"Synced core/Cargo.lock workspace crates to {ver} ({changed} updated).")
    PYEOF

# Run all static lint, formatting, workflow security, and license/advisory checks
[group('lint')]
lint: restore-dotnet fmt-check clippy-host deny audit-dotnet lint-workflows

# Install Linux build, NativeAOT linker, and Avalonia runtime system libraries (Debian/Ubuntu)
[group('setup')]
[linux]
install-linux-deps:
    sudo apt-get update -qq
    sudo apt-get install -y --no-install-recommends pkg-config libssl-dev libdbus-1-dev clang lld zlib1g-dev libx11-6 libice6 libsm6 libfontconfig1 libfreetype6 xvfb xauth

# Build release Rust FFI library and cse-cli for a target triple
[group('build')]
[working-directory('core')]
build-rust target=default_target:
    cargo build {{ cargo_locked }} --release --target {{ target }} -p ctrlshiftesc-ffi -p cse-cli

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
    cargo test {{ cargo_locked }} --workspace --target {{ target }}

# Run live cse-cli smoke checks (capabilities, info, snapshot, bench, JSON schema)
[group('test')]
[unix]
smoke-cli target=default_target:
    #!/usr/bin/env bash
    set -euo pipefail
    CLI="./core/target/{{ target }}/release/cse-cli"
    "${CLI}" capabilities
    "${CLI}" capabilities --json | python3 -m json.tool >/dev/null
    "${CLI}" info
    "${CLI}" info --json | python3 -m json.tool >/dev/null
    "${CLI}" snapshot --top 5
    "${CLI}" snapshot --top 5 --json | python3 -m json.tool >/dev/null
    "${CLI}" bench --iterations 3 --interval-ms 50 --json | python3 -m json.tool >/dev/null

# Run live cse-cli smoke checks (capabilities, info, snapshot, bench, JSON schema)
[group('test')]
[windows]
smoke-cli target=default_target:
    ./core/target/{{ target }}/release/cse-cli.exe capabilities
    ./core/target/{{ target }}/release/cse-cli.exe info
    ./core/target/{{ target }}/release/cse-cli.exe snapshot --top 5
    ./core/target/{{ target }}/release/cse-cli.exe bench --iterations 3 --interval-ms 50

# Render .NET TRX test results into a concise Markdown summary table (ideal for GITHUB_STEP_SUMMARY)
[group('test')]
[unix]
test-summary label="Test Results" out_md="":
    #!/usr/bin/env bash
    set -euo pipefail
    python3 - "{{ label }}" "{{ out_md }}" << 'PYEOF'
    import glob, os, sys, xml.etree.ElementTree as ET
    label, out_md = sys.argv[1:]
    ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    files = sorted(glob.glob("tests/**/TestResults/test-results.trx", recursive=True))
    if not files:
        files = sorted(glob.glob("tests/**/TestResults/*.trx", recursive=True))
    if not files:
        print(f"No TRX test result files found for {label}.")
        sys.exit(0)
    rows = []
    tot = passed = failed = skipped = 0
    for fp in files:
        suite = os.path.basename(os.path.dirname(os.path.dirname(fp)))
        root = ET.parse(fp).getroot()
        c = root.find(".//t:Counters", ns)
        if c is None:
            continue
        t = int(c.attrib.get("total", 0))
        p = int(c.attrib.get("passed", 0))
        f = int(c.attrib.get("failed", 0))
        s = t - p - f
        tot += t; passed += p; failed += f; skipped += s
        icon = "✅" if f == 0 else "❌"
        rows.append(f"| `{suite}` | {icon} | {p} | {f} | {s} | {t} |")
    md = "\n".join([
        f"### {label}",
        "",
        "| Suite | Status | Passed | Failed | Skipped | Total |",
        "|---|:---:|---:|---:|---:|---:|",
        *rows,
        f"| **Total** | {'✅' if failed == 0 else '❌'} | **{passed}** | **{failed}** | **{skipped}** | **{tot}** |",
        "",
    ])
    if out_md:
        with open(out_md, "a", encoding="utf-8") as fh:
            fh.write(md + "\n")
    print(md)
    PYEOF

# Render .NET TRX test results into a concise Markdown summary table on Windows
[extension('.ps1')]
[group('test')]
[windows]
test-summary label="Test Results" out_md="":
    #!/usr/bin/env pwsh
    $ErrorActionPreference = "Stop"
    $files = Get-ChildItem -Path tests -Recurse -Filter "test-results.trx" -ErrorAction SilentlyContinue | Sort-Object FullName
    if (-not $files) { $files = Get-ChildItem -Path tests -Recurse -Filter "*.trx" -ErrorAction SilentlyContinue | Sort-Object FullName }
    if (-not $files) { Write-Host "No TRX test result files found for {{ label }}."; exit 0 }
    $rows = @(); $tot = 0; $passed = 0; $failed = 0; $skipped = 0
    foreach ($f in $files) {
      $suite = Split-Path (Split-Path $f.DirectoryName -Parent) -Leaf
      [xml]$doc = Get-Content -Raw -Path $f.FullName
      $c = $doc.TestRun.ResultSummary.Counters
      if ($null -eq $c) { continue }
      $t = [int]$c.total; $p = [int]$c.passed; $fl = [int]$c.failed; $s = $t - $p - $fl
      $tot += $t; $passed += $p; $failed += $fl; $skipped += $s
      $icon = if ($fl -eq 0) { "✅" } else { "❌" }
      $rows += "| ``$suite`` | $icon | $p | $fl | $s | $t |"
    }
    $totIcon = if ($failed -eq 0) { "✅" } else { "❌" }
    $lines = @("### {{ label }}", "", "| Suite | Status | Passed | Failed | Skipped | Total |", "|---|:---:|---:|---:|---:|---:|") + $rows + @("| **Total** | $totIcon | **$passed** | **$failed** | **$skipped** | **$tot** |", "")
    $md = ($lines -join "`n")
    if ("{{ out_md }}" -ne "") { Add-Content -Path "{{ out_md }}" -Value ($md + "`n") -Encoding utf8 }
    Write-Host $md

# Run .NET FFI and Avalonia Headless tests (assumes build-dotnet already ran)
[group('test')]
test-dotnet:
    {{ dotnet }} test CtrlShiftEsc.sln -c {{ config }} --no-build --blame-hang-timeout 90s --logger "trx;LogFileName=test-results.trx"

# Run fast .NET unit tests only (Managed FFI contracts + UI Category=Unit)
[group('test')]
test-unit:
    {{ dotnet }} test tests/ffi/CtrlShiftEsc.Managed.Tests/CtrlShiftEsc.Managed.Tests.csproj -c {{ config }} --blame-hang-timeout 60s
    {{ dotnet }} test tests/gui/CtrlShiftEsc.UI.Tests/CtrlShiftEsc.UI.Tests.csproj -c {{ config }} --blame-hang-timeout 60s --filter "Category=Unit"

# Run .NET headless UI integration tests (Category=Integration)
[group('test')]
test-integration:
    {{ dotnet }} test tests/gui/CtrlShiftEsc.UI.Tests/CtrlShiftEsc.UI.Tests.csproj -c {{ config }} --blame-hang-timeout 90s --filter "Category=Integration"

# Run Avalonia headless visual regression tests (Category=Visual)
[group('test')]
test-visual:
    {{ dotnet }} test tests/gui/CtrlShiftEsc.UI.Tests/CtrlShiftEsc.UI.Tests.csproj -c {{ config }} --blame-hang-timeout 90s --filter "Category=Visual"

# Run end-to-end tests (black-box CLI/process/desktop E2E + Avalonia Headless real-input GUI E2E)
[group('test')]
test-e2e:
    {{ dotnet }} test tests/e2e/CtrlShiftEsc.E2E.Tests/CtrlShiftEsc.E2E.Tests.csproj -c {{ config }} --blame-hang-timeout 90s
    {{ dotnet }} test tests/gui/CtrlShiftEsc.UI.Tests/CtrlShiftEsc.UI.Tests.csproj -c {{ config }} --blame-hang-timeout 90s --filter "Category=E2E"

# Run deep verification suite (Rust + FFI binary fuzz/stress + persistence/concurrency + 2500-proc stress/GC leak + 8-locale sweep + full E2E)
[group('test')]
test-deep target=default_target: (test-rust target)
    {{ dotnet }} test tests/ffi/CtrlShiftEsc.Managed.Tests/CtrlShiftEsc.Managed.Tests.csproj -c {{ config }} --blame-hang-timeout 90s --filter "FullyQualifiedName~ArenaReaderFuzzAndStressTests|FullyQualifiedName~NativeFfiIntegrationTests"
    {{ dotnet }} test tests/gui/CtrlShiftEsc.UI.Tests/CtrlShiftEsc.UI.Tests.csproj -c {{ config }} --blame-hang-timeout 120s --filter "FullyQualifiedName~PersistenceAndConcurrencyTests|FullyQualifiedName~DeepInteractiveE2ETests|FullyQualifiedName~StressLeakAndAllLocalesTests|Category=E2E"
    {{ dotnet }} test tests/e2e/CtrlShiftEsc.E2E.Tests/CtrlShiftEsc.E2E.Tests.csproj -c {{ config }} --blame-hang-timeout 120s

# Run concurrent Rust FFI and live native C# soak tests
[group('test')]
test-soak target=default_target:
    cargo test --manifest-path core/Cargo.toml {{ cargo_locked }} --workspace --target {{ target }} -- ffi_concurrent_sampling
    {{ dotnet }} test tests/ffi/CtrlShiftEsc.Managed.Tests/CtrlShiftEsc.Managed.Tests.csproj -c {{ config }} --blame-hang-timeout 90s --filter "FullyQualifiedName~ConcurrentSamplingRacingDispose"
    {{ dotnet }} test tests/gui/CtrlShiftEsc.UI.Tests/CtrlShiftEsc.UI.Tests.csproj -c {{ config }} --blame-hang-timeout 90s --filter "FullyQualifiedName~LiveNativeEndToEndSoak"

# Run .NET tests with XPlat code coverage (JSON + LCOV) and render a per-assembly summary
[group('test')]
[unix]
test-coverage out_md="":
    #!/usr/bin/env bash
    set -euo pipefail
    rm -rf TestResults/coverage
    {{ dotnet }} test CtrlShiftEsc.sln -c {{ config }} --no-build --blame-hang-timeout 90s \
      --collect:"XPlat Code Coverage;Format=json,lcov;ExcludeByFile=**/*.axaml,**/*.g.cs" \
      --results-directory TestResults/coverage
    python3 - "{{ out_md }}" << 'PYEOF'
    import glob, json, sys
    out_md = sys.argv[1]
    files = sorted(glob.glob("TestResults/coverage/**/coverage.json", recursive=True))
    if not files:
        print("No Coverlet JSON coverage reports generated.")
        sys.exit(1)
    # Union line and branch hits across test projects so shared assemblies aren't double-counted.
    pkg_lines = {}
    pkg_branches = {}
    for fp in files:
        with open(fp, encoding="utf-8") as fh:
            data = json.load(fh)
        for mod, src_files in data.items():
            if mod.endswith(".Tests.dll"):
                continue
            name = mod[:-4] if mod.endswith(".dll") else mod
            lm = pkg_lines.setdefault(name, {})
            bm = pkg_branches.setdefault(name, {})
            for fn, classes in src_files.items():
                if fn.endswith(".axaml") or fn.endswith(".g.cs"):
                    continue
                for metrics_by_method in classes.values():
                    for metrics in metrics_by_method.values():
                        for ln, hits in metrics.get("Lines", {}).items():
                            key = (fn, ln)
                            lm[key] = max(lm.get(key, 0), int(hits))
                        for br in metrics.get("Branches", []):
                            bkey = (fn, br.get("Line"), br.get("Offset"), br.get("Path"))
                            bm[bkey] = max(bm.get(bkey, 0), int(br.get("Hits", 0)))
    rows = []
    tot_lc = tot_lt = tot_bc = tot_bt = 0
    for name in sorted(pkg_lines):
        lm = pkg_lines[name]
        bm = pkg_branches.get(name, {})
        lc = sum(1 for h in lm.values() if h > 0)
        lt = len(lm)
        bc = sum(1 for h in bm.values() if h > 0)
        bt = len(bm)
        tot_lc += lc; tot_lt += lt; tot_bc += bc; tot_bt += bt
        lp = (100.0 * lc / lt) if lt else 0.0
        bp = (100.0 * bc / bt) if bt else 0.0
        rows.append(f"| `{name}` | {lp:.1f}% ({lc}/{lt}) | {bp:.1f}% ({bc}/{bt}) |")
    tlp = (100.0 * tot_lc / tot_lt) if tot_lt else 0.0
    tbp = (100.0 * tot_bc / tot_bt) if tot_bt else 0.0
    md = "\n".join([
        "### .NET Code Coverage",
        "",
        "| Assembly | Line Coverage | Branch Coverage |",
        "|---|---:|---:|",
        *rows,
        f"| **Total** | **{tlp:.1f}% ({tot_lc}/{tot_lt})** | **{tbp:.1f}% ({tot_bc}/{tot_bt})** |",
        "",
    ])
    if out_md:
        with open(out_md, "a", encoding="utf-8") as fh:
            fh.write(md + "\n")
    print(md)
    PYEOF

# Run .NET tests with verbose console output (ideal for containers and local debugging)
[group('test')]
test-dotnet-verbose:
    {{ dotnet }} test CtrlShiftEsc.sln -c {{ config }} --no-build --blame-hang-timeout 90s --logger "console;verbosity=normal"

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
        echo "--- Xvfb desktop binary self-test ---"
        timeout 60s xvfb-run -a -s "-screen 0 1280x800x24" dotnet run --project src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c Release --no-build -- --self-test /tmp/docker-selftest
        grep -q '"passed": true' /tmp/docker-selftest/report.json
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
    if [ -f core/Cargo.lock ]; then
      LOCK_MISMATCH="$(python3 - "${VERSION}" << 'PYEOF'
    import re, sys
    ver = sys.argv[1]
    crates = {"cse-cli", "ctrlshiftesc-core", "ctrlshiftesc-ffi", "ctrlshiftesc-platform"}
    with open("core/Cargo.lock", encoding="utf-8") as f:
        text = f.read()
    bad = []
    for b in text.split("\n[[package]]\n")[1:]:
        m = re.match(r'^name = "([^"]+)"\nversion = "([^"]+)"', b)
        if m and m.group(1) in crates and "\nsource = " not in b and m.group(2) != ver:
            bad.append(f"{m.group(1)}={m.group(2)}")
    print(", ".join(bad))
    PYEOF
      )"
      if [ -n "${LOCK_MISMATCH}" ]; then
        echo "ERROR: core/Cargo.lock versions (${LOCK_MISMATCH}) != tag version (${VERSION}); run 'just sync-cargo-lock'" >&2
        exit 1
      fi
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

# Publish self-contained .NET 10 NativeAOT desktop binary for a Unix target RID
[group('release')]
[unix]
publish version rid=default_rid out_dir="":
    {{ dotnet }} publish src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c {{ config }} -r {{ rid }} -p:PublishAot=true -p:StripSymbols=true -p:CopyOutputSymbolsToPublishDirectory=false -p:InvariantGlobalization=false -p:Version={{ version }} {{ if os() == "linux" { "-p:LinkerFlavor=lld" } else { "" } }} -o "{{ if out_dir == "" { "dist/publish-" + rid } else { out_dir } }}"

# Publish self-contained .NET 10 NativeAOT desktop binary for a Windows target RID
[group('release')]
[windows]
publish version rid=default_rid out_dir="":
    {{ dotnet }} publish src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c {{ config }} -r {{ rid }} -p:PublishAot=true -p:StripSymbols=true -p:CopyOutputSymbolsToPublishDirectory=false -p:InvariantGlobalization=false -p:Version={{ version }} -o "{{ if out_dir == "" { "dist/publish-" + rid } else { out_dir } }}"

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
    if [ -d "${APP_DIR}/Contents/MacOS/runtimes" ]; then
      find "${APP_DIR}/Contents/MacOS/runtimes" -type f -name "*.dylib" -exec mv -f {} "${APP_DIR}/Contents/MacOS/" \;
      rm -rf "${APP_DIR}/Contents/MacOS/runtimes"
    fi
    if [ -f "${REPO_ROOT}/src/CtrlShiftEsc.App/Assets/CtrlShiftEsc.icns" ]; then
      cp "${REPO_ROOT}/src/CtrlShiftEsc.App/Assets/CtrlShiftEsc.icns" "${APP_DIR}/Contents/Resources/CtrlShiftEsc.icns"
    fi
    if [ -f "${REPO_ROOT}/src/CtrlShiftEsc.App/Assets/Assets.car" ]; then
      cp "${REPO_ROOT}/src/CtrlShiftEsc.App/Assets/Assets.car" "${APP_DIR}/Contents/Resources/Assets.car"
    fi
    find "${APP_DIR}/Contents/MacOS" -type f \( -name "*.pdb" -o -name "*.dbg" \) -delete
    find "${APP_DIR}/Contents/MacOS" -name "*.dSYM" -exec rm -rf {} +

    if [ -f "${APP_DIR}/Contents/MacOS/CtrlShiftEsc.App" ] && [ ! -f "${APP_DIR}/Contents/MacOS/CtrlShiftEsc" ]; then
      mv "${APP_DIR}/Contents/MacOS/CtrlShiftEsc.App" "${APP_DIR}/Contents/MacOS/CtrlShiftEsc"
    fi
    chmod +x "${APP_DIR}/Contents/MacOS/CtrlShiftEsc"

    for req_lib in libctrlshiftesc_core.dylib libAvaloniaNative.dylib libSkiaSharp.dylib libHarfBuzzSharp.dylib libe_sqlite3.dylib; do
      if [ ! -f "${APP_DIR}/Contents/MacOS/${req_lib}" ]; then
        echo "ERROR: Missing required macOS native library '${req_lib}' in ${APP_DIR}/Contents/MacOS" >&2
        ls -la "${APP_DIR}/Contents/MacOS" >&2
        exit 1
      fi
    done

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
      <key>NSAppSleepDisabled</key>
      <true/>
      <key>NSSupportsAutomaticGraphicsSwitching</key>
      <true/>
    </dict>
    </plist>
    EOF

    # Clear any inherited xattrs (quarantine/FinderInfo) BEFORE signing; never run xattr -cr
    # after codesign because non-Mach-O files (.dll/.json) store their signature in xattrs.
    xattr -cr "${APP_DIR}" 2>/dev/null || true

    # Bottom-up signing (never codesign --deep): macOS requires every file in Contents/MacOS/
    # to be signed before sealing the outer .app bundle; NativeAOT needs zero JIT entitlements
    # under Hardened Runtime (--options runtime).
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
      while IFS= read -r -d '' f; do
        if file -b "$f" | grep -q 'Mach-O'; then
          codesign --force --options runtime --timestamp --sign "${SIGN_ID}" "$f"
        else
          codesign --force --timestamp --sign "${SIGN_ID}" "$f"
        fi
      done < <(find "${APP_DIR}/Contents/MacOS" -type f ! -name "CtrlShiftEsc" -print0)
      codesign --force --options runtime --timestamp --sign "${SIGN_ID}" "${APP_DIR}/Contents/MacOS/CtrlShiftEsc"
      codesign --force --options runtime --timestamp --sign "${SIGN_ID}" "${APP_DIR}"
    fi

    DMG_STAGE="${STAGE_DIR}/dmg-root"
    mkdir -p "${DMG_STAGE}"
    cp -a "${APP_DIR}" "${DMG_STAGE}/"
    ln -s /Applications "${DMG_STAGE}/Applications"
    touch "${DMG_STAGE}/.metadata_never_index"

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

    if [ "${SIGN_ID}" != "-" ]; then
      codesign --force --timestamp --sign "${SIGN_ID}" "${DMG_PATH}"
      if [ -n "${APPLE_API_KEY_PATH:-}" ] && [ -n "${APPLE_API_KEY_ID:-}" ] && [ -n "${APPLE_API_ISSUER_ID:-}" ]; then
        echo "Submitting ${DMG_PATH} to Apple notarytool..."
        xcrun notarytool submit "${DMG_PATH}" \
          --key "${APPLE_API_KEY_PATH}" \
          --key-id "${APPLE_API_KEY_ID}" \
          --issuer "${APPLE_API_ISSUER_ID}" \
          --wait
        xcrun stapler staple "${DMG_PATH}"
      fi
    fi

    echo "Built macOS DMG:"
    ls -lh "${DMG_PATH}"

# Package Linux release artifacts (reproducible portable .tar.gz and Debian .deb)
[group('release')]
[linux]
package version rid=default_rid publish_dir="" out_dir="dist/release":
    #!/usr/bin/env bash
    set -euo pipefail
    VERSION="{{ version }}"
    RID="{{ rid }}"
    PUBLISH_DIR="{{ if publish_dir == "" { "dist/publish-" + rid } else { publish_dir } }}"
    OUT_DIR="{{ out_dir }}"
    REPO_ROOT="{{ justfile_directory() }}"
    SOURCE_DATE_EPOCH="${SOURCE_DATE_EPOCH:-$(git log -1 --format=%ct 2>/dev/null || date +%s)}"
    RELEASE_DATE="$(date -u -d "@${SOURCE_DATE_EPOCH}" +%Y-%m-%d 2>/dev/null || date -u +%Y-%m-%d)"
    export SOURCE_DATE_EPOCH
    mkdir -p "${OUT_DIR}"

    STAGE="$(mktemp -d)"
    trap 'rm -rf "${STAGE}"' EXIT

    PKG_DIR="${STAGE}/CtrlShiftEsc-${RID}"
    mkdir -p "${PKG_DIR}"
    cp -a "${PUBLISH_DIR}/." "${PKG_DIR}/"
    if [ -d "${PKG_DIR}/runtimes" ]; then
      find "${PKG_DIR}/runtimes" -type f -name "*.so*" -exec mv -f {} "${PKG_DIR}/" \;
      rm -rf "${PKG_DIR}/runtimes"
    fi
    find "${PKG_DIR}" -type f \( -name '*.pdb' -o -name '*.dbg' \) -delete
    find "${PKG_DIR}" -name '*.dSYM' -exec rm -rf {} +
    if [ -f "${PKG_DIR}/CtrlShiftEsc" ] && [ ! -f "${PKG_DIR}/ctrlshiftesc" ]; then
      ln -sf CtrlShiftEsc "${PKG_DIR}/ctrlshiftesc"
    elif [ -f "${PKG_DIR}/CtrlShiftEsc.App" ] && [ ! -f "${PKG_DIR}/ctrlshiftesc" ]; then
      mv "${PKG_DIR}/CtrlShiftEsc.App" "${PKG_DIR}/ctrlshiftesc"
    fi
    chmod +x "${PKG_DIR}/CtrlShiftEsc" "${PKG_DIR}/ctrlshiftesc" 2>/dev/null || true

    for req_lib in libctrlshiftesc_core.so libSkiaSharp.so libHarfBuzzSharp.so libe_sqlite3.so; do
      if [ ! -f "${PKG_DIR}/${req_lib}" ]; then
        echo "ERROR: Missing required Linux native library '${req_lib}' in ${PKG_DIR}" >&2
        ls -la "${PKG_DIR}" >&2
        exit 1
      fi
    done

    tar --sort=name --mtime="@${SOURCE_DATE_EPOCH}" --owner=0 --group=0 --numeric-owner \
      -C "${STAGE}" -cf - "CtrlShiftEsc-${RID}" | gzip -n -9 > "${OUT_DIR}/CtrlShiftEsc-${RID}.tar.gz"

    if command -v dpkg-deb >/dev/null 2>&1; then
      case "${RID}" in
        linux-x64)   DEB_ARCH="amd64" ;;
        linux-arm64) DEB_ARCH="arm64" ;;
        *)           DEB_ARCH="amd64" ;;
      esac
      # Debian policy: pre-release versions use tilde (~) so 0.17.0~rc.1 < 0.17.0
      DEB_VERSION="${VERSION/-/\~}"
      DEB_ROOT="${STAGE}/deb"
      mkdir -p "${DEB_ROOT}/DEBIAN" \
               "${DEB_ROOT}/usr/lib/ctrlshiftesc" \
               "${DEB_ROOT}/usr/bin" \
               "${DEB_ROOT}/usr/share/applications" \
               "${DEB_ROOT}/usr/share/metainfo" \
               "${DEB_ROOT}/usr/share/doc/ctrlshiftesc" \
               "${DEB_ROOT}/usr/share/icons/hicolor/scalable/apps"

      cp -a "${PKG_DIR}/." "${DEB_ROOT}/usr/lib/ctrlshiftesc/"
      ln -s /usr/lib/ctrlshiftesc/ctrlshiftesc "${DEB_ROOT}/usr/bin/ctrlshiftesc"
      if [ -f "${REPO_ROOT}/assets/icons/app-icon.svg" ]; then
        cp "${REPO_ROOT}/assets/icons/app-icon.svg" "${DEB_ROOT}/usr/share/icons/hicolor/scalable/apps/ctrlshiftesc.svg"
      fi
      if [ -f "${REPO_ROOT}/LICENSE" ]; then
        cp "${REPO_ROOT}/LICENSE" "${DEB_ROOT}/usr/share/doc/ctrlshiftesc/copyright"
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
      <developer id="io.github.karanocave">
        <name>CtrlShiftEsc Contributors</name>
      </developer>
      <description>
        <p>CtrlShiftEsc is an open-source, high-performance desktop task manager built with a native Rust telemetry core and Avalonia Fluent 2 UI.</p>
      </description>
      <metadata_license>MIT</metadata_license>
      <project_license>MIT</project_license>
      <content_rating type="oars-1.1" />
      <launchable type="desktop-id">ctrlshiftesc.desktop</launchable>
      <url type="homepage">https://github.com/KaranocaVe/CtrlShiftEsc</url>
      <url type="bugtracker">https://github.com/KaranocaVe/CtrlShiftEsc/issues</url>
      <releases>
        <release version="${VERSION}" date="${RELEASE_DATE}" />
      </releases>
    </component>
    EOF

      INSTALLED_KB="$(du -sk "${DEB_ROOT}/usr" | awk '{ print $1 }')"

      cat > "${DEB_ROOT}/DEBIAN/control" <<EOF
    Package: ctrlshiftesc
    Version: ${DEB_VERSION}
    Section: utils
    Priority: optional
    Architecture: ${DEB_ARCH}
    Installed-Size: ${INSTALLED_KB}
    Homepage: https://github.com/KaranocaVe/CtrlShiftEsc
    Depends: zlib1g, libx11-6, libice6, libsm6, libfontconfig1, libfreetype6, libicu80 | libicu79 | libicu78 | libicu76 | libicu74 | libicu72 | libicu70 | libicu67 | libicu66
    Recommends: libgl1 | libegl1
    Maintainer: CtrlShiftEsc Contributors <noreply@github.com>
    Description: Modern cross-platform desktop task manager
     CtrlShiftEsc is an open-source, high-performance desktop task manager
     powered by a Rust telemetry core and Avalonia Fluent 2 UI.
    EOF

      find "${DEB_ROOT}" -exec touch -h -d "@${SOURCE_DATE_EPOCH}" {} +
      dpkg-deb --build --root-owner-group "${DEB_ROOT}" "${OUT_DIR}/ctrlshiftesc-${DEB_ARCH}.deb"
    fi

    ls -lh "${OUT_DIR}"

# Package Windows release artifact (NativeAOT portable .zip, stripped of PDBs, with optional Authenticode signing)
[extension('.ps1')]
[group('release')]
[windows]
package version rid=default_rid publish_dir="" out_dir="dist/release":
    #!/usr/bin/env pwsh
    $ErrorActionPreference = "Stop"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $Rid = "{{ rid }}"
    $PublishDir = [System.IO.Path]::GetFullPath("{{ if publish_dir == "" { "dist/publish-" + rid } else { publish_dir } }}")
    $OutDir = [System.IO.Path]::GetFullPath("{{ out_dir }}")

    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
    $StageRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("cse-pkg-" + [System.Guid]::NewGuid().ToString("N"))
    $PkgDir = Join-Path $StageRoot "CtrlShiftEsc-$Rid"
    try {
        New-Item -ItemType Directory -Force -Path $PkgDir | Out-Null
        Copy-Item -Path (Join-Path $PublishDir "*") -Destination $PkgDir -Recurse -Force

        # Flatten runtimes/<rid>/native/*.dll into package root so layout is 100% flat
        $RuntimesDir = Join-Path $PkgDir "runtimes"
        if (Test-Path $RuntimesDir) {
            Get-ChildItem -Path $RuntimesDir -Recurse -File -Filter "*.dll" | ForEach-Object {
                Move-Item -Path $_.FullName -Destination (Join-Path $PkgDir $_.Name) -Force
            }
            Remove-Item -Path $RuntimesDir -Recurse -Force
        }

        # Strip all debug symbols (~100 MB libSkiaSharp.pdb + libHarfBuzzSharp.pdb + managed PDBs)
        Get-ChildItem -Path $PkgDir -Recurse -File | Where-Object { $_.Extension -in @(".pdb", ".dbg", ".xml") } | Remove-Item -Force

        foreach ($req in @("CtrlShiftEsc.exe", "ctrlshiftesc_core.dll", "libSkiaSharp.dll", "libHarfBuzzSharp.dll", "av_libglesv2.dll", "e_sqlite3.dll")) {
            if (-not (Test-Path (Join-Path $PkgDir $req))) {
                Get-ChildItem -Path $PkgDir | Format-Table Name, Length
                throw "Missing required Windows NativeAOT payload file '$req' in $PkgDir"
            }
        }

        $ExePath = Join-Path $PkgDir "CtrlShiftEsc.exe"
        $CoreDllPath = Join-Path $PkgDir "ctrlshiftesc_core.dll"
        if ($env:WINDOWS_SIGN_PFX_PATH -and (Test-Path $env:WINDOWS_SIGN_PFX_PATH)) {
            $SignTool = Get-Command signtool.exe -ErrorAction SilentlyContinue
            if (-not $SignTool) {
                $SignTool = Get-ChildItem "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | Select-Object -First 1
            }
            if (-not $SignTool) { throw "WINDOWS_SIGN_PFX_PATH set, but signtool.exe not found." }
            $TsUrl = if ($env:WINDOWS_TIMESTAMP_URL) { $env:WINDOWS_TIMESTAMP_URL } else { "http://timestamp.digicert.com" }
            foreach ($targetBin in @($ExePath, $CoreDllPath)) {
                $ArgsList = @("sign", "/fd", "SHA256", "/tr", $TsUrl, "/td", "SHA256", "/f", $env:WINDOWS_SIGN_PFX_PATH)
                if ($env:WINDOWS_SIGN_PFX_PASSWORD) { $ArgsList += @("/p", $env:WINDOWS_SIGN_PFX_PASSWORD) }
                $ArgsList += $targetBin
                & $SignTool.FullName @ArgsList
                if ($LASTEXITCODE -ne 0) { throw "signtool.exe failed for $targetBin with exit code $LASTEXITCODE" }
            }
        }

        $OutZip = Join-Path $OutDir "CtrlShiftEsc-$Rid.zip"
        if (Test-Path $OutZip) { Remove-Item -Force $OutZip }
        [System.IO.Compression.ZipFile]::CreateFromDirectory(
            $PkgDir,
            $OutZip,
            [System.IO.Compression.CompressionLevel]::Optimal,
            $true)

        Write-Host "Built Windows NativeAOT portable archive: $OutZip"
        Get-ChildItem -Path $PkgDir | Format-Table Name, Length
        Get-Item $OutZip | Format-Table Name, Length
    } finally {
        if (Test-Path $StageRoot) { Remove-Item -Recurse -Force $StageRoot }
    }

# Update Homebrew Tap cask (KaranocaVe/homebrew-tap) with SHA-256, syntax, and live URL validation
[group('release')]
[unix]
update-tap version arm64_sha x64_sha tap_repo="KaranocaVe/homebrew-tap":
    #!/usr/bin/env bash
    set -euo pipefail
    VERSION="{{ version }}"
    ARM64_SHA="{{ arm64_sha }}"
    X64_SHA="{{ x64_sha }}"
    TAP_REPO="{{ tap_repo }}"

    if [[ ! "${ARM64_SHA}" =~ ^[0-9a-f]{64}$ ]] || [[ ! "${X64_SHA}" =~ ^[0-9a-f]{64}$ ]]; then
      echo "ERROR: Invalid SHA-256 digest(s) passed to update-tap (arm64='${ARM64_SHA}', x64='${X64_SHA}')" >&2
      exit 1
    fi

    # Verify both published DMG URLs return HTTP 200 before mutating the tap
    for arch in arm64 x64; do
      DMG_URL="https://github.com/KaranocaVe/CtrlShiftEsc/releases/download/v${VERSION}/CtrlShiftEsc-osx-${arch}.dmg"
      OK=false
      for attempt in 1 2 3 4 5; do
        if curl -fsIL --retry 2 --max-time 20 "${DMG_URL}" >/dev/null; then
          OK=true
          break
        fi
        sleep 3
      done
      if [ "${OK}" != "true" ]; then
        echo "ERROR: Published release URL not reachable (HTTP 200): ${DMG_URL}" >&2
        exit 1
      fi
    done

    TMP_TAP="$(mktemp -d)"
    trap 'rm -rf "${TMP_TAP}"' EXIT

    AUTH_ARGS=()
    if [ -n "${HOMEBREW_TAP_TOKEN:-}" ]; then
      BASIC_AUTH="$(printf 'x-access-token:%s' "${HOMEBREW_TAP_TOKEN}" | base64 | tr -d '\n')"
      AUTH_ARGS=(-c "http.https://github.com/.extraheader=AUTHORIZATION: basic ${BASIC_AUTH}")
      git "${AUTH_ARGS[@]}" clone --depth 1 "https://github.com/${TAP_REPO}.git" "${TMP_TAP}"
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

    ruby -c "${TMP_TAP}/Casks/ctrlshiftesc.rb"

    cd "${TMP_TAP}"
    git config user.name "${GIT_AUTHOR_NAME:-github-actions[bot]}"
    git config user.email "${GIT_AUTHOR_EMAIL:-41898282+github-actions[bot]@users.noreply.github.com}"
    git add Casks/ctrlshiftesc.rb
    if git diff --cached --quiet; then
      echo "Homebrew tap already up to date for v${VERSION}."
      exit 0
    fi
    git commit -m "chore(ctrlshiftesc): update cask to ${VERSION}"
    if [ "${#AUTH_ARGS[@]}" -gt 0 ]; then
      git "${AUTH_ARGS[@]}" push origin HEAD:main
    else
      GIT_SSH_COMMAND="ssh -o ClearAllForwardings=yes" git push origin HEAD:main
    fi
    echo "Updated ${TAP_REPO} to v${VERSION}."

# Build, stage, publish, and package native release artifacts in one step
[group('release')]
release-package version rid=default_rid target=default_target lib=default_lib out_dir="dist/release": (build-rust target) (stage rid target lib) (publish version rid) (package version rid "" out_dir)

# Generate deterministic SHA256SUMS.txt for release artifacts in a directory
[group('release')]
[unix]
checksums dir="dist/all":
    #!/usr/bin/env bash
    set -euo pipefail
    cd "{{ dir }}"
    rm -f SHA256SUMS.txt
    FILES=()
    while IFS= read -r f; do
      FILES+=("$f")
    done < <(LC_ALL=C python3 -c 'import os; print("\n".join(sorted(f for f in os.listdir(".") if os.path.isfile(f) and not f.startswith("SHA256SUMS.txt"))))')
    if command -v sha256sum >/dev/null 2>&1; then
      sha256sum -- "${FILES[@]}" > SHA256SUMS.txt
    else
      shasum -a 256 -- "${FILES[@]}" > SHA256SUMS.txt
    fi
    cat SHA256SUMS.txt

# End-to-end verification of a packaged macOS release DMG (checksum, UDZO verify, mount, codesign, arch, live --self-test)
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
      if hdiutil attach "${DMG}" -noautoopen -nobrowse -readonly -mountpoint "${MNT_DIR}"; then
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
    if codesign -dv "${APP_BUNDLE}" 2>&1 | grep -q 'Authority=Developer ID Application:'; then
      spctl --assess --type execute --verbose "${APP_BUNDLE}"
      xcrun stapler validate "${DMG}"
    fi

    FILE_INFO="$(file "${APP_BIN}")"
    echo "Binary info: ${FILE_INFO}"
    EXPECTED_ARCH="$( [ "${RID}" = "osx-arm64" ] && echo "arm64" || echo "x86_64" )"
    if ! grep -q "${EXPECTED_ARCH}" <<< "${FILE_INFO}"; then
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
    size_mb = round(int(size_bytes) / (1024 * 1024), 1)
    size_ok = size_mb <= 60.0
    meta = {
        "rid": rid,
        "artifact": artifact,
        "packageSizeMb": size_mb,
        "checksumStatus": sha_ok,
        "installerCheck": "nativeaot-dmg + codesign-strict + assets-car",
        "exitCode": app_exit if (new_crashes == 0 and size_ok) else (app_exit or 1),
        "crashReports": new_crashes,
    }
    if not size_ok:
        meta["installerError"] = f"DMG size {size_mb} MB exceeded 60.0 MB NativeAOT budget"
    with open(os.path.join(out_dir, "package-meta.json"), "w", encoding="utf-8") as f:
        json.dump(meta, f, indent=2)
    report_path = os.path.join(out_dir, "report.json")
    if app_exit != 0 or new_crashes > 0 or not size_ok or not os.path.isfile(report_path):
        print(f"ERROR: Self-test failed (exit={app_exit}, crashes={new_crashes}, sizeMb={size_mb}, report_exists={os.path.isfile(report_path)})", file=sys.stderr)
        sys.exit(1)
    with open(report_path, encoding="utf-8") as f:
        rep = json.load(f)
    if not rep.get("passed"):
        print("ERROR: report.json indicates passed=false:", rep.get("errors"), file=sys.stderr)
        sys.exit(1)
    print(f"Verified {artifact} cleanly ({size_mb} MB, start={rep['coldStartToFirstFrameMs']}ms, ws={rep['workingSetMb']}MB).")
    PYEOF

# End-to-end verification of packaged Linux release artifacts (.deb metadata/install/uninstall + .tar.gz + xvfb --self-test)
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

    json_passed() {
      python3 -c 'import json, sys; d = json.load(open(sys.argv[1], encoding="utf-8")); sys.exit(0 if d.get("passed") is True else 1)' "$1" 2>/dev/null
    }

    # 1. Install .deb FIRST on a clean runner so DEBIAN/control Depends are genuinely exercised
    DEB_EXIT=0
    DEB_OK="skipped"
    INSTALL_ERR=""
    if command -v apt-get >/dev/null 2>&1; then
      DEB_OK="false"
      dpkg-deb --info "${DEB_PKG}"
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
        test -f /usr/share/doc/ctrlshiftesc/copyright
        if command -v desktop-file-validate >/dev/null 2>&1; then
          desktop-file-validate /usr/share/applications/ctrlshiftesc.desktop
        fi
        if command -v appstreamcli >/dev/null 2>&1; then
          appstreamcli validate --no-net /usr/share/metainfo/io.github.karanocave.ctrlshiftesc.metainfo.xml
        fi
        set +e
        timeout 90s xvfb-run -a -s "-screen 0 1280x800x24" /usr/bin/ctrlshiftesc --self-test "${OUT_DIR}"
        DEB_EXIT=$?
        set -e
        if [ "${DEB_EXIT}" -eq 0 ] && json_passed "${OUT_DIR}/report.json"; then
          DEB_OK="true"
        fi
        sudo apt-get remove -y ctrlshiftesc >/dev/null 2>&1 || true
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
    if [ "${DEB_OK}" != "true" ] && [ ! -f "${OUT_DIR}/report.json" ]; then
      TAR_OUT="${OUT_DIR}"
    fi
    set +e
    timeout 90s xvfb-run -a -s "-screen 0 1280x800x24" "${TAR_BIN}" --self-test "${TAR_OUT}"
    TAR_EXIT=$?
    set -e
    TAR_OK="false"
    if [ "${TAR_EXIT}" -eq 0 ] && json_passed "${TAR_OUT}/report.json"; then
      TAR_OK="true"
    fi

    INST_CHECK="deb-install=${DEB_OK}, tar.gz=${TAR_OK}"
    TAR_BYTES="$(stat -c%s "${TARBALL}")"
    DEB_BYTES="$(stat -c%s "${DEB_PKG}")"
    python3 - "${OUT_DIR}" "${RID}" "CtrlShiftEsc-${RID}.tar.gz + ctrlshiftesc-${DEB_ARCH}.deb" "${TAR_BYTES}" "${DEB_BYTES}" "${SHA_OK}" "${INST_CHECK}" "${DEB_EXIT}" "${TAR_EXIT}" "${DEB_OK}" "${TAR_OK}" "${INSTALL_ERR}" << 'PYEOF'
    import json, os, sys
    out_dir, rid, artifact, tar_bytes, deb_bytes, sha_ok, inst_check, deb_exit, tar_exit, deb_ok, tar_ok, install_err = sys.argv[1:]
    deb_exit, tar_exit = int(deb_exit), int(tar_exit)
    tar_mb = round(int(tar_bytes) / (1024 * 1024), 1)
    deb_mb = round(int(deb_bytes) / (1024 * 1024), 1)
    size_ok = tar_mb <= 60.0 and deb_mb <= 60.0
    all_ok = (deb_ok in ("true", "skipped")) and (tar_ok == "true") and size_ok
    meta = {
        "rid": rid,
        "artifact": artifact,
        "packageSizeMb": tar_mb,
        "debSizeMb": deb_mb,
        "checksumStatus": sha_ok,
        "installerCheck": inst_check,
        "exitCode": 0 if all_ok else (deb_exit or tar_exit or 1),
    }
    if install_err:
        meta["installerError"] = install_err
    elif not size_ok:
        meta["installerError"] = f"Package size exceeded 60.0 MB NativeAOT budget (tar.gz={tar_mb} MB, deb={deb_mb} MB)"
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
    print(f"Verified {artifact} cleanly (tar={tar_mb} MB, deb={deb_mb} MB, start={rep['coldStartToFirstFrameMs']}ms, ws={rep['workingSetMb']}MB).")
    PYEOF

# End-to-end verification of packaged Windows NativeAOT portable .zip (checksum, extract, payload/PE arch/metadata/signature, live --self-test)
[extension('.ps1')]
[group('release')]
[windows]
verify-package rid=default_rid artifacts_dir="dist/release" out_dir="dist/verify":
    #!/usr/bin/env pwsh
    $ErrorActionPreference = "Stop"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $Rid = "{{ rid }}"
    $ArtDir = [System.IO.Path]::GetFullPath("{{ artifacts_dir }}")
    $OutDir = [System.IO.Path]::GetFullPath("{{ out_dir }}")
    $ZipName = "CtrlShiftEsc-$Rid.zip"
    $ZipPath = Join-Path $ArtDir $ZipName
    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

    if (-not (Test-Path $ZipPath)) {
        throw "Missing Windows release artifact: $ZipPath"
    }

    $ShaStatus = "skipped"
    $SumsPath = Join-Path $ArtDir "SHA256SUMS.txt"
    if (Test-Path $SumsPath) {
        $Line = Get-Content $SumsPath | Where-Object { $_ -match "\s+$([regex]::Escape($ZipName))$" } | Select-Object -First 1
        if (-not $Line) { throw "SHA256SUMS.txt missing entry for $ZipName" }
        $Expected = ($Line -split '\s+')[0].ToLowerInvariant()
        $Actual = (Get-FileHash -Algorithm SHA256 -Path $ZipPath).Hash.ToLowerInvariant()
        if ($Expected -ne $Actual) {
            throw "SHA-256 mismatch for $ZipName (expected=$Expected, actual=$Actual)"
        }
        $ShaStatus = "verified"
    }

    $ZipInfo = Get-Item $ZipPath
    $SizeMb = [Math]::Round($ZipInfo.Length / 1MB, 1)
    if ($SizeMb -gt 60.0) {
        throw "Windows NativeAOT portable archive size $SizeMb MB exceeded 60.0 MB budget"
    }

    $TmpWork = Join-Path ([System.IO.Path]::GetTempPath()) ("cse-verify-" + [System.Guid]::NewGuid().ToString("N"))
    try {
        [System.IO.Compression.ZipFile]::ExtractToDirectory($ZipPath, $TmpWork)
        $AppDir = Join-Path $TmpWork "CtrlShiftEsc-$Rid"
        if (-not (Test-Path $AppDir)) {
            $AppDir = $TmpWork
        }

        $LeftoverPdbs = @(Get-ChildItem -Path $TmpWork -Recurse -File -Filter "*.pdb")
        if ($LeftoverPdbs.Count -gt 0) {
            throw "Unexpected PDB file(s) found inside $ZipName`: $(($LeftoverPdbs | ForEach-Object Name) -join ', ')"
        }

        foreach ($req in @("CtrlShiftEsc.exe", "ctrlshiftesc_core.dll", "libSkiaSharp.dll", "libHarfBuzzSharp.dll", "av_libglesv2.dll", "e_sqlite3.dll")) {
            if (-not (Test-Path (Join-Path $AppDir $req))) {
                throw "Missing required NativeAOT payload file '$req' after extracting $ZipName"
            }
        }

        $ExePath = Join-Path $AppDir "CtrlShiftEsc.exe"

        # Verify PE machine architecture (0x8664 = AMD64, 0xAA64 = ARM64)
        $fs = [System.IO.File]::OpenRead($ExePath)
        try {
            $br = [System.IO.BinaryReader]::new($fs)
            $fs.Seek(0x3C, [System.IO.SeekOrigin]::Begin) | Out-Null
            $peOffset = $br.ReadInt32()
            $fs.Seek($peOffset, [System.IO.SeekOrigin]::Begin) | Out-Null
            $peSig = $br.ReadUInt32()
            if ($peSig -ne 0x00004550) { throw "Invalid PE signature in CtrlShiftEsc.exe" }
            $machine = $br.ReadUInt16()
        } finally {
            $fs.Dispose()
        }
        $ExpectedMachine = if ($Rid -eq "win-arm64") { [uint16]0xAA64 } else { [uint16]0x8664 }
        if ($machine -ne $ExpectedMachine) {
            throw ("PE architecture mismatch in CtrlShiftEsc.exe: expected 0x{0:X4}, got 0x{1:X4}" -f $ExpectedMachine, $machine)
        }

        # Verify PE VersionInfo & Authenticode signature status
        $FileInfo = Get-Item $ExePath
        $VerInfo = $FileInfo.VersionInfo
        if ($VerInfo.ProductName -ne "CtrlShiftEsc") {
            throw "Unexpected PE ProductName '$($VerInfo.ProductName)' in CtrlShiftEsc.exe (expected 'CtrlShiftEsc')"
        }
        $AuthSig = Get-AuthenticodeSignature -FilePath $ExePath
        $SigStatus = "$($AuthSig.Status)"
        if ($AuthSig.Status -notin @("Valid", "NotSigned")) {
            throw "Corrupt/invalid Authenticode signature on CtrlShiftEsc.exe: $($AuthSig.Status) ($($AuthSig.StatusMessage))"
        }

        Write-Host ("Launching packaged Windows NativeAOT binary: {0} (zip={1} MB, exe={2} MB, PE=0x{3:X4}, v={4}, sig={5})" -f $ExePath, $SizeMb, [Math]::Round($FileInfo.Length / 1MB, 1), $machine, $VerInfo.ProductVersion, $SigStatus)

        $StdoutLog = Join-Path $OutDir "stdout.log"
        $StderrLog = Join-Path $OutDir "stderr.log"
        $Proc = Start-Process -FilePath $ExePath -WorkingDirectory $AppDir -ArgumentList @("--self-test", $OutDir) -PassThru -NoNewWindow -RedirectStandardOutput $StdoutLog -RedirectStandardError $StderrLog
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
            artifact = $ZipName
            packageSizeMb = $SizeMb
            checksumStatus = $ShaStatus
            authenticodeStatus = $SigStatus
            productVersion = $VerInfo.ProductVersion
            installerCheck = ("nativeaot-zip + pe-0x{0:X4} + sig={1}" -f $machine, $SigStatus)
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
        Write-Host "Verified $ZipName cleanly ($SizeMb MB, start=$($Report.coldStartToFirstFrameMs)ms, ws=$($Report.workingSetMb)MB)."
    } finally {
        if (Test-Path $TmpWork) { Remove-Item -Recurse -Force $TmpWork }
    }

# Aggregate per-platform verification reports into Markdown summary, summary.json (with perf deltas), and visual contact-sheet.png
[group('release')]
[unix]
verify-report reports_dir tag out_md="dist/verification-summary.md" run_url="" failure_headline="VERIFICATION FAILED — RELEASE WITHDRAWN" prev_metrics_json="":
    #!/usr/bin/env bash
    set -euo pipefail
    python3 - "{{ reports_dir }}" "{{ tag }}" "{{ out_md }}" "{{ run_url }}" "{{ failure_headline }}" "{{ prev_metrics_json }}" << 'PYEOF'
    import json, os, sys

    reports_dir, tag, out_md, run_url, failure_headline, prev_metrics_path = sys.argv[1:]
    expected_rids = ["osx-arm64", "osx-x64", "win-x64", "win-arm64", "linux-x64", "linux-arm64"]

    prev_metrics = {}
    prev_tag = ""
    if prev_metrics_path and os.path.isfile(prev_metrics_path):
        try:
            prev_data = json.load(open(prev_metrics_path, encoding="utf-8"))
            prev_tag = prev_data.get("tag", "")
            prev_metrics = prev_data.get("metrics", {}) or {}
        except Exception:
            prev_metrics = {}

    def fmt_delta(cur, prev, unit, warn_pct=None):
        if prev is None or prev <= 0:
            return ""
        diff = cur - prev
        pct = (diff / prev) * 100.0
        sign = "+" if diff >= 0 else ""
        flag = " ⚠️" if (warn_pct is not None and pct > warn_pct) else ""
        return f" ({sign}{diff:.0f} {unit}{flag})" if unit == "ms" else f" ({sign}{diff:.1f} {unit}{flag})"

    rows = []
    shot_rows = []
    all_passed = True
    failures = []
    platform_results = {}
    metrics_map = {}
    contact_entries = []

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
        size_mb = meta.get("packageSizeMb")
        prev = prev_metrics.get(rid, {})
        size_s = f"{size_mb:.1f} MB{fmt_delta(size_mb, prev.get('packageSizeMb'), 'MB', warn_pct=15)}" if size_mb is not None else "—"
        sha_s = meta.get("checksumStatus", "—")
        if rep:
            start_ms = rep.get("coldStartToFirstFrameMs", 0)
            p50_ms = rep.get("sampleP50Ms", 0)
            max_ms = rep.get("sampleMaxMs", 0)
            ws_mb = rep.get("workingSetMb", 0)
            gc_mb = rep.get("gcHeapMb", 0)
            metrics_map[rid] = {
                "packageSizeMb": size_mb,
                "debSizeMb": meta.get("debSizeMb"),
                "coldStartToFirstSnapshotMs": rep.get("coldStartToFirstSnapshotMs", 0),
                "coldStartToFirstFrameMs": start_ms,
                "sampleP50Ms": p50_ms,
                "sampleMaxMs": max_ms,
                "workingSetMb": ws_mb,
                "gcHeapMb": gc_mb,
                "processCount": rep.get("processCount", 0),
            }
            start_s = f"{start_ms:.0f} ms{fmt_delta(start_ms, prev.get('coldStartToFirstFrameMs'), 'ms', warn_pct=30)}"
            p50_s = f"{p50_ms:.1f} / {max_ms:.1f} ms"
            ws_s = f"{ws_mb:.1f} MB{fmt_delta(ws_mb, prev.get('workingSetMb'), 'MB', warn_pct=25)} (GC {gc_mb:.1f} MB)"
            tele_s = f"{rep.get('processCount', 0)} procs · {rep.get('logicalCores', 0)} cores · {rep.get('totalMemoryGb', 0):.0f} GB"
            shots = rep.get("screenshots", [])
            valid_shots = sum(1 for s in shots if s.get("valid"))
            shot_s = f"{valid_shots}/{len(shots)} valid"
            rid_shots = []
            for s in shots:
                shot_rows.append(
                    f"| `{rid}` | {s.get('page', '?')} | `{s.get('fileName', '?')}` | "
                    f"{s.get('width', 0)}×{s.get('height', 0)} | {s.get('meanLuminance', 0):.1f} | {s.get('luminanceStdDev', 0):.1f} | "
                    f"{s.get('distinctColors', 0)} | {'✅' if s.get('valid') else '❌'} |"
                )
                sp = os.path.join(sub, s.get("fileName", ""))
                if os.path.isfile(sp):
                    rid_shots.append((s.get("page", "?"), sp, bool(s.get("valid"))))
            if rid_shots:
                contact_entries.append((rid, passed, rid_shots))
        else:
            start_s = p50_s = ws_s = tele_s = shot_s = "—"

        rows.append(f"| `{rid}` | {status} | `{artifact}` ({size_s}) | {sha_s} | {start_s} | {p50_s} | {ws_s} | {tele_s} | {shot_s} |")

    passed_count = sum(1 for v in platform_results.values() if v)
    lines = [
        f"## Release Verification Report — `{tag}`",
        "",
        f"**Overall Result:** {'✅ ALL 6/6 PLATFORMS PASSED' if all_passed else f'❌ {passed_count}/6 PASSED — {failure_headline}'}",
    ]
    if prev_tag:
        lines.append(f"**Performance Baseline:** Compared against `{prev_tag}`")
    if run_url:
        lines.append(f"**Workflow Run, Contact Sheet & Screenshots Bundle:** [View run & download `release-verification-report-{tag}`]({run_url})")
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
            "| Platform | Page | File | Resolution | Mean Lum | Lum StdDev | Distinct Colors | Valid |",
            "|---|---|---|---:|---:|---:|---:|:---:|",
            *shot_rows,
            "",
            "</details>",
            "",
        ])

    out_abs = os.path.abspath(out_md)
    out_dir_abs = os.path.dirname(out_abs)
    os.makedirs(out_dir_abs, exist_ok=True)
    md_text = "\n".join(lines) + "\n"
    with open(out_abs, "w", encoding="utf-8") as f:
        f.write(md_text)

    summary_json = {
        "tag": tag,
        "previousTag": prev_tag,
        "allPassed": all_passed,
        "passedCount": passed_count,
        "totalCount": len(expected_rids),
        "platforms": platform_results,
        "metrics": metrics_map,
        "failures": {rid: errs for rid, errs in failures},
    }
    with open(os.path.join(out_dir_abs, "summary.json"), "w", encoding="utf-8") as f:
        json.dump(summary_json, f, indent=2)

    # Optionally stitch a single visual contact-sheet.png (platforms x pages) when Pillow is available
    try:
        from PIL import Image, ImageDraw
        if contact_entries:
            cols = max(len(e[2]) for e in contact_entries)
            tw, th, header_h, pad = 320, 200, 26, 8
            canvas_w = pad + cols * (tw + pad)
            canvas_h = pad + len(contact_entries) * (th + header_h + pad)
            sheet = Image.new("RGB", (canvas_w, canvas_h), (24, 24, 28))
            draw = ImageDraw.Draw(sheet)
            for r_idx, (rid, ok, shots) in enumerate(contact_entries):
                y0 = pad + r_idx * (th + header_h + pad)
                for c_idx, (page, img_path, valid) in enumerate(shots):
                    x0 = pad + c_idx * (tw + pad)
                    badge_col = (38, 128, 72) if valid else (180, 48, 48)
                    draw.rectangle([x0, y0, x0 + tw - 1, y0 + header_h - 2], fill=badge_col)
                    draw.text((x0 + 6, y0 + 6), f"{rid} · {page}", fill=(255, 255, 255))
                    with Image.open(img_path) as im:
                        thumb = im.convert("RGB").resize((tw, th), Image.Resampling.LANCZOS)
                        sheet.paste(thumb, (x0, y0 + header_h))
            sheet.save(os.path.join(out_dir_abs, "contact-sheet.png"), optimize=True)
    except Exception as exc:
        print(f"INFO: Contact sheet generation skipped ({exc})", file=sys.stderr)

    print(md_text)
    PYEOF

# Withdraw a failed release (draft or published when mutable), open an automatic revert PR for draft bumps, and file a labeled rollback issue
[group('release')]
[unix]
rollback-release tag summary_md="" run_url="" stage="verify-release" release_ref="":
    #!/usr/bin/env bash
    set -euo pipefail
    TAG="{{ tag }}"
    VERSION="${TAG#v}"
    SUMMARY_MD="{{ summary_md }}"
    RUN_URL="{{ run_url }}"
    STAGE="{{ stage }}"
    RELEASE_REF="{{ release_ref }}"

    ERR_FILE="$(mktemp)"
    BODY_FILE="$(mktemp)"
    trap 'rm -f "${ERR_FILE}" "${BODY_FILE}"' EXIT

    RELEASE_STATE="$(gh release view "${TAG}" --json isDraft --jq '.isDraft' 2>/dev/null || echo "missing")"
    WAS_DRAFT="false"
    if [ "${RELEASE_STATE}" = "true" ]; then
      WAS_DRAFT="true"
      echo "Withdrawing unverified draft release ${TAG} (failed stage: ${STAGE})..."
      gh release delete "${TAG}" --yes
      ROLLBACK_ACTION="Draft release \`${TAG}\` was **automatically withdrawn before publication** after failure in \`${STAGE}\` (no public release or git tag was exposed, and Homebrew Tap was not updated)."
    elif [ "${RELEASE_STATE}" = "false" ]; then
      if [ "${STAGE}" != "verify-release" ] && [ "${STAGE}" != "manual-rollback" ]; then
        ROLLBACK_ACTION="Refused to touch already-published release \`${TAG}\` after early-stage failure in \`${STAGE}\`."
      else
        echo "Attempting to withdraw published release ${TAG}..."
        if gh release delete "${TAG}" --yes --cleanup-tag 2>"${ERR_FILE}"; then
          ROLLBACK_ACTION="Published release \`${TAG}\` and git tag were **automatically withdrawn**."
        else
          ERR_MSG="$(cat "${ERR_FILE}" 2>/dev/null || true)"
          ROLLBACK_ACTION="Automatic deletion of already-published release \`${TAG}\` was **blocked by GitHub Immutable Releases protection** (\`${ERR_MSG}\`). Manual triage and a hotfix release are required."
        fi
      fi
    else
      ROLLBACK_ACTION="No GitHub Release object was found for \`${TAG}\` (already withdrawn or not yet created)."
    fi

    # If a Draft release-please bump commit was withdrawn, open a clean revert PR automatically
    # so main returns to the last published version without replaying git history on the next release.
    REVERT_PR_URL=""
    if [ "${WAS_DRAFT}" = "true" ] && [ -n "${RELEASE_REF}" ]; then
      COMMIT_SUBJECT="$(git log -1 --format=%s "${RELEASE_REF}" 2>/dev/null || true)"
      if [[ "${COMMIT_SUBJECT}" =~ ^chore\(release\):[[:space:]]release[[:space:]]${VERSION} ]]; then
        REVERT_BRANCH="revert/release-${TAG}"
        PR_TOKEN="${RELEASE_PLEASE_TOKEN:-${GH_TOKEN:-}}"
        if [ -n "${PR_TOKEN}" ]; then
          TMP_REV="$(mktemp -d)"
          trap 'rm -rf "${TMP_REV}" "${ERR_FILE}" "${BODY_FILE}"' EXIT
          BASIC_AUTH="$(printf 'x-access-token:%s' "${PR_TOKEN}" | base64 | tr -d '\n')"
          REPO_SLUG="${GITHUB_REPOSITORY:-KaranocaVe/CtrlShiftEsc}"
          if git -c "http.https://github.com/.extraheader=AUTHORIZATION: basic ${BASIC_AUTH}" \
               clone --depth 20 --branch main "https://github.com/${REPO_SLUG}.git" "${TMP_REV}" 2>/dev/null; then
            (
              cd "${TMP_REV}"
              git config user.name "github-actions[bot]"
              git config user.email "41898282+github-actions[bot]@users.noreply.github.com"
              git checkout -b "${REVERT_BRANCH}"
              if git revert --no-edit "${RELEASE_REF}" >/dev/null 2>&1; then
                git commit --amend -m "chore(release): revert unpublished ${TAG}" --no-verify >/dev/null 2>&1
                git -c "http.https://github.com/.extraheader=AUTHORIZATION: basic ${BASIC_AUTH}" \
                  push --force-with-lease origin "HEAD:${REVERT_BRANCH}" >/dev/null 2>&1
              fi
            ) || true
            REVERT_PR_URL="$(GH_TOKEN="${PR_TOKEN}" gh pr list --head "${REVERT_BRANCH}" --state open --json url --jq '.[0].url // empty' 2>/dev/null || true)"
            if [ -z "${REVERT_PR_URL}" ]; then
              REVERT_PR_URL="$(GH_TOKEN="${PR_TOKEN}" gh pr create \
                --base main \
                --head "${REVERT_BRANCH}" \
                --title "chore(release): revert unpublished ${TAG}" \
                --label "packaging" \
                --body "Automatically reverts the unpublished Release Please version bump (\`${RELEASE_REF}\`) after \`${TAG}\` failed \`${STAGE}\` and was withdrawn. Merging this PR resets \`.release-please-manifest.json\`, \`CHANGELOG.md\`, \`core/Cargo.toml\`, and \`Directory.Build.props\` cleanly so the next Release Please PR generates an accurate changelog diff." 2>/dev/null || true)"
            fi
          fi
        fi
      fi
    fi

    {
      echo "Automated multi-platform release pipeline **failed** for \`${TAG}\` (stage: \`${STAGE}\`)."
      echo ""
      echo "### Rollback Action"
      echo "${ROLLBACK_ACTION}"
      if [ -n "${REVERT_PR_URL}" ]; then
        echo ""
        echo "- **Automatic Manifest Revert PR:** ${REVERT_PR_URL} (merge after fixing the root cause so Release Please diffs cleanly from the last published tag)."
      elif [ "${WAS_DRAFT}" = "true" ]; then
        echo ""
        echo "- **Next Step:** Revert the unpublished \`chore(release): release ${VERSION}\` commit on \`main\` before re-releasing so Release Please diffs cleanly from the last published tag."
      fi
      if [ -n "${RUN_URL}" ]; then
        echo ""
        echo "### Diagnostics & Screenshots"
        echo "- Actions Run: ${RUN_URL}"
        echo "- Download artifact \`release-verification-report-${TAG}\` from the run above to inspect per-platform \`report.json\`, \`contact-sheet.png\`, logs, and captured screenshots."
      fi
      if [ -n "${SUMMARY_MD}" ] && [ -f "${SUMMARY_MD}" ]; then
        echo ""
        echo "---"
        echo ""
        cat "${SUMMARY_MD}"
      fi
    } > "${BODY_FILE}"

    TITLE="[Release Rollback] ${TAG} failed automated release pipeline"
    EXISTING_ISSUE="$(gh issue list --state open --search "\"${TITLE}\" in:title" --json number --jq '.[0].number // empty' 2>/dev/null || true)"
    if [ -n "${EXISTING_ISSUE}" ]; then
      gh issue comment "${EXISTING_ISSUE}" --body-file "${BODY_FILE}"
      echo "Updated existing rollback issue #${EXISTING_ISSUE}."
    else
      gh issue create --title "${TITLE}" --label "bug" --label "packaging" --body-file "${BODY_FILE}"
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
