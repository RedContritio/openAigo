# openAigo

[![Platform](https://img.shields.io/badge/platform-Windows%20x64-0078D6.svg)](https://github.com/RedContritio/openAigo)
[![.NET](https://img.shields.io/badge/.NET-11.0%20WPF-512BD4.svg)](https://dotnet.microsoft.com/)
[![Tests](https://img.shields.io/badge/tests-60%20passing-2ea44f.svg)](tests/Aigo.Tests)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

> 面向 **Aigo / Byyeetek (`d211` / ArtInChip D13x)** 机箱副屏与水冷屏的纯原生、轻量级、完全独立的开源 Windows 客户端与 USB HID 驱动实现。

**openAigo** 旨在用单个原生 C# / WPF 进程替代官方体积庞大、高占用的 Electron 客户端——**无需安装官方软件、零遥测上报、低内存与极低 CPU 占用**，并完整兼容官方 `store.json` 主题格式与硬件通信协议。

---

## 核心特性

- **100% 独立运行**：内置开源 [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 读取 CPU/GPU 温度、频率、功耗、电压、风扇/水泵转速与硬盘温度；视频裁剪与抽帧按需自动拉取精简版 `ffmpeg.exe`，完全不依赖官方安装目录。
- **高效双图层推流引擎**：
  - 采用与设备最契合的 `transport` 双图层模式：MP4/图片背景按需一次上传至设备板载 Flash 本地硬解循环播放，主机侧仅按指标变化增量推送透明 PNG OSD 叠加层，跳过零差异帧并内置 **20 秒防黑屏保活心跳**与 **12 帧冷态→热态预热机制**。
  - 针对长期挂机做了深度加固：USB 端点卡顿自动快退、断线重连、Windows 睡眠/唤醒（`PowerModeChanged`）与锁屏息屏（`SessionSwitch`）联动暂停/恢复推流。
- **全功能可视化主题编辑器**：
  - 完整支持 7 类控件（`text`、`data`、`arc`、`bar`、`chart`、`img`、`line`），支持按 `layerIndex` 层叠命中、拖拽吸附与参考线、多选框选（`Shift` / `Ctrl+A`）、旋转缩放、九宫格对齐/分布、撤销/重做。
  - 支持 PNG / JPG / MP4 / GIF / AVI 背景素材库管理与锁比例裁剪器，编辑器内平滑预览视频背景。
  - DirectWrite + GDI+ 双路径渲染：中英文系统字体双语映射（解决中文 Windows 下宋体/黑体/楷体失效）、两段线性渐变圆弧、ECharts 对齐的滚动折线/柱状图。
  - 支持 `.zip` 主题包导出与导入（含随包背景及防 Zip 炸弹/路径穿越校验）。
- **系统状态概览与设备控制**：
  - 实时展示 CPU / GPU / 内存 / 硬盘 / 风扇与水泵 / 网络速率概览页与详细硬件规格页。
  - 支持 USB 热插拔感知（`WM_DEVICECHANGE`）、亮度（0–100）、屏幕旋转（宽屏 0°/180°、圆屏四向）、息屏超时、休眠/唤醒与恢复出厂设置。
- **面向长期驻留的系统集成**：
  - 单进程单实例 IPC（`--tray` 托盘启动、`--exit` 优雅退出）、`Explorer.exe` 重启自动恢复托盘图标（`TaskbarCreated`）、Per-Monitor V2 高清多屏 DPI 适配。
  - 基于计划任务 XML 的高权限开机自启（显式关闭默认 72 小时强杀与电池限流/断电强杀）。
  - 离开主题页自动卸载媒体管线、隐藏进托盘自动释放高分预览缓冲与紧凑 GC。
  - 内置 4 种界面语言（简体中文 / 繁體中文 / English / 한국어）与 `°C` / `°F` 温标切换。

---

## 实测性能对比

实测环境：Windows 11 x64（32 逻辑核，RTX 5070 Ti），驱动 `1920×462` 宽屏设备 + MP4 动态背景实时 OSD 推流：

| 指标 | 官方 Electron 客户端 (1.3.10) | openAigo (`Aigo.exe`，托盘驻留) |
| :--- | :--- | :--- |
| **产物目录体积** | ~629 MB | **~9.0 MB**（仅保留 Windows x64 运行库） |
| **进程 / 线程数** | 5 进程 / ~175 线程 | **1 进程 / ~35–47 线程** |
| **CPU 占用（单核等效 / 总占用）** | ~17.3% 单核 | **~2.4% 单核（0.075% 总占用）** |
| **独占物理内存（任务管理器显示）** | ~440–600+ MB | **~136–151 MB**（总工作集 ~207 MB） |
| **磁盘日志写入** | 最高 ~1 GB / 天 | **近乎 0**（默认仅记录关键状态，带轮转） |
| **USB OSD 推流带宽** | 46–53 KB/s 恒定重传 | **~22–27 KB/s**（指纹去重 + 20s 心跳） |

---

## 兼容硬件与协议概要

### 已验证设备规格

| 项目 | 参数 |
| :--- | :--- |
| **USB 标识** | `VID_1D6B & PID_0103`（HID 输入/输出报告长度均 1025 字节） |
| **主控平台** | ArtInChip D13x（RISC-V，ByOS / Luban-lite + LVGL 8） |
| **支持分辨率** | 宽屏 `1920×462`（320:77）及方形/圆形 `480×480`（1:1）等自适应画布 |
| **已知板卡代号** | `C03P02S1099`（星璨 大岚）、`C0TP02S1099`（星璨 辰）、`C03P04S0600`（星璨 岚）、`C03P05S0273`（冰魄 R360）、`C03P06S0340`（星璨 S360） |

### 通信机制速览

```text
连接握手：  POST conn → POST power(resume) → POST osdState(enable=true) → [mode=0 时发 mode=1]
背景同步：  预热 ≥12 帧进入热态 → POST transport(type=media, 0x00) → 1025B 重叠分块 → POST transported({"state":"success"}) → mode=1
OSD 推流：  渲染 1920×462 RGBA → PNG 编码 → 指纹变化或满 20 秒心跳 → POST transport(0x01) → 分块 → POST transported
```

- **单写句柄 + 独立读句柄**：控制帧与分块共享单一异步重叠写句柄，避免 Windows HID 驱动层双写串行化降速。
- **末块补齐**：所有分块统一填充至 1025 字节，规避 Windows Overlapped `WriteFile` 对短报告返回 `ERROR_INVALID_PARAMETER (87)`。
- **板载背景对齐**：启动接管已处于 `mode=1` 叠加态的设备时直接复用板载 Flash 中的现有背景，不重复写入 Flash；仅在首次切换/显式应用主题、背景文件变更或恢复出厂（`mode=0`）时上传。

---

## 快速开始

### 环境要求

- **操作系统**：Windows 10 / Windows 11 (x64)
- **构建工具**：[.NET 11 SDK](https://dotnet.microsoft.com/)（仅源码编译需要）
- **运行权限**：管理员权限（`app.manifest` 声明 `requireAdministrator`，用于访问底层 SMBus / EC / MSR 传感器以读取主板风扇、水泵转速与 CPU 温度）

### 从源码编译

```powershell
git clone https://github.com/RedContritio/openAigo.git
cd openAigo

# 构建全解决方案（默认 Release，警告视为错误，产物输出到 build\out\）
dotnet build Aigo.slnx

# 运行离线回归测试套件（无需连接硬件，60 项测试）
.\build\tests\Aigo.Tests.exe

# 启动 GUI 客户端
.\build\out\Aigo.exe
```

### 发布单文件可执行包

```powershell
dotnet publish src\Aigo.App\Aigo.App.csproj -c Release -r win-x64 `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=none --self-contained false -o build\publish
```

> 产物目录约定：所有编译中间文件与输出均严格收敛在 `build/` 下（`build/obj`、`build/out`、`build/tests`），不污染源码目录。

---

## 命令行用法

### 1. GUI 主程序 (`Aigo.exe`)

| 参数 | 说明 |
| :--- | :--- |
| `--store <path>` | 指定 `store.json` 路径（默认 `%APPDATA%\aigo\store.json`） |
| `--theme <id\|name>` | 启动后直接进入主题编辑页并选中指定主题 |
| `--lang <locale>` | 临时指定本次运行语言：`zh-cn` / `en` / `zh-tw` / `ko` |
| `--tray` | 静默启动至系统托盘（开机自启计划任务使用此参数） |
| `--exit` | 向正在运行的单实例发送退出信号后立即退出 |
| `--trace` | 开启详细调试日志 |

```powershell
.\build\out\Aigo.exe --tray
.\build\out\Aigo.exe --theme 1750777436809 --lang en
.\build\out\Aigo.exe --exit
```

### 2. 无界面推流与控制 CLI (`Aigo.Transport.exe`)

适用于无 GUI、脚本自动化或无头调试场景：

```powershell
# 推送指定主题（1 fps，带指纹去重与 20 秒保活）
.\build\out\Aigo.Transport.exe --store "$env:APPDATA\aigo\store.json" --theme 绫华 --fps 1

# 附带同步背景文件（预热 12 帧后高速传输）
.\build\out\Aigo.Transport.exe --store "$env:APPDATA\aigo\store.json" --theme 绫华 --background --warmup 12

# 直连发送设备控制命令（亮度 / 旋转 / 休眠等）
.\build\out\Aigo.Transport.exe --ctl brightness=80 --out ctl.json

# 只读校验 AIC.FW 固件镜像（不执行任何刷写操作）
.\build\out\Aigo.Transport.exe --fw-info path\to\firmware.img
```

### 3. 离线渲染与诊断探针 (`AigoProbe.exe`)

无需连接硬件即可离线渲染主题或测试单条协议指令：

```powershell
.\build\out\AigoProbe.exe list "$env:APPDATA\aigo\store.json"
.\build\out\AigoProbe.exe render "$env:APPDATA\aigo\store.json" 绫华 out.png
.\build\out\AigoProbe.exe one conn
```

---

## 项目架构

项目采用严格分层的 3 层模块化架构，所有核心能力封装为纯库供单进程 GUI 与无头 CLI 共享：

```text
openAigo/
├── Aigo.slnx                     # 解决方案入口（Release 配置，TreatWarningsAsErrors=true）
├── Directory.Build.props         # 统一 net11.0-windows / x64 / 分析器与 build/ 输出目录约定
├── Directory.Build.targets       # 裁剪非 Windows x64 跨平台运行库
├── Directory.Packages.props      # NuGet 中央包版本管理
├── src/
│   ├── Aigo.Core/                # 基础层：JSON 解析/写出、Metrics 模型、HardwareSpec、FfmpegTool
│   ├── Aigo.Hardware/            # 采集层：LibreHardwareMonitorLib、Sensors、AudioVolume、SysInfo
│   ├── Aigo.Render/              # 渲染层：DirectWrite 互操作 + GDI+ 7 类控件渲染与主题加载
│   ├── Aigo.Transport/           # 传输层：Win32 Overlapped HID 管线、协议状态机、Streamer 会话、Control、Firmware 校验
│   ├── Aigo.App/                 # 表现层：原生 WPF 客户端（主壳、概览/设备/硬件/设置页、主题编辑器、托盘、单实例）
│   └── Aigo.Probe/               # 诊断与离线渲染 CLI 探针
├── tests/
│   └── Aigo.Tests/               # 60 项离线自动化测试（协议/渲染/UI 布局护栏/存储并发/安全防线）
├── scripts/                      # 辅助脚本
└── tools/aigo-re/                # 协议与文案校验 Python 工具集（aigo-re）
```

---

## 配置与数据文件

应用与官方客户端共用 `%APPDATA%\aigo\` 目录以实现平滑迁移，所有写入均采用临时文件落盘 + `File.Replace` 原子替换：

| 路径 | 用途 |
| :--- | :--- |
| `%APPDATA%\aigo\store.json`（及 `.bak`） | 主题库、素材索引与设备状态；主文件损坏时自动从 `.bak` 恢复 |
| `%APPDATA%\aigo\settings.json` | 应用设置（温标、开机自启、锁屏休眠、关窗行为） |
| `%APPDATA%\aigo\editor.json` | 界面语言偏好 |
| `%APPDATA%\aigo\media\` | 受管背景图片/视频与主题缩略图缓存 |
| `%APPDATA%\aigo\tools\ffmpeg.exe` | 按需自动下载的独立静态 `ffmpeg`（用于视频裁剪与抽帧） |
| `%APPDATA%\aigo\editor.log`（及 `.1`） | 运行日志（可在「设置 → 导出日志」中连同 `%TEMP%\aigo-error.log` 一键导出） |

---

## 安全边界与已知说明

1. **GUI 端固件刷写已主动禁用**：芯片原厂烧录工具（ArtInChip `upgcmd`）为闭源组件且存在刷砖风险，GUI 客户端已禁用固件刷写入口；CLI 仅推荐使用 `--fw-info` 进行只读 AIC.FW 镜像解析与逐组件 IEEE CRC32 校验。
2. **管理员权限原因**：Windows 下读取主板 SuperIO 风扇、水泵转速与部分 CPU 传感器需内核驱动接口权限；若以非管理员运行，硬件传感器将自动回退至基础系统计数器，其余主题编辑与推流功能不受影响。
3. **关于常驻内存**：本项目采用单进程 WPF 架构以兼顾低复杂度与毫秒级唤起体验；托盘常驻独占物理内存约 136–151 MB（主要来自 .NET / WPF / D3D9 运行时与硬件监控引擎），后台 CPU 占用低于 0.1%。

---

## 参与贡献

欢迎提交 Issue 与 Pull Request！提交代码前请确保：

1. 全量编译 `dotnet build Aigo.slnx` 保持 **0 warnings / 0 errors**（仓库开启了 `TreatWarningsAsErrors` 与 `.NET Analyzers`）。
2. 运行 `.\build\tests\Aigo.Tests.exe` 全部测试通过（当前 **60 / 60**），新增修复或特性请附带对应回归测试。
3. 若新增界面文案 `Lang.T("...")`，请同步在 `src/Aigo.App/Lang/strings.tsv` 或 `aliases.tsv` 注册（测试套件会自动校验全仓库本地化键覆盖率）。

---

## 免责声明与开源协议

- **免责声明**：本项目系针对自有硬件互操作性的独立开源研究与客户端实现，与爱国者（Aigo）/ Byyeetek 无任何官方关联，仓库不包含亦不再分发任何官方客户端二进制文件或受版权保护的素材。使用本软件产生的硬件风险由使用者自行承担。
- **开源协议**：本项目基于 [MIT License](LICENSE) 开源。
