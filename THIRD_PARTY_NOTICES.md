# Third-Party Notices & Attributions

CtrlShiftEsc is licensed under the **MIT License** ([LICENSE](./LICENSE)).

This file documents the third-party open-source software, fonts, icon assets, and clean-room reference notices used by CtrlShiftEsc. All direct runtime dependencies, bundled assets, and packaging tools are verified compatible with MIT distribution (enforced in CI via `cargo deny` and recorded in [docs/research/license-review.md](./docs/research/license-review.md)).

---

## 1. Rust Core, Platform, FFI & CLI Dependencies (`core/Cargo.toml`)

| Crate | Version | License (SPDX) | Upstream Repository |
|---|---|---|---|
| `bitflags` | `2.9.x` | `MIT OR Apache-2.0` | https://github.com/bitflags/bitflags |
| `clap` *(CLI)* | `4.5.x` | `MIT OR Apache-2.0` | https://github.com/clap-rs/clap |
| `serde` | `1.0.x` | `MIT OR Apache-2.0` | https://github.com/serde-rs/serde |
| `serde_json` *(CLI)* | `1.0.x` | `MIT OR Apache-2.0` | https://github.com/serde-rs/json |
| `thiserror` | `2.0.x` | `MIT OR Apache-2.0` | https://github.com/dtolnay/thiserror |
| `sysinfo` | `0.40.5` | `MIT` | https://github.com/GuillaumeGomez/sysinfo |
| `macmon` *(macOS ARM64, `default-features = false`)* | `0.13.x` | `MIT` | https://github.com/vladkens/macmon |
| `nvml-wrapper` *(Linux, Windows)* | `0.13.x` | `MIT OR Apache-2.0` | https://github.com/Cldfire/nvml-wrapper |
| `libc` *(macOS, Linux)* | `0.2.x` | `MIT OR Apache-2.0` | https://github.com/rust-lang/libc |
| `mach2` *(macOS)* | `0.8.x` | `BSD-2-Clause OR MIT OR Apache-2.0` | https://github.com/JohnTitor/mach2 |
| `objc2-core-foundation` *(macOS)* | `0.3.x` | `Zlib OR Apache-2.0 OR MIT` | https://github.com/madsmtm/objc2 |
| `objc2-io-kit` *(macOS)* | `0.3.x` | `Zlib OR Apache-2.0 OR MIT` | https://github.com/madsmtm/objc2 |
| `plist` *(macOS)* | `1.11.x` | `MIT` | https://github.com/ebarnard/rust-plist |
| `sysctl` *(macOS)* | `0.7.x` | `MIT` | https://github.com/johalun/sysctl-rs |
| `procfs` *(Linux)* | `0.18.x` | `MIT OR Apache-2.0` | https://github.com/eminence/procfs |
| `nix` *(Linux)* | `0.32.x` | `MIT` | https://github.com/nix-rust/nix |
| `windows` *(Windows)* | `0.101.x` | `MIT OR Apache-2.0` | https://github.com/microsoft/windows-rs |
| `csbindgen` *(FFI build dependency)* | `1.9.x` | `MIT` | https://github.com/Cysharp/csbindgen |

---

## 2. .NET & Avalonia Packages (`Directory.Packages.props`)

| Package | Version | License (SPDX) | Upstream Repository |
|---|---|---|---|
| `.NET Runtime` (`net10.0`) | `10.0.16` | `MIT` | https://github.com/dotnet/runtime |
| `Avalonia` | `12.2.2` | `MIT` | https://github.com/AvaloniaUI/Avalonia |
| `Avalonia.Desktop` | `12.2.2` | `MIT` | https://github.com/AvaloniaUI/Avalonia |
| `Avalonia.Skia` *(includes `SkiaSharp`)* | `12.2.2` | `MIT` *(Skia: `BSD-3-Clause`)* | https://github.com/AvaloniaUI/Avalonia |
| `Avalonia.Themes.Fluent2` | `12.2.2` | `MIT` | https://github.com/AvaloniaUI/Avalonia |
| `CommunityToolkit.Mvvm` | `8.4.2` | `MIT` | https://github.com/CommunityToolkit/dotnet |
| `Microsoft.Data.Sqlite` | `11.0.1` | `MIT` | https://github.com/dotnet/efcore |
| `SQLitePCLRaw` / `SQLite` *(transitive)* | `3.0.5` / `3.53.4` | `Apache-2.0` *(SQLite: Public Domain)* | https://github.com/ericsink/SQLitePCL.raw |
| `Microsoft.NET.Test.Sdk` *(test only)* | `18.13.0` | `MIT` | https://github.com/microsoft/vstest |
| `Avalonia.Headless.XUnit` *(test only)* | `12.2.2` | `MIT` | https://github.com/AvaloniaUI/Avalonia |
| `xunit.v3` *(test only)* | `3.2.2` | `Apache-2.0` | https://github.com/xunit/xunit |
| `xunit.runner.visualstudio` *(test only)* | `4.0.2` | `Apache-2.0` | https://github.com/xunit/xunit |

---

## 3. Bundled Icons & Typography Assets

### 3.1 Fluent UI System Icons (`MIT`)

- **Component:** `microsoft/fluentui-system-icons`
- **Source:** https://github.com/microsoft/fluentui-system-icons
- **Usage:** Curated monochrome 20×20 Regular and Filled SVG `<path>` geometries stored as `StreamGeometry` resources in `src/CtrlShiftEsc.UI/Assets/FluentIcons.axaml` (provenance tracked in `assets/icons/fluent-icons-manifest.json`).
- **Copyright:** Copyright (c) Microsoft Corporation.
- **License:** MIT License.

### 3.2 Microsoft Selawik Typeface (`OFL-1.1`)

- **Component:** `microsoft/Selawik` (`v1.01`)
- **Source:** https://github.com/microsoft/Selawik
- **Usage:** Embedded metric-compatible Segoe UI open-source twin (`selawkl.ttf`, `selawksl.ttf`, `selawk.ttf`, `selawksb.ttf`, `selawkb.ttf`) stored in Brotli-11 compressed pack `src/CtrlShiftEsc.UI/Assets/Fonts/cse-fonts-latin.pack.br` (~75 KB) and loaded lazily under `fonts:CtrlShiftEsc#Selawik` so macOS and Linux render native Windows 11 typography metrics and visual density alongside `Segoe UI Variable` on Windows.
- **Copyright:** Copyright (c) Microsoft Corporation.
- **License:** SIL Open Font License 1.1 (`OFL-1.1`).

### 3.3 Google & Adobe Noto Sans CJK / Source Han Sans Derivatives (`OFL-1.1`)

- **Component:** `notofonts/noto-cjk` (`v2.004`, Noto Sans CJK SC / TC / JP / KR)
- **Source:** https://github.com/notofonts/noto-cjk
- **Usage:** Subsetted (GB2312 Level-1 + UI for `zh-CN`, Big5 Level-1 + UI for `zh-TW`, JIS X 0208 Level-1 + Kana + UI for `ja-JP`, KS X 1001 Hangul + UI for `ko-KR`, matching full Regular + Bold weights), renamed per OFL-1.1 Section 3 Reserved Font Name terms to `CseUiSC`, `CseUiTC`, `CseUiJP`, and `CseUiKR`, harmonized to Windows 11 vertical line metrics, and packed into four per-region Brotli-11 packs (`src/CtrlShiftEsc.UI/Assets/Fonts/cse-fonts-cjk-{sc,tc,jp,kr}.pack.br`) streamed lazily on demand so stock macOS and Linux installs render consistent regional CJK typography without loading unused regional packs or retaining managed font copies.
- **Copyright:** Copyright 2014–2021 Adobe & Google LLC.
- **License:** SIL Open Font License 1.1 (`OFL-1.1`).

---

## 4. Build, Task Runner & Release Packaging Tooling

| Tool | Role | License (SPDX) | Upstream / Platform |
|---|---|---|---|
| `just` | Unified cross-platform command runner (`justfile`) | `CC0-1.0` | https://github.com/casey/just |
| `cargo-deny` | Rust license, crate ban, and advisory policy gate | `MIT OR Apache-2.0` | https://github.com/EmbarkStudios/cargo-deny |
| `hdiutil` / `codesign` | macOS `.app` signing and `.dmg` packaging | OS built-in | macOS |
| `dpkg-deb` | Linux `.deb` package creation | OS built-in | Debian / Ubuntu |
| `Compress-Archive` | Windows portable `.zip` packaging | OS built-in (`pwsh` MIT) | PowerShell 7 |

---

## 5. Clean-Room Architectural & Design Attributions

CtrlShiftEsc's OS telemetry providers are implemented clean-room in Rust against official OS headers and public documentation. We gratefully acknowledge the following permissive open-source projects whose documented patterns, API sequences, or edge-case findings informed CtrlShiftEsc's design (zero copyleft code is included in CtrlShiftEsc):

- **bottom** (`MIT`) — Copyright (c) Clement Tsang (https://github.com/ClementTsang/bottom)
- **neohtop** (`MIT`) — Copyright (c) Abdenasser (https://github.com/Abdenasser/neohtop)
- **System Informer** (first-party `phnt`, `SystemInformer`, `ExtendedTools`, `AgentTools` — `MIT`) — Copyright (c) Winsider Seminars & Solutions, Inc. (https://github.com/winsiderss/systeminformer)
- **Stats** (excluding `bridge.h` — `MIT`) — Copyright (c) Serhiy Mytrovtsiy (https://github.com/exelban/stats)
- **fastfetch** (first-party hardware discovery modules, excluding `pawnio` — `MIT`) — Copyright (c) Linus Dierheimer and Fastfetch Contributors (https://github.com/fastfetch-cli/fastfetch)
- **psutil** (`BSD-3-Clause`) — Copyright (c) 2009, Jay Loden, Dave Daeschler, Giampaolo Rodola (https://github.com/giampaolo/psutil)
- **gopsutil** (`BSD-3-Clause`) — Copyright (c) 2014, WAKAYAMA Shirou (https://github.com/shirou/gopsutil)

---

## 6. Standard License Texts

### MIT License

```text
Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

### BSD 3-Clause License (applies to `Skia` / referenced `psutil` & `gopsutil` notices)

```text
Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice,
   this list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.
3. Neither the name of the copyright holder nor the names of its contributors
   may be used to endorse or promote products derived from this software
   without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE
ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE
LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR
CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF
SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
POSSIBILITY OF SUCH DAMAGE.
```

### Apache License 2.0 (applies to `SQLitePCLRaw.lib.e_sqlite3`, test-only `xunit.v3`, and dual-licensed crates where elected)

```text
Licensed under the Apache License, Version 2.0 (the "License");
you may not use these components except in compliance with the License.
You may obtain a copy of the License at:

    https://www.apache.org/licenses/LICENSE-2.0

Unless required by applicable law or agreed to in writing, software
distributed under the License is distributed on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
See the License for the specific language governing permissions and
limitations under the License.
```

### SIL Open Font License 1.1 (`OFL-1.1` — applies to Selawik & Inter Typefaces)

```text
This Font Software is licensed under the SIL Open Font License, Version 1.1.
This license is copied below, and is also available with a FAQ at:
https://openfontlicense.org

-----------------------------------------------------------
SIL OPEN FONT LICENSE Version 1.1 - 26 February 2007
-----------------------------------------------------------

PREAMBLE
The goals of the Open Font License (OFL) are to stimulate worldwide
development of collaborative font projects, to support the font creation
efforts of academic and linguistic communities, and to provide a free and
open framework in which fonts may be shared and improved in partnership
with others.

The OFL allows the licensed fonts to be used, studied, modified and
redistributed freely as long as they are not sold by themselves. The
fonts, including any derivative works, can be bundled, embedded,
redistributed and/or sold with any software provided that any reserved
names are not used by derivative works. The fonts and derivatives,
however, cannot be released under any other type of license. The
requirement for fonts to remain under this license does not apply
to any document created using the fonts or their derivatives.

DEFINITIONS
"Font Software" refers to the set of files released by the Copyright
Holder(s) under this license and clearly marked as such. This may
include source files, build scripts and documentation.

"Reserved Font Name" refers to any names specified as such after the
copyright statement(s).

"Original Version" refers to the collection of Font Software components as
distributed by the Copyright Holder(s).

"Modified Version" refers to any derivative made by adding to, deleting,
or substituting -- in part or in whole -- any of the components of the
Original Version, by changing formats or by porting the Font Software to a
new environment.

"Author" refers to any designer, engineer, programmer, technical
writer or other person who contributed to the Font Software.

PERMISSION & CONDITIONS
Permission is hereby granted, free of charge, to any person obtaining
a copy of the Font Software, to use, study, copy, merge, embed, modify,
redistribute, and sell modified and unmodified copies of the Font
Software, subject to the following conditions:

1) Neither the Font Software nor any of its individual components,
in Original or Modified Versions, may be sold by itself.

2) Original or Modified Versions of the Font Software may be bundled,
redistributed and/or sold with any software, provided that each copy
contains the above copyright notice and this license. These can be
included either as stand-alone text files, human-readable headers or
in the appropriate machine-readable metadata fields within text or
binary files as long as those fields can be easily viewed by the user.

3) No Modified Version of the Font Software may use the Reserved Font
Name(s) unless explicit written permission is granted by the corresponding
Copyright Holder. This restriction only applies to the primary font name as
presented to the users.

4) The name(s) of the Copyright Holder(s) or the Author(s) of the Font
Software shall not be used to endorse or promote products derived from
the Font Software without specific prior written permission.

5) The Font Software, modified or unmodified, in part or in whole,
must be distributed entirely under this license, and must not be
distributed under any other license. The requirement for fonts to
remain under this license does not apply to any document created
using the Font Software.

TERMINATION
This license becomes null and void if any of the above conditions are
not met.

DISCLAIMER
THE FONT SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT
OF COPYRIGHT, PATENT, TRADE SECRET, OR OTHER RIGHT. IN NO EVENT SHALL THE
COPYRIGHT HOLDER BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY,
INCLUDING ANY GENERAL, SPECIAL, INDIRECT, INCIDENTAL, SPECIAL,
EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO,
PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR
PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF
LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING
NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```
