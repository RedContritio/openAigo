"""参考图：用官方绘制函数在无头 Chromium 里跑出"标准答案"。

三支脚本都在 `ref/` 下，都是 Node + 系统 Chrome：

* `render_ref.mjs` —— 圆弧配色参考图（22 组），`Renderer.Arc` 的数值依据；
* `text_probe.mjs` —— 官方渲染器的文字度量；
* `font_probe.mjs` —— 字形覆盖率对比（GDI+ vs DirectWrite 那组数字）。

之所以留在 JS：它们要把官方 bundle 里切出来的绘制函数**原样**跑起来，Chromium 的 Skia
才是同一套光栅器。Python 只负责转参数与转输出。
"""
from __future__ import annotations

import shutil
import subprocess
from pathlib import Path

from .. import paths

REF = Path(__file__).resolve().parent / "ref"
SCRIPTS = {"arc": "render_ref.mjs", "text": "text_probe.mjs", "font": "font_probe.mjs"}


def run(kind: str, out: str | None, chrome: str | None, extra: list[str]) -> int:
    script = REF / SCRIPTS[kind]
    node = shutil.which("node")
    if node is None:
        raise SystemExit("需要 Node 才能跑参考图：装 Node 后重试。")
    args = [node, str(script)]
    args += ["--out", out or str(paths.REF_RENDER)]
    if chrome:
        args += ["--chrome", chrome]
    args += extra
    print("跑：" + " ".join(args))
    return subprocess.run(args).returncode
