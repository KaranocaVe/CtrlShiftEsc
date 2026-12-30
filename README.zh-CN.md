<p align="center">
  <img src="docs/assets/icon-macos.png" width="112" height="112" alt="CtrlShiftEsc macOS Liquid Glass 图标" />
</p>

<h1 align="center">CtrlShiftEsc</h1>

<p align="center">
  <strong>在 macOS 和 Linux 上打开 Windows 11 任务管理器。真的能用。</strong><br />
  <sub>把一个以假乱真的 Windows 11 任务管理器放进你的 MacBook，路过的人多半会愣住两秒。</sub>
</p>

<p align="center">
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-osx-arm64.dmg"><img src="https://img.shields.io/badge/macOS_Apple_Silicon-一键下载_.dmg-0078D4?style=for-the-badge&logo=apple&logoColor=white" alt="下载 macOS Apple Silicon 版本" /></a>
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-osx-x64.dmg"><img src="https://img.shields.io/badge/macOS_Intel-一键下载_.dmg-555555?style=for-the-badge&logo=apple&logoColor=white" alt="下载 macOS Intel 版本" /></a>
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-win-x64.zip"><img src="https://img.shields.io/badge/Windows_x64-便携_.zip-0078D4?style=for-the-badge&logo=windows11&logoColor=white" alt="下载 Windows x64 便携版" /></a>
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/ctrlshiftesc-amd64.deb"><img src="https://img.shields.io/badge/Linux_x64-一键下载_.deb-E95420?style=for-the-badge&logo=ubuntu&logoColor=white" alt="下载 Linux x64 DEB 包" /></a>
</p>

<p align="center">
  <a href="#下载安装">全部下载与 Homebrew</a> ·
  <a href="README.md">English</a> ·
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest">更新日志</a> ·
  <a href="LICENSE">MIT 协议</a>
</p>

<p align="center">
  <img src="docs/assets/screenshots/scene-macos-hero-zh.png" alt="在 macOS 桌面上原生运行的 Windows 11 任务管理器，显示 Apple M5 处理器" />
</p>

---

## 这是个什么项目？

**CtrlShiftEsc** 本质上是一个整蛊项目：*当别人在咖啡馆或工位路过你的 MacBook，看见屏幕上开着 Windows 11 任务管理器，右上角却赫然写着 **Apple M5**，会是什么表情？*

只不过这个玩笑我们稍微认真了一点。

它不是假截图，也不是 Electron 套壳网页，而是一个真正能干活的跨平台原生任务管理器。曲线都是实时跳动的，点“结束任务”真的会终止进程；在这层 Windows 11 外壳下面，它如实呈现当前系统——在 macOS 上读取真实的 Apple Silicon 核心频率、温度、功耗、统一内存与 `launchd` 服务，在 Linux 上对接 `/proc` 与 `systemd`，在 Windows 上也照样能直接打开（甚至可以跟微软原版任务管理器并排互相监控）。

## 浅色 ⟷ 深色 卷帘对比

<p align="center">
  <img src="docs/assets/screenshots/curtain-light-dark-zh.webp" alt="浅色模式与深色模式在 Apple M5 实时监控界面上的卷帘动态对比" />
  <br />
  <sub>支持浅色、深色与跟随系统实时热切换（macOS Apple M5 实机 Retina 录制）。</sub>
</p>

## 更多场景预览

### macOS 深色桌面 — `Apple M5 GPU (Metal)` 与 `32.0 GB 统一内存`

<p align="center">
  <img src="docs/assets/screenshots/scene-macos-dark.png" alt="macOS 深色桌面下的双窗口展示：Apple M5 GPU Metal 与统一内存" />
</p>

### 内置 8 种语言实时切换

支持 **English**、**简体中文**、**繁體中文**、**日本語**、**한국어**、**Deutsch**、**Français**、**Español**，完整对齐各语种 Windows 11 原版任务管理器术语与本地数字格式。

<p align="center">
  <img src="docs/assets/screenshots/scene-multilang.png" alt="在 macOS 上同时展示日语与德语界面的 CtrlShiftEsc" />
</p>

## 特点一览

- **全套 7 个熟悉页面：** 进程（三层分组、应用树折叠、五级热力图、按住 `Ctrl` 瞬时暂停）、性能（CPU / 逻辑核心网格 / 内存 / 磁盘 / 网络 / GPU）、应用历史记录、启动应用、用户、详细信息与服务。
- **绝不瞎编数据：** 不同系统不支持的指标诚实显示 `—` 并给出原因提示，绝不拿 `0` 糊弄。
- **macOS 专属 Liquid Glass 伪装图标：** 使用 Apple **Icon Composer** 重制，放在 Dock 里和原生苹果应用毫无违和感，点开直接整活。
- **全平台原生 AOT、极速冷启、低内存：** 全平台编译为 `.NET 10 NativeAOT` + Rust 原生机器码，零 JIT 开销、零遥测、纯 MIT 开源。

---

## 下载安装

### macOS — Homebrew Tap（推荐）

```bash
brew install --cask karanocave/tap/ctrlshiftesc
```

### 一键直链下载（始终指向最新版）

| 平台 | 架构 | 一键下载 | 说明 |
|---|---|---|---|
| **macOS** | Apple Silicon (`arm64`) | [**下载 `CtrlShiftEsc-osx-arm64.dmg`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-osx-arm64.dmg) | 仅提供 `.dmg`（未公证，手动安装首次请右键 → 打开，或执行 `xattr -cr`；用 Homebrew 安装自动处理） |
| **macOS** | Intel (`x86_64`) | [**下载 `CtrlShiftEsc-osx-x64.dmg`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-osx-x64.dmg) | `.dmg` 镜像 |
| **Windows** | x64 (`x86_64`) | [**下载 `CtrlShiftEsc-win-x64.zip`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-win-x64.zip) | NativeAOT 便携 `.zip`（解压即用，零安装、零 JIT） |
| **Windows** | ARM64 (`aarch64`) | [**下载 `CtrlShiftEsc-win-arm64.zip`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-win-arm64.zip) | NativeAOT 便携 `.zip` |
| **Linux** | x64 (`amd64`) | [**`.deb`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/ctrlshiftesc-amd64.deb) · [**`.tar.gz`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-linux-x64.tar.gz) | Debian/Ubuntu 安装包或便携压缩包 |
| **Linux** | ARM64 (`arm64`) | [**`.deb`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/ctrlshiftesc-arm64.deb) · [**`.tar.gz`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-linux-arm64.tar.gz) | Debian/Ubuntu 安装包或便携压缩包 |

SHA-256 校验文件：[`SHA256SUMS.txt`](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/SHA256SUMS.txt) · 历史版本：[GitHub Releases](https://github.com/KaranocaVe/CtrlShiftEsc/releases)

---

## Star 趋势

<a href="https://star-history.com/#KaranocaVe/CtrlShiftEsc&Date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=KaranocaVe/CtrlShiftEsc&type=Date&theme=dark" />
    <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=KaranocaVe/CtrlShiftEsc&type=Date" />
    <img alt="Star History Chart" src="https://api.star-history.com/svg?repos=KaranocaVe/CtrlShiftEsc&type=Date" />
  </picture>
</a>

---

## 从源码构建

需要 **Rust ≥ 1.95**、**.NET 10 SDK** 与 [**`just`**](https://github.com/casey/just)：

```bash
just run          # 编译并直接启动桌面端
just ci           # 运行完整构建与测试套件
just docker-test  # 在 Linux 容器中运行验证套件
```

<details>
<summary>想看底层架构与工程文档？点这里</summary>

- 底层由 **Rust** 采集核心 + **Avalonia** 跨平台桌面界面组成，通过零拷贝 C ABI 二进制 Arena 通信。
- 工程指南：[AGENTS.md](AGENTS.md) · 参与贡献：[CONTRIBUTING.md](CONTRIBUTING.md)
- 架构决策：[docs/architecture/decisions/](docs/architecture/decisions/)
- 跨平台验证与基准数据：[docs/testing/verification-matrix.md](docs/testing/verification-matrix.md) · [docs/testing/benchmarks.md](docs/testing/benchmarks.md)
- 第三方许可与署名：[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

</details>

## 开源协议

[MIT License](LICENSE)
