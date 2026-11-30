# Aigo / Byyeetek (`d211`) USB HID 通信协议概要

本文档总结 `openAigo` 针对 Aigo / Byyeetek `d211`（ArtInChip D13x）机箱副屏与水冷屏实现的 USB HID 协议与双图层推流机制。

---

## 1. 硬件与 HID 端点

| 项目 | 规格 |
| :--- | :--- |
| **USB VID / PID** | `VID_1D6B & PID_0103` |
| **HID 报告长度** | 输入 `1025` 字节 / 输出 `1025` 字节（1 字节报告 ID `0x00` + `1024` 字节载荷） |
| **主控平台** | ArtInChip D13x（RISC-V，ByOS / Luban-lite + LVGL 8） |
| **支持分辨率** | 宽屏 `1920×462`（320:77）、方形/圆形 `480×480`（1:1）等自适应画布 |
| **已知板卡代号** | `C03P02S1099`（星璨 大岚）、`C0TP02S1099`（星璨 辰）、`C03P04S0600`（星璨 岚）、`C03P05S0273`（冰魄 R360）、`C03P06S0340`（星璨 S360） |

---

## 2. 控制帧与转义规则（`DataFrameTLV`）

```text
0x5A | Type (1B) | Length (1B/2B) | Payload (...) | Checksum (1B) | 0x5A
```

- **帧界定符**：首尾均为 `0x5A`；帧内若出现 `0x5A` 或 `0x5B`，按 `0x5B 0x01` / `0x5B 0x02` 转义（响应侧超 255 字节使用双字节长度）。
- **校验和**：`(sum(payload) + frameLength) & 0xFF`。
- **载荷格式**：类 HTTP 文本报文：
  ```http
  POST <cmd> 1
  SeqNumber=<n>
  Date=<unix_ms>
  ContentType=json
  ContentLength=<body_len>

  <body>
  ```
  - `SeqNumber` 单调递增，设备返回 `AckNumber = Seq + 1`。
  - 带正文请求需携带 `ContentType=json`；无正文请求（如 `conn`）不带该头。
  - 所有写入报告统一补零填充至 `1025` 字节，避免 Windows Overlapped `WriteFile` 对短报告报错 `ERROR_INVALID_PARAMETER (87)`。

---

## 3. 双图层推流会话流程

```text
1. 连接握手：POST conn → POST power({"event":"resume"}) → POST osdState({"enable":true})
2. 模式确认：若设备处于 mode=0（如恢复出厂），发送 POST mode({"value":1}) 进入叠加态
3. 背景同步（按需）：
   预热 >= 12 帧进入热态高速通道 → POST transport(type=media, 0x00)
   → 1025B 分块流（末块补齐）→ POST transported({"md5":..., "fileName":...}) → mode=1
4. OSD 实时循环（1 fps）：
   渲染透明 PNG 叠加层 → 仅在画面指纹变化或满 20 秒防黑屏心跳时发送
   → POST transport(0x01) → 分块 → POST transported
```

### 关键工程约束
- **单写句柄 + 独立读句柄**：控制指令与数据分块共用同一异步重叠写句柄，避免 Windows HID 驱动层双写竞争导致吞吐骤降。
- **落盘校验**：只有 `transported` 返回 `{"state":"success"}` 才视为文件真正落盘；返回空正文视为丢弃。同名文件体积变大前需先发 `mediaDelete` 释放旧分配。
- **板载背景复用**：启动接管已处于 `mode=1` 叠加态的设备时直接复用板载 Flash 中的现有背景，减少 Flash 擦写与黑屏闪烁；仅在切换主题、背景变更或设备复位（`mode=0`）时上传。
- **背压与重试上限**：背景大文件提交超时 `>= 5s` 且限制最大重试次数，杜绝异常链路下的无限重传循环。

---

## 4. 常用设备控制命令

| 命令 | 载荷示例 | 作用 |
| :--- | :--- | :--- |
| `conn` | 无 | 查询设备状态（版本、分辨率、剩余空间 `space` KB、亮度、角度、`mode`、`osdState`） |
| `brightness` | `{"value":80}` | 设置背光亮度（`0–100`） |
| `degree` | `{"value":180}` | 设置屏幕旋转角度（宽屏 `0/180`，圆屏 `0/90/180/270`） |
| `power` | `{"event":"sleep"\|"resume"}` | 屏幕休眠 / 唤醒 |
| `timeout` | `{"value":0\|10}` | 退出软件后保持亮屏（`0`）或自动息屏 |
| `recovery` | `{}` | 恢复出厂设置 |
