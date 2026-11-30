# 架构、命令行与开发指南

---

## 1. 模块分层架构

项目采用 3 层模块化架构，所有核心能力封装在无 UI 类库中，由单进程 WPF 主程序与无头 CLI 共享：

```text
openAigo/
├── Aigo.slnx                     # 解决方案入口（默认 Release，TreatWarningsAsErrors=true）
├── Directory.Build.props         # net11.0-windows / x64 / .NET 分析器 / build/ 输出目录约定
├── Directory.Build.targets       # 裁剪非 Windows x64 跨平台运行库
├── Directory.Packages.props      # NuGet 中央包版本管理
├── docs/                         # 项目 Logo 与技术文档
├── src/
│   ├── Aigo.Core/                # 基础层：JSON 解析/写出、Metrics 模型、HardwareSpec、FfmpegTool
│   ├── Aigo.Hardware/            # 采集层：LibreHardwareMonitorLib、Sensors、AudioVolume、SysInfo
│   ├── Aigo.Render/              # 渲染层：DirectWrite + GDI+ 7 类控件渲染与主题加载
│   ├── Aigo.Transport/           # 传输层：Win32 Overlapped HID、协议状态机、Streamer、Control、Firmware 校验
│   ├── Aigo.App/                 # 表现层：原生 WPF 客户端（双主题色板、重绘属性面板、托盘、单实例）
│   └── Aigo.Probe/               # 离线渲染与协议诊断探针 CLI
└── tests/
    └── Aigo.Tests/               # 62 项离线自动化测试（协议/渲染/UI 布局与双主题护栏/存储并发/安全防线）
```

> **构建产物约定**：所有中间文件与构建产物均集中在 `build/`（仅 `build/obj`、`build/out`、`build/tests`），不污染源码目录。

---

## 2. 命令行用法

### GUI 主程序 (`Aigo.exe`)

| 参数 | 说明 |
| :--- | :--- |
| `--store <path>` | 指定 `store.json` 路径（默认 `%APPDATA%\aigo\store.json`） |
| `--theme <id\|name>` | 启动后直接进入主题编辑页并选中指定主题 |
| `--lang <locale>` | 临时指定界面语言：`zh-cn` / `en` / `zh-tw` / `ko` |
| `--tray` | 静默启动至系统托盘（开机自启计划任务使用此参数） |
| `--exit` | 向已运行的单实例发送优雅退出信号 |
| `--trace` | 开启详细调试日志 |

### 无界面推流与控制 CLI (`Aigo.Transport.exe`)

```powershell
# 推送指定主题（1 fps，带指纹去重与 20 秒保活）
.\build\out\Aigo.Transport.exe --store "$env:APPDATA\aigo\store.json" --theme <主题名> --fps 1

# 附带同步背景文件
.\build\out\Aigo.Transport.exe --store "$env:APPDATA\aigo\store.json" --theme <主题名> --background --warmup 12

# 直连发送设备控制命令（亮度 / 旋转 / 休眠等）
.\build\out\Aigo.Transport.exe --ctl brightness=80 --out ctl.json

# 只读校验 AIC.FW 固件镜像（不执行任何刷写）
.\build\out\Aigo.Transport.exe --fw-info path\to\firmware.img
```

### 离线渲染探针 (`AigoProbe.exe`)

```powershell
.\build\out\AigoProbe.exe list "$env:APPDATA\aigo\store.json"
.\build\out\AigoProbe.exe render "$env:APPDATA\aigo\store.json" <主题名> out.png
.\build\out\AigoProbe.exe one conn
```

---

## 3. 配置与数据目录（`%APPDATA%\aigo\`）

所有配置文件写入均采用临时文件落盘 + `File.Replace` 原子替换：

| 路径 | 用途 |
| :--- | :--- |
| `store.json`（及 `.bak`） | 主题库、素材索引与设备状态；主文件损坏时自动从 `.bak` 恢复 |
| `settings.json` | 温标、`uiTheme`（`purple` / `blue-white`）、开机自启、锁屏休眠、关窗行为 |
| `editor.json` | 界面语言偏好 |
| `media\` | 受管图片/视频素材与主题缩略图缓存 |
| `tools\ffmpeg.exe` | 按需自动拉取的独立静态 `ffmpeg`（视频裁剪与抽帧） |
| `editor.log`（及 `.1`） | 运行日志（可在「设置 → 导出日志」一键导出） |

---

## 4. 参与贡献与提交前检查

1. **零警告编译**：运行 `dotnet build Aigo.slnx` 确保 **0 warnings / 0 errors**（仓库开启 `TreatWarningsAsErrors` 与 `.NET Analyzers`）。
2. **全量测试通过**：运行 `.\build\tests\Aigo.Tests.exe` 确保全部 **62 / 62** 用例通过。
3. **本地化键完整**：新增 `Lang.T("...")` 文案须同步注册到 `src/Aigo.App/Lang/strings.tsv` 或 `aliases.tsv`（测试套件自动校验全仓库覆盖率）。
4. **双主题资源键对齐**：修改 `ThemePurple.xaml` 或 `ThemeBlueWhite.xaml` 时保持语义资源键 1:1 对齐（测试套件自动校验）。
