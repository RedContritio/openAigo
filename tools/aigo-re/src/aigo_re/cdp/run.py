"""用 Chrome DevTools 协议驱动官方 Electron 客户端（把 UI 操作变成协议样本）。"""
from __future__ import annotations

import shutil
import subprocess
from pathlib import Path

SCRIPT = Path(__file__).resolve().parent / "node" / "cdp.mjs"


def run(args: list[str]) -> int:
    """原样透传给 node：`aigo-re cdp targets --port 9222` / `selftest` / …"""
    node = shutil.which("node")
    if node is None:
        raise SystemExit("需要 Node 才能跑 CDP 客户端：装 Node 后重试。")
    done = subprocess.run([node, str(SCRIPT), *args])
    return done.returncode
