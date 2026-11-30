"""真机核对用的非破坏性载荷清单。

这些命令**不**改存储、不写固件、不改 USB 身份、不强制重启；它们只是把静态推出来的载荷
发给设备，看它回 200 还是 400 —— 这是唯一能证明载荷格式对的办法。

原先是 `tools/hidprobe/validate-payloads.ps1` 里的表，搬到包里当数据；序列号从 9001 起，
避开真实客户端自己的序号区间。
"""
from __future__ import annotations

# (seq, 命令, 载荷)；载荷为 None 表示无 body 的请求
CASES: list[tuple[int, str, str | None]] = [
    (9001, "devStateGet", None),
    (9002, "osdState", '{"enable":true}'),
    (9003, "osdState", '{"enable":1}'),
    (9004, "screenDisplay", '{"enable":true}'),
    (9005, "displayInSleep", '{"enable":true}'),
    (9006, "presetThemeId", '{"index":1}'),
    (9007, "sysinfoDisplay", '{"items":["CPU Temperature","Date&Time"]}'),
    (9008, "sysinfoDisplay", '{"items":[]}'),
    (9009, "sleepClockId", '{"value":1}'),
    (9010, "timezone", '{"timezone":"Asia/Shanghai","offset":480}'),
    (9011, "log", '{"level":1,"option":0}'),
    (9012, "controlBox", '{"cmd":"info"}'),
    (9013, "waterBlockScreenId", '{"id":"Pre-set 1"}'),
    (9014, "mediaDelete", '{"fileName":"__no_such_file__.osd"}'),
    (9015, "softwareRotate", '{"enable":true}'),
    (9016, "shortcutLayout", '{"icons":[]}'),
    (9017, "zoom", '{"enable":false}'),
    (9018, "bootFinish", '{"value":1}'),
    (9019, "realtimeDisplay", '{"enable":false}'),
]
