<p align="center">
  <img src="docs/logo.svg" alt="openAigo logo" width="128" height="128" />
</p>

<h1 align="center">openAigo</h1>

<p align="center">
  <a href="https://github.com/RedContritio/openAigo/actions/workflows/ci.yml"><img src="https://github.com/RedContritio/openAigo/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <a href="https://github.com/RedContritio/openAigo"><img src="https://img.shields.io/badge/platform-Windows%20x64-0078D6.svg" alt="Platform" /></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-11.0%20WPF-512BD4.svg" alt=".NET" /></a>
  <a href="tests/OpenAigo.Tests"><img src="https://img.shields.io/badge/tests-71%20passing-2ea44f.svg" alt="Tests" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-MIT-yellow.svg" alt="License: MIT" /></a>
</p>

> 面向 **Aigo / Byyeetek** 机箱副屏与水冷屏的轻量级开源 Windows 客户端。

**openAigo** 使用原生 C# / WPF 单进程替代官方高占用的 Electron 客户端——**完全独立运行、无需安装官方软件、零遥测上报**，并平滑兼容官方 `store.json` 主题配置。

---

## 核心特性

- **轻量独立运行**：内置 [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) 读取 CPU/GPU/内存/硬盘/风扇与水泵数据；独立使用 `%APPDATA%\openAigo\` 数据目录（与官方隔离、互不误删），视频裁剪按需自动下载独立 `ffmpeg.exe`。
- **双模式无感推流**：默认采用官方 1.5.8 协议的**实时模式**（整帧合成 JPEG 推送，切换主题无黑屏闪烁、背景与 HUD 严丝合缝），同时支持在「设置 → 推流模式」中热切换至传统**双图层模式**。
- **双界面主题**：默认采用 **简约蓝白**（低眩光柔雾灰蓝白），同时提供 **官方紫色**（复刻原版暗紫），可在「设置 → 界面主题」中零重启即时切换。
- **可视化主题编辑器**：支持 7 类控件编辑、拖拽吸附与参考线、多选对齐/分布、撤销/重做、图片与 MP4/GIF 动态背景裁剪预览，以及 `.zip` 主题包导入导出；提供现代化属性面板（开关、数值步进器、取色与色值直填、九宫格矢量对齐）。
- **状态概览与设备控制**：实时展示硬件状态仪表盘与详细硬件信息，支持热插拔识别、亮度调节、屏幕旋转、息屏超时、休眠/唤醒与设备重置。
- **长期驻留与独立安装**：支持单文件绿色运行与一键系统安装（固定安装至 `C:\Program Files\openAigo\openAigo.exe`，注册开始菜单/桌面快捷方式、Windows「已安装的应用」卸载项与高权限开机自启，卸载默认保留用户主题且零残留）、单实例托盘驻留、锁屏/休眠自动联动息屏，以及简/繁/英/韩四语和 `°C` / `°F` 切换。

---

## 性能对比

实测环境：Windows 11 x64（RTX 5070 Ti），驱动 `1920×462` 宽屏 + 动态视频背景实时推流：

| 指标 | 官方 Electron 客户端 (1.3.10) | openAigo (`openAigo.exe`，托盘驻留) |
| :--- | :--- | :--- |
| **产物目录体积** | ~629 MB | **~9.0 MB** |
| **进程 / 线程数** | 5 进程 / ~175 线程 | **1 进程 / ~35–47 线程** |
| **CPU 占用** | ~17.3% 单核 | **~2.4% 单核（0.075% 总占用）** |
| **独占物理内存** | ~440–600+ MB | **~136–151 MB** |
| **磁盘日志写入** | 最高 ~1 GB / 天 | **近乎 0**（带轮转） |

---

## 支持设备

| 项目 | 说明 |
| :--- | :--- |
| **已验证型号** | 星璨 大岚 / 星璨 辰 / 星璨 岚 / 冰魄 R360 / 星璨 S360 等同平台 `d211` 副屏与水冷屏 |
| **支持画布** | `1920×462` 宽屏、`480×480` 方形/圆形屏等自适应分辨率 |
| **配置兼容** | 独立使用 `%APPDATA%\openAigo\` 数据目录，安装时支持一键从官方 `%APPDATA%\aigo\` 迁移主题与背景素材 |

---

## 快速开始

### 环境要求

- Windows 10 / Windows 11 (x64)
- [.NET 11 SDK](https://dotnet.microsoft.com/)（仅从源码编译时需要）

### 编译与运行

```powershell
git clone https://github.com/RedContritio/openAigo.git
cd openAigo

# 构建全解决方案（默认 Release，产物输出在 build\out\）
dotnet build OpenAigo.slnx

# 运行自动化测试（无需连接硬件，71 项）
.\build\tests\OpenAigo.Tests.exe

# 启动客户端
.\build\out\openAigo.exe
```

### 发布单文件包

```powershell
# 自包含单文件（无需目标机安装 .NET 运行时，~65 MB）
dotnet publish src\OpenAigo.App\OpenAigo.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -o build\publish-standalone

# 轻量单文件（需目标机已安装 .NET 11 Windows Desktop Runtime，~6.5 MB）
dotnet publish src\OpenAigo.App\OpenAigo.App.csproj -c Release -r win-x64 `
  --self-contained false -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=none -o build\publish-net11
```

### 常用启动参数

```powershell
.\openAigo.exe --tray                   # 静默启动到系统托盘
.\openAigo.exe --install                # 交互式安装/覆盖更新到 C:\Program Files\openAigo（支持一键导入官方主题）
.\openAigo.exe --uninstall              # 零残留卸载（默认保留 %APPDATA%\openAigo 主题与配置）
.\openAigo.exe --theme <id|name>        # 启动并打开指定主题
.\openAigo.exe --lang zh-cn|en|zh-tw|ko # 临时指定界面语言
.\openAigo.exe --exit                   # 优雅退出已运行的实例
```

无界面脚本推流与完整参数、架构与协议细节请参阅：
- [架构、命令行与开发指南](docs/cli-and-architecture.md)
- [USB HID 通信协议概要](docs/protocol.md)

---

## 目录结构

```text
openAigo/
├── OpenAigo.slnx             # 解决方案入口（Release，TreatWarningsAsErrors=true）
├── docs/                     # 项目 Logo 与详细文档（协议 / CLI / 开发指南）
├── src/
│   ├── OpenAigo.Core/        # 通用模型、配置读写与工具
│   ├── OpenAigo.Hardware/    # 硬件传感器与系统规格采集
│   ├── OpenAigo.Render/      # 主题画布与控件渲染
│   ├── OpenAigo.Transport/   # USB 通信、推流会话与设备控制
│   ├── OpenAigo.App/         # WPF 主客户端（双主题、编辑器、概览与设置页）
│   └── OpenAigo.Probe/       # 离线渲染与诊断工具
└── tests/OpenAigo.Tests/     # 71 项离线自动化测试
```

---

## 注意事项与开源协议

- **管理员权限**：读取主板风扇、水泵转速及部分 CPU 传感器需要管理员权限；非管理员运行时会自动回退至基础计数器，不影响编辑器与推流。
- **固件刷写已禁用**：出于防变砖安全考虑，GUI 客户端主动禁用了固件刷写功能。
- **免责声明**：本项目为独立开源研究与客户端实现，与爱国者（Aigo）/ Byyeetek 无官方关联，不包含任何官方二进制文件或受版权保护素材。
- **开源协议**：[MIT License](LICENSE)
