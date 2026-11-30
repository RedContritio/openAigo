"""把静态推出来的载荷逐条打到真机上核对。

**默认只打印计划，不发包** —— 这个命令碰的是真实硬件，一定要显式 `--yes` 才动。
每条之间停 600 ms，和当初那份 PowerShell 脚本的节奏一致（设备处理不过来会回 400）。

探针用 `build\\out\\AigoProbe.exe`（`src/Aigo.Probe`）的 `one` 动词：
`AigoProbe.exe one <cmd> <body|空> <seq>`。
"""
from __future__ import annotations

import subprocess
import time
from pathlib import Path

from .. import paths
from .cases import CASES

DEFAULT_PROBE = paths.ROOT / "build" / "out" / "AigoProbe.exe"
GAP_MS = 600


def validate(probe: str | None, yes: bool, only: str | None) -> int:
    exe = Path(probe) if probe else DEFAULT_PROBE
    selected = [case for case in CASES if only is None or case[1] == only]
    if not selected:
        print(f"清单里没有命令 {only!r}")
        return 1

    print(f"探针：{exe}")
    print(f"用例：{len(selected)} 条（非破坏性命令）")
    for seq, cmd, body in selected:
        print(f"  {seq}  {cmd:22} {body or '<无 body>'}")

    if not yes:
        print("\n只打印计划，没有发包。确认要发就加 --yes 重跑（会动真设备）。")
        return 3
    if not exe.exists():
        print(f"\n找不到探针 {exe}：先 dotnet build Aigo.slnx")
        return 1

    failures = 0
    for seq, cmd, body in selected:
        print(f"\n==== {cmd}  {body or ''}")
        done = subprocess.run([str(exe), "one", cmd, body or "", str(seq)],
                              capture_output=True, text=True, encoding="utf-8", errors="replace")
        lines = [line for line in (done.stdout or "").splitlines() if line.strip()]
        for line in lines[1:]:
            print("  " + line)
        if done.returncode != 0:
            failures += 1
            print("  退出码 " + str(done.returncode))
        time.sleep(GAP_MS / 1000.0)

    print(f"\n{len(selected) - failures}/{len(selected)} 条有应答")
    return 0 if failures == 0 else 1
