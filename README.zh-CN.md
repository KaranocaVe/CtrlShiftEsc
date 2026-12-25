# CtrlShiftEsc

一款现代、高性能、开源、跨平台的桌面任务管理器，受 Windows 11 任务管理器启发，采用 **Rust Core + Avalonia 12.2 Fluent 2 GUI** 架构，原生支持 **macOS、Windows 和 Linux**。

[English](README.md)

![CtrlShiftEsc 进程页面（深色模式）](docs/assets/screenshots/processes-dark.png)

## 核心特性

- **原生级性能，拒绝 WebView / Electron 臃肿：** 所有系统采集、增量计算、缓存与进程控制均位于 Rust Core，通过**单次调用 8 字节对齐平坦二进制 Arena C ABI** 与 `.NET 10` 通信（815 个进程 C# 零拷贝解码中位数仅 `0.30 ms`，macOS Apple Silicon 实测桌面 GUI 驻留内存约 `48.4 MiB`）。
- **Windows 11 Fluent 2 体验，同时严格尊重各平台语义：** 完整复刻三层进程分组、五级热力图、按住 `Ctrl` 瞬时冻结列表（后台图表持续采样不中断）与 60 秒滚动 Skia 性能曲线；在 macOS/Linux 上绝不伪造 Windows 概念（真实呈现 `launchd`、`systemd`、Apple Silicon 统一内存，并以 `—` 与原因提示如实标注不可用指标，绝不用 `0` 掩盖）。
- **100% MIT 兼容开源生态：** 零 GPL / LGPL / AGPL / 商业控件依赖（使用官方 `Avalonia.Themes.Fluent2`、MIT `ProDataGrid`、MIT `microsoft/fluentui-system-icons`、`sysinfo 0.40`、`macmon 0.13`、`nvml-wrapper`、`procfs`、`nix`、`windows 0.101`）。

## 界面预览

*（由 Avalonia Headless Skia 使用仓库内置合成样本 `tests/fixtures/synthetic-desktop.csesnap` 确定性渲染生成。）*

| 性能 — CPU（深色） | 性能 — 内存组成（浅色） |
|---|---|
| ![性能 CPU 深色](docs/assets/screenshots/performance-cpu-dark.png) | ![性能 内存 浅色](docs/assets/screenshots/performance-memory-light.png) |

| 详细信息（深色） | 设置 — 简体中文（浅色） |
|---|---|
| ![详细信息 深色](docs/assets/screenshots/details-dark.png) | ![设置 简体中文 浅色](docs/assets/screenshots/settings-zh-light.png) |

## 功能概览

- **进程 (Processes)：** 三层分组（应用 / 后台进程 / 系统进程）、多进程应用树折叠汇总、双行汇总百分比列头、经典琥珀 / 系统强调色五级热力图、数值/百分比切换、按住 `Ctrl` 瞬时暂停刷新，以及基于 `(pid, start_time_ns)` 防 PID 复用校验的安全操作（结束任务、结束进程树、效率模式、打开文件位置、属性、转到详细信息）。
- **性能 (Performance)：** 左侧实时迷你曲线导航栏 + 自定义零分配 Skia `TelemetryChartControl` 与单画布 `MultiCoreGridControl`，覆盖 CPU（总览与逻辑核心网格、内核时间叠加、动态频率、缓存、温度与 Apple Silicon 功耗）、内存（四段组成条、压缩内存、交换空间、内存压力）、磁盘（活动时间、实线读/虚线写速率、IOPS、平均延迟）、网络（接收/发送速率、IPv4/IPv6、MAC、链路速率）与 GPU（利用率、多引擎、独立显存/统一内存、温度与功耗）。
- **应用历史记录 (App History)：** 基于本地 SQLite（`app_history.db`）持久化累计统计，并透明标注本地记录起始时间。
- **启动应用 (Startup Apps)：** macOS `LaunchAgents`、Linux XDG Autostart（`Hidden=true` 无损覆写）、Windows 注册表 `Run` 与 `StartupApproved` 无损启用/禁用。
- **用户 (Users)：** 活动会话及按用户折叠的进程资源汇总。
- **详细信息 (Details)：** 高密度平铺进程表，支持优先级、CPU 亲和性（macOS XNU 如实禁用）、挂起/恢复与结束进程树。
- **服务 (Services)：** 各平台原生服务管理（macOS `launchd` 及 SIP 只读保护、Linux `systemd`、Windows SCM）。
- **设置与国际化 (Settings & i18n)：** 版本化原子 JSON 配置（`schemaVersion: 1`）、明暗主题热切换，内置 **English** 与 **简体中文**。
- **命令行工具 (`cse-cli`)：** 直接调用 Rust Core 验证平台能力、输出 JSON 快照、导出 `.csesnap` 与执行基准测试。

## 实测性能基线

测试环境：**Apple M5（10 核，32 GiB 统一内存，macOS 27.3）**，约 815 个真实运行进程：

- **Rust Core 稳态全量采样：** 中位数 `38.4–42.2 ms`（`19,350 proc/s`，占 1 Hz 刷新预算 `4.2%`）
- **C# 零拷贝 FFI 解码（472 KB Arena，815 进程）：** 中位数 `0.30 ms`
- **长时内存稳定性（141 轮 / 20 秒）：** `20.69 MiB → 20.75 MiB`（净漂移 `+0.06 MiB`，无泄漏）
- **macOS 打包桌面 GUI 实时运行：** 驻留内存约 `48.4 MiB`，原始 CPU `0.7%`（10 核归一化 `0.07%`）
- **受控负载数据正确性：** `16/16` 项全部通过（单核满载实测归一化 CPU `9.92%` vs 理论 `10.0%`，压缩内存相对 `vm_stat` 误差 `0.00%`）

详细数据与复现脚本见 [docs/testing/benchmarks.md](docs/testing/benchmarks.md) 与 [benchmarks/run_benchmarks.py](benchmarks/run_benchmarks.py)。

## 从源码构建

依赖：**Rust >= 1.95**（Edition 2024）、**.NET 10.0 LTS SDK**（`net10.0`）及对应平台基础编译工具链。

```bash
# 1. 编译并测试 Rust Core、FFI 与 CLI
cd core
cargo test --workspace
cargo build --release -p ctrlshiftesc-ffi -p cse-cli
./target/release/cse-cli capabilities
./target/release/cse-cli snapshot --top 10
cd ..

# 2. 将生成的动态库放入对应 RID 目录（如 osx-arm64 / linux-x64 / linux-arm64 / win-x64）
mkdir -p src/CtrlShiftEsc.Managed/runtimes/osx-arm64/native
cp core/target/release/libctrlshiftesc_core.dylib src/CtrlShiftEsc.Managed/runtimes/osx-arm64/native/

# 3. 编译、测试并启动 Avalonia 桌面应用
dotnet build CtrlShiftEsc.sln -c Release
dotnet test CtrlShiftEsc.sln -c Release --no-build
dotnet run --project src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c Release
```

在非特权 Linux Docker 容器中运行完整测试套件：

```bash
bash docker/run-linux-tests.sh
```

## 当前已知限制与验证矩阵

详见 [docs/testing/verification-matrix.md](docs/testing/verification-matrix.md)：

- **macOS 签名与公证：** 未配置 Developer ID 证书时默认采用 ad-hoc 签名，未经 Apple Gatekeeper 公证。
- **macOS CPU 亲和性：** XNU 内核不向用户态暴露硬性核心绑定，界面明确禁用并提示原因。
- **Windows 桌面实机交互验证：** Windows x64 与 ARM64 通过 GitHub Actions 原生构建与无头测试验证；物理 GPU 与交互式 UAC 验证持续在 Issue `#8` 中跟踪。

## 开源许可证

本项目采用 [MIT License](LICENSE)。第三方依赖与素材署名清单见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
