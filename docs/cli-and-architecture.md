# 架构、命令行与开发指南

---

## 1. 模块分层架构

项目采用 3 层模块化架构，所有核心能力封装在无 UI 类库中，由单进程 WPF 主程序与无头 CLI 共享：

```text
openAigo/
├── OpenAigo.slnx                     # 解决方案入口（默认 Release，TreatWarningsAsErrors=true）
├── Directory.Build.props             # net11.0-windows / x64 / .NET 分析器 / build/ 输出目录约定
├── Directory.Build.targets           # 裁剪非 Windows x64 跨平台运行库
├── Directory.Packages.props          # NuGet 中央包版本管理
├── docs/                             # 项目 Logo 与技术文档
├── src/
│   ├── OpenAigo.Core/                # 基础层：JSON 解析/写出、Metrics 模型、HardwareSpec、FfmpegTool
│   ├── OpenAigo.Hardware/            # 采集层：LibreHardwareMonitorLib、Sensors、AudioVolume、SysInfo
│   ├── OpenAigo.Render/              # 渲染层：DirectWrite + GDI+ 7 类控件渲染与主题加载
│   ├── OpenAigo.Transport/           # 传输层：Win32 Overlapped HID、协议状态机、Streamer、Control、Firmware 校验
│   ├── OpenAigo.App/                 # 表现层：原生 WPF 客户端（双主题色板、重绘属性面板、托盘、单实例）
│   └── OpenAigo.Probe/               # 离线渲染与协议诊断探针 CLI
└── tests/
    └── OpenAigo.Tests/               # 64 项离线自动化测试（协议/渲染/UI 布局与双主题护栏/存储并发/自安装与数据迁移/安全防线）
```

> **构建产物约定**：所有中间文件与构建产物均集中在 `build/`（仅 `build/obj`、`build/out`、`build/tests`），不污染源码目录。

---

## 2. 命令行用法

### GUI 主程序 (`openAigo.exe`)

| 参数 | 说明 |
| :--- | :--- |
| `--store <path>` | 指定 `store.json` 路径（默认 `%APPDATA%\openAigo\store.json`） |
| `--theme <id\|name>` | 启动后直接进入主题编辑页并选中指定主题 |
| `--lang <locale>` | 临时指定界面语言：`zh-cn` / `en` / `zh-tw` / `ko` |
| `--tray` | 静默启动至系统托盘（开机自启计划任务使用此参数） |
| `--install` | 将当前单文件客户端安装/覆盖更新到 `C:\Program Files\openAigo\openAigo.exe`（含快捷方式、卸载项、开机自启与可选官方数据迁入） |
| `--uninstall` | 零残留卸载系统目录中的 `openAigo`（默认保留 `%APPDATA%\openAigo`） |
| `--quiet` | 配合 `--install` / `--uninstall` 使用，静默无弹窗执行 |
| `--delete-data` | 配合 `--uninstall` 使用，同时删除 `%APPDATA%\openAigo` 主题与配置 |
| `--import-official` | 配合 `--install --quiet` 使用，自动从 `%APPDATA%\aigo` 迁入主题与素材 |
| `--no-startup` | 配合 `--install` 使用，安装时不开启开机自启 |
| `--no-desktop-shortcut` | 配合 `--install` 使用，安装时不创建桌面快捷方式 |
| `--exit` | 向已运行的单实例发送优雅退出信号 |
| `--trace` | 开启详细调试日志 |

### 无界面推流与控制 CLI (`OpenAigo.Transport.exe`)

```powershell
# 推送指定主题（1 fps，带指纹去重与 20 秒保活）
.\build\out\OpenAigo.Transport.exe --store "$env:APPDATA\openAigo\store.json" --theme <主题名> --fps 1

# 附带同步背景文件
.\build\out\OpenAigo.Transport.exe --store "$env:APPDATA\openAigo\store.json" --theme <主题名> --background --warmup 12

# 直连发送设备控制命令（亮度 / 旋转 / 休眠等）
.\build\out\OpenAigo.Transport.exe --ctl brightness=80 --out ctl.json

# 只读校验 AIC.FW 固件镜像（不执行任何刷写）
.\build\out\OpenAigo.Transport.exe --fw-info path\to\firmware.img
```

### 离线渲染探针 (`OpenAigo.Probe.exe`)

```powershell
.\build\out\OpenAigo.Probe.exe list "$env:APPDATA\openAigo\store.json"
.\build\out\OpenAigo.Probe.exe render "$env:APPDATA\openAigo\store.json" <主题名> out.png
.\build\out\OpenAigo.Probe.exe one conn
```

---

## 3. 配置与数据目录（`%APPDATA%\openAigo\`）

`openAigo` 使用独立数据目录 `%APPDATA%\openAigo\`，与官方 `%APPDATA%\aigo\` 完全隔离（卸载官方软件不会误删本客户端主题与背景素材）；安装时与设置页均支持从 `%APPDATA%\aigo\` 单向只读导入主题并将背景素材深拷贝托管至本目录。所有配置文件写入均采用临时文件落盘 + `File.Replace` 原子替换：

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

1. **零警告编译**：运行 `dotnet build OpenAigo.slnx` 确保 **0 warnings / 0 errors**（仓库开启 `TreatWarningsAsErrors` 与 `.NET Analyzers`）。
2. **全量测试通过**：运行 `.\build\tests\OpenAigo.Tests.exe` 确保全部 **64 / 64** 用例通过。
3. **本地化键完整**：新增 `Lang.T("...")` 文案须同步注册到 `src/OpenAigo.App/Lang/strings.tsv` 或 `aliases.tsv`（测试套件自动校验全仓库覆盖率）。
4. **双主题资源键对齐**：修改 `ThemePurple.xaml` 或 `ThemeBlueWhite.xaml` 时保持语义资源键 1:1 对齐（测试套件自动校验）。
