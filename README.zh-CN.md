<p align="center">
  <img src="docs/assets/icon-macos.png" width="112" height="112" alt="CtrlShiftEsc macOS Liquid Glass 图标" />
</p>

<h1 align="center">CtrlShiftEsc</h1>

<p align="center">
  <strong>在 macOS 和 Linux 上打开 Windows 11 任务管理器。真的能用。</strong><br />
  <sub>把一个以假乱真的 Windows 11 任务管理器放进你的 MacBook，路过的人多半会愣住两秒。</sub>
</p>

<p align="center">
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest">下载最新版本</a> ·
  <a href="README.md">English</a> ·
  <a href="LICENSE">MIT 协议</a>
</p>

<p align="center">
  <img src="docs/assets/screenshots/hero-cpu-zh-light.png" alt="在 macOS 上原生运行的 Windows 11 任务管理器，显示 Apple M5 处理器" />
</p>

---

## 这是个什么项目？

**CtrlShiftEsc** 本质上是一个整蛊项目：*如果别人在咖啡馆或工位路过你的 MacBook，看见屏幕上开着 Windows 11 任务管理器，右上角却赫然写着 **Apple M5**，会是什么场面？*

只不过这个玩笑我们稍微认真了一点。

它不是假截图，也不是 Electron 套壳玩具，而是一个真正能干活的跨平台原生任务管理器。所有曲线都是实时跳动的，点“结束任务”真的会干掉进程；在这层 Windows 11 外壳下面，它完全尊重当前系统——在 macOS 上读取真实的 Apple Silicon 核心频率、温度、功耗、统一内存与 `launchd` 服务，在 Linux 上对接真实的 `/proc` 与 `systemd`，在 Windows 上也照样能运行（如果你想把两个任务管理器并排打开，互相监控对方的话）。

## 更多实机截图

*（均在 macOS 实机 Retina 屏幕直接截取，非模拟假数据。）*

| 深色模式 — `Apple M5 GPU` + `Graphics API: Metal` | 深色模式 — `32.0 GB Unified memory` |
|---|---|
| ![GPU 0 Apple M5 Metal 深色](docs/assets/screenshots/performance-gpu-dark.png) | ![统一内存 深色](docs/assets/screenshots/performance-memory-dark.png) |

<p align="center">
  <img src="docs/assets/screenshots/hero-cpu-light.png" alt="CtrlShiftEsc 英文浅色界面显示 Apple M5 处理器" />
  <br />
  <sub>内置简体中文与 English，应用内随时秒切。</sub>
</p>

## 它真的能干嘛？

- **全套熟悉页面：** 进程（应用/后台/系统三层分组、五级热力图、按住 `Ctrl` 瞬时暂停刷新）、性能（CPU 总览与逻辑核心网格、内存、磁盘、网络、GPU）、应用历史记录、启动应用、用户、详细信息与服务。
- **绝不瞎编数据：** 不同系统底层能力不同，macOS/Linux 没有的指标会诚实显示 `—` 并说明原因，不会拿 `0` 糊弄。
- **macOS 专属“伪装”图标：** Apple 平台图标使用 **Icon Composer** 重制为原生 macOS Liquid Glass 风格，放在 Dock 里人畜无害，点开直接整活。
- **轻量、无遥测、开源：** 原生编译、约 50 MB 内存占用、零追踪、纯 MIT 协议开源。

## 下载体验

直接前往 [**GitHub Releases**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest) 获取对应平台安装包：

| 平台 | 安装包 | 说明 |
|---|---|---|
| **macOS**（Apple Silicon & Intel） | `.dmg` / `.app.tar.gz` | 拖入“应用程序”即可。当前未做 Apple 公证，首次打开请右键 → **打开**，或终端执行 `xattr -cr /Applications/CtrlShiftEsc.app`。 |
| **Linux**（x64 & ARM64） | `.deb` / `-portable.tar.gz` | Debian/Ubuntu 直接 `sudo apt install ./ctrlshiftesc_*.deb`，或解压压缩包运行 `./ctrlshiftesc`。 |
| **Windows**（x64 & ARM64） | `-portable.zip` | 解压后运行 `CtrlShiftEsc.exe`。 |

---

## 从源码构建

需要 **Rust ≥ 1.95**、**.NET 10 SDK** 与 [**`just`**](https://github.com/casey/just)：

```bash
just run          # 编译并直接启动桌面端
just ci           # 运行完整构建与测试套件
just docker-test  # 在 Linux 容器中运行验证套件
```

<details>
<summary>想看底层实现与工程文档？点这里</summary>

- 底层由 **Rust** 采集核心 + **Avalonia** 跨平台桌面界面组成。
- 工程指南：[AGENTS.md](AGENTS.md) · 参与贡献：[CONTRIBUTING.md](CONTRIBUTING.md)
- 架构决策：[docs/architecture/decisions/](docs/architecture/decisions/)
- 跨平台验证与基准数据：[docs/testing/verification-matrix.md](docs/testing/verification-matrix.md) · [docs/testing/benchmarks.md](docs/testing/benchmarks.md)
- 第三方许可与署名：[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

</details>

## 开源协议

[MIT License](LICENSE)
