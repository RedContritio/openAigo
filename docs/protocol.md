# Aigo / Byyeetek (`d211`) 通信协议与渲染技术规范

本文档整理 `openAigo` 针对 Aigo / Byyeetek `d211`（ArtInChip D13x）机箱副屏与水冷屏实现的 USB HID 通信协议、双图层/实时推流机制、命令集、主题渲染规范以及固件只读校验格式。

---

## 1. 硬件与 HID 端点

| 项目 | 规格 |
| :--- | :--- |
| **USB VID / PID** | `VID_1D6B & PID_0103` |
| **HID 报告长度** | 输入 `1025` 字节 / 输出 `1025` 字节（1 字节报告 ID `0x00` + `1024` 字节载荷） |
| **主控平台** | ArtInChip D13x（RISC-V，ByOS / Luban-lite + LVGL 8） |
| **画布分辨率** | 宽屏 `1920×462`（320:77，素材常按 75% 编码为 `1440×346`）、方/圆屏 `480×480`（1:1）等自适应尺寸 |
| **已知板卡代号** | `C03P02S1099`（星璨 大岚）、`C0TP02S1099`（星璨 辰）、`C03P04S0600`（星璨 岚）、`C03P05S0273`（冰魄 R360）、`C03P06S0340`（星璨 S360） |

### `conn` 握手应答字段

```json
{
  "attribute": ["Status", "Fan", "Pump"],
  "OS": "Linux",
  "productId": "1",
  "version": { "app": "V1.0.7", "firmware": "V1.2.3", "hardware": "V2.0" },
  "space": 69972,
  "brightness": 100,
  "degree": 270,
  "sn": "<DEVICE_SN>",
  "osdState": 1,
  "mode": 1,
  "logo": 3,
  "timeout": 60
}
```

| 字段 | 含义 | 说明 |
| :--- | :--- | :--- |
| `space` | 设备剩余存储空间（单位 **KB**） | 仅在新建立连接时刷新，不可用于实时判断是否落盘 |
| `brightness` | 当前亮度（`0–100`） | 恢复出厂后复位为 `100` |
| `degree` | 当前旋转角度 | 宽屏常用 `90` / `270`（UI 显示 0° / 180°）；1:1 屏支持 `0` / `90` / `180` / `270` |
| `osdState` | OSD 叠加层使能标志（`0` / `1`） | 为 `0` 时设备接收帧但不合成显示 |
| `mode` | 显示模式 | `1` 为背景 + OSD 叠加模式 |
| `timeout` | 无新帧息屏超时（秒） | `0` = 常亮；默认 `60` |
| `attribute` | 设备支持的遥测能力 | 如 `Status`、`Fan`、`Pump` |

`devStateGet` 返回更完整的状态快照，额外包含 `bootFinish`、`displayInSleep`、`presetThemeId`、`sleepClockId`、`realtimeDisplay` 等字段。

---

## 2. 控制帧格式（`DataFrameTLV`）

```text
0x5A | Type (1B) | Length (1B / 2B) | Payload (...) | Checksum (1B) | 0x5A
```

| 字段 | 说明 |
| :--- | :--- |
| `0x5A` | 帧起始与结束界定符 |
| `Type` | `0x00` = 请求 / 普通响应；`0x01` = 含转义的响应；`0x03` = `STATE` 遥测长帧 |
| `Length` | 整帧字节数（含头尾与校验）；响应侧超 255 字节使用双字节长度或低字节回绕 |
| `Checksum` | `(sum(payload) + frameLength) & 0xFF` |

### 转义规则

帧载荷（及应答校验字节）内若出现 `0x5A` 或 `0x5B`，按两字节转义：
- `0x5A` → `0x5B 0x01`
- `0x5B` → `0x5B 0x02`
- 接收侧按 `0x5B xx → 0x59 + xx` 反解，并优先以报文头 `ContentLength` 截取正文，避免被转义后的长度字段偏差影响。

### 类 HTTP 文本载荷

**主机 → 设备（请求）**：

```http
POST <cmd> 1
SeqNumber=<n>
Date=<unix_ms>
ContentType=json
ContentLength=<body_len>

<body>
```

**设备 → 主机（应答）**：

```http
1 200
AckNumber=<n>
ContentType=json
ContentLength=<body_len>

<body>
```

- 命令名区分大小写；请求方法支持 `POST` / `STATE` / `GET` / `DELETE`。
- `SeqNumber` 必须单调递增，设备返回 `AckNumber = SeqNumber + 1`；数据块写入完成后的统一应答为 `AckNumber = 0`。
- 带正文（`body`）的请求必须携带 `ContentType=json`；无正文请求（如 `conn`）不带该头。
- 主机发送时封装进固定 1025 字节报告：`[0x00][帧字节 + 0x00 补齐至 1024 字节]`。

---

## 3. 会话生命周期与关键工程约束

### 3.1 双图层文件模式

连接后以 `conn → power resume` 唤醒面板。部分旧机型若回报 `osdState=0`，初始化时需确认 `osdState {"enable":true}`。已确认支持自动开启 OSD 的 FS0600 可直接走文件事务。

```text
预渲染目标 HUD
POST transport {"type":"media","fileSize":N,"fileName":"<file>"}
  ← 1 200 {"state":"success", ...}
写入数据块 (0x5C)
  ← 1 200 / AckNumber=0
POST transported {"md5":"<MD5>","fileName":"<file>"}
  ← 1 200 {"state":"success"}
```

主题切换先提交新背景。如果设备尚未确认处于模式 1，发送 `mode {"value":1}` 并等待 200。随后立即按同一文件协议发送目标 HUD。同日 HUD 覆盖 `yyyy-MM-dd.osd`。静态图片提交后即使 HUD 字节相同，也会补发 HUD 以应对固件重绑 OSD 源。

声明或提交收到空正文 200 时，文件事务保持未确认。发送端继续填写真实 MD5，已录到的文件会话也接受过 `"md5":"todo"`。普通媒体提交会检查文件名和字节数，MD5 校验行为视固件而定。

`timeout` 非零时，GUI 和命令行按设备报告的秒数计算保活间隔，最多 20 秒。设备设置为 `0` 时，内容相同的帧可一直复用。恢复出厂命令得到确认后退役旧链路，等待同一台设备重新响应 `conn`，再恢复选定的显示通道。

---

## 4. 数据块传输格式（`0x5C`）

每个数据块占一个 1025 字节 HID 输出报告，单块最多携带 **1000 字节**文件载荷：

| 偏移 | 长度 | 类型 / 值 | 说明 |
| :--- | :--- | :--- | :--- |
| `0` | 1 | `0x00` | HID 报告 ID |
| `1` | 1 | `0x5C` | 数据块魔数 |
| `2..3` | 2 | `u16 BE` | `本块有效字节数 + 21`（满块为 `1000 + 21 = 0x03FD`） |
| `4..5` | 2 | `u16 LE` | 传输序号（递增回绕，不可用于切分） |
| `6..7` | 2 | `u16 LE` | 分段累计块数（见下方 >256 块规则） |
| `8` | 1 | `u8` | 段内块序号（`0..255` 循环） |
| `9` | 1 | `u8` | `0x00` = 视频背景，`0x01` = OSD / 实时帧，`0x02` = PNG/JPG 静态背景 |
| `10..24` | 15 | `0x00` | 保留字节 |
| `25..1024` | ≤1000 | `byte[]` | 文件数据，尾部补 `0x00` 至整报告 1025 字节 |

### 4.1 末块必须补齐 1025 字节

在 Windows Overlapped `WriteFile` 下，向 1025 字节 HID 报告端点写入短报告会直接返回 `ERROR_INVALID_PARAMETER (87)`，导致末块丢失、整帧静默失败。末块必须补零至 1025 字节，有效载荷长度由偏移 `2..3`（`actualLen + 21`）表达。

### 4.2 超过 256 块的分段规则

因块序号为 8 位无符号整数（`0..255`），大文件按 256 块分段：

```text
totalBlocks = ceil(fileSize / 1000)
numChunks   = ceil(totalBlocks / 256)
base        = totalBlocks - 256 * (numChunks - 1)   // 首段 total 字段值

for k in 0 .. numChunks - 1:
    totalField = base + 256 * k                     // 末段恰好等于 totalBlocks
    for i in 0 .. chunkLen - 1:
        idx = i                                     // 每段从 0 起算
```

示例：472 块（~472 KB MP4）分 2 段，`totalField` 依次为 `216 → 472`；1020 块（~1 MB PNG）分 4 段，依次为 `252 → 508 → 764 → 1020`。块间无需逐块等待应答，整文件发完后设备统一回一个 `1 200 AckNumber=0`。

---

## 5. 两种推流模式对比

| 维度 | `transport` 双图层模式 | `realtimeDisplay` 实时全帧模式 |
| :--- | :--- | :--- |
| **触发方式** | `POST transport` → 块 → Ack0 → `POST transported` | `POST realtimeDisplay {"enable":true}` 后直接连发块 |
| **背景层** | 切主题时原文件直传一次（MP4/PNG，不二次压缩），设备端硬解循环播放 | PC 端将背景与 OSD 合成后作为完整画面推流 |
| **帧载荷** | 带 Alpha 透明通道的 RGBA PNG（仅 OSD 叠加层） | JFIF JPEG（全帧无透明通道） |
| **确认机制** | 每帧由 `transported` 返回 `{"state":"success"}` 确认 | 块流无应答包 |
| **带宽与帧率** | 仅 OSD 约 `10–20 KB/s`（1 fps + 指纹去重），背景流畅动态播放 | 取决于整帧大小，设备持续吞吐约 85 块/秒（纯 OSD ~3 fps，带复杂背景 ~0.7 fps） |

GUI 默认选择实时模式。实时初始化顺序为 `conn → power resume → STATE all {"heartbeat":1} → realtimeDisplay {"enable":true}`。启用获得 200 后发送整帧 JPEG。设备拒绝实时模式或视频无法在主机预解码时，GUI 回退到双图层模式。命令行可用 `--mode realtime` 选择实时推流。

---

## 6. 命令集速查

标量设置统一采用 `{"value": N}`，布尔开关统一采用 `{"enable": bool}`，旋转采用 `{"degree": N}`。

### 6.1 常用控制与传输命令

| 命令 | 请求载荷 | 说明 |
| :--- | :--- | :--- |
| `POST conn 1` | 无 | 握手并读取设备能力与状态 |
| `POST disconn 1` | 无 | 断开会话 |
| `POST devStateGet 1` | 无 | 读取完整设备状态快照（部分固件不按 `SeqNumber` 严格回 `AckNumber`） |
| `POST power 1` | `{"event":"resume"\|"suspend"\|"lock-screen"\|"unlock-screen"}` | 唤醒、休眠与锁屏联动（`suspend` 后客户端需自行停止推流以省带宽） |
| `POST brightness 1` | `{"value": 0..100}` | 设置屏幕亮度 |
| `POST rotate 1` | `{"degree": 0\|90\|180\|270}` | 屏幕旋转（幂等） |
| `POST timeout 1` | `{"value": seconds}` | 息屏超时秒数（`0` = 常亮） |
| `POST osdState 1` | `{"enable": true\|false}` | OSD 叠加层开关 |
| `POST mode 1` | `{"value": 1}` | 切换至背景 + OSD 叠加显示模式 |
| `POST realtimeDisplay 1` | `{"enable": true\|false}` | 开关实时 JPEG 推流模式（必须为布尔值） |
| `POST transport 1` | `{"type":"media"\|"firmware","fileSize":N,"fileName":"..."}` | 宣告传输文件；支持扩展名 `mp4`/`png`/`jpeg`/`gif`/`avi`/`osd`/`zip` |
| `POST transported 1` | `{"md5":"<hex>","fileName":"..."}` | 结束传输并校验落盘，成功回 `{"state":"success"}` |
| `POST mediaDelete 1` | `{"fileName":"<name>"}` | 删除指定媒体文件（仅传固定文件名，勿传通配符） |
| `POST recovery 1` | `{"enable": true}` | 恢复出厂设置并触发设备重启 |
| `POST reboot 1` | `{"enable": true}` | 重启设备 |

### 6.2 其他固件支持命令

| 命令 | 请求载荷 | 说明 |
| :--- | :--- | :--- |
| `POST screenDisplay 1` | `{"enable": bool}` | 屏幕显示总开关 |
| `POST displayInSleep 1` | `{"enable": bool}` | 休眠时是否保持显示 |
| `POST zoom 1` | `{"enable": bool}` | 画面缩放 |
| `POST presetThemeId 1` | `{"index": 0..8}` | 切换设备内置预设主题（正常自定义换主题直接 `transport` 新背景即可） |
| `POST waterBlockScreenId 1` | `{"id": "Pre-set 1".."Pre-set 9"}` | 水冷屏预设索引 |
| `POST sleepClockId 1` | `{"value": N}` | 休眠时钟样式 |
| `POST sysinfoDisplay 1` | `{"items": ["CPU Temperature", ...]}` | 硬件信息内置叠加项（9 项固定名称） |
| `POST timezone 1` | `{"timezone": "...", "offset": N}` | 时区设置 |
| `POST upgrade 1` | `{"enable": true}` | 进入升级模式（**GUI 客户端出于防变砖安全考虑已禁用刷写**） |

### 6.3 `STATE all 1` 遥测长帧

使用类型字节 `0x03` 发送硬件状态 JSON，包含 `cpu`、`gpu`、`memory`、`disk`、`network`、`fans`、`motherboard` 与 `timestamp` 字段（详见 `OpenAigo.Core` / `OpenAigo.Transport` 实现）。

---

## 7. 主题数据结构与控件渲染规范

### 7.1 `store.json` 与坐标系

主题列表存储在 `%APPDATA%\openAigo\store.json`（格式与官方 `store.json` 兼容）的 `customizationTheme[]` 中：

```json
{
  "id": 1750777436809,
  "name": "Example",
  "width": 1920,
  "height": 462,
  "ratio": "320:77",
  "background": { "type": "MP4", "path": "...", "pathData": "data:image/png;base64,..." },
  "osd": {
    "widget": [ { "id": "...", "type": "arc", "layerIndex": 0, "property": [ { } ] } ],
    "path": "...",
    "pathData": "data:image/png;base64,..."
  }
}
```

- 控件坐标位于 `property.canvasProperties` 空间（1920×462 宽屏为 `960×231`），推流渲染时按 `theme.width / canvasProperties.width` 缩放（宽屏 ×2）。
- 颜色字段兼容 `rgba(r, g, b, a)`、`rgb(r, g, b)`、`#rrggbb` 与 `#rgb` 三位简写。

### 7.2 七类控件

| `type` | 说明 | 核心属性 |
| :--- | :--- | :--- |
| `text` | 静态文本 | `content`、`fontSize`、`fontFamily`、`textColor`、`bold`、`italic`、`underline`、`writeMode` |
| `data` | 实时数据文本 | `source`（16 种数据源）及文本样式 |
| `arc` | 圆弧仪表 | `radius`、`width`、`angleStart`、`angleEnd`、`minValue`、`maxValue`、`startColor`、`endColor`、`bgColor`、`cornerRadius` |
| `chart` | 折线/柱状图 | `width`、`height`、`chartType`（`line`/`bar`）、`lineColor`、`lineWidth`、`maxTickCount`、`showGrid`、`maxValue` |
| `bar` | 进度条 | `width`、`height`、`cornerRadius`、`italicAngle`、`minValue`、`maxValue`、`startColor`、`endColor`、`bgColor` |
| `img` | 自定义图片 | `width`、`height`、`opacity`（`0–100`）、`base64` |
| `line` | 分隔线 | `width`、`height` |

### 7.3 数据源格式约定

- 数值类自动附加单位：`Usage` → `%`、`Temperature` → `°C`/`°F`（随设置切换）、`Frequency` → `MHz`、`Power` → `W`。
- 时间与文本类：`Time` = `HH:mm:ss`、`Time2` = `HH:mm`、`Date` = `yyyy-MM-dd`、`Week` = 中文星期全称（如 `星期四`）、`Week2` = 英文星期全称（如 `Thursday`）、`CPU Name` / `GPU Name` = 清洗后的营销型号名。

### 7.4 关键渲染细节（`OpenAigo.Render`）

- **圆弧渐变**：采用双段线性渐变（扫角 > 180° 且占比 ≥ 50% 时拆前后两半弧分别铺渐变并叠加），通过离屏逐像素生成渐变纹理配合 `TextureBrush` 避免 GDI+ `LinearGradientBrush` 在斜向渐变时的包围盒偏色，并用环形扇区填充消除 `Pen` 起端漏像素。
- **文本渲染**：未知字体显式回退至 `Microsoft YaHei`（避免 `.NET` 静默退回 `Microsoft Sans Serif`）；使用 `StringFormat.GenericTypographic` 消除 GDI+ 默认内缩；支持中文字体英文族名双语映射。
- **图表布局**：绘图区按 `grid` 百分比对齐整像素（关闭抗锯齿防止 1px 网格发虚）；单序列柱宽为 `0.69 × bandWidth`；折线平滑采用带包围盒钳制的三次贝塞尔控制点（`smooth = 0.3`）。

---

## 8. 固件镜像（`AIC.FW`）只读校验格式

`OpenAigo.Transport.exe --fw-info <image.img>` 仅提供只读校验（不执行刷写）：
- META 表每条记录占 `0x200` 字节，其中 `+0x088` 为**绝对文件偏移**（非相对载荷基址）、`+0x08C` 为字节长度、`+0x090` 为标准 IEEE CRC32。
- 校验流程会检查文件魔数、各分区越界情况以及全部组件（`image.info`、`image.updater.*`、`image.target.*`）的 CRC32 完整性。
