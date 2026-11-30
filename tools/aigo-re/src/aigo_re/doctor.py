"""体检：这台机器上缺哪些输入，各自从哪儿拿。

存在的理由是"脚本各自甩 FileNotFoundError"这件事本身 —— 现在一条命令把全部输入
列出来，缺的标出来，并给出去哪儿拿的那一步。
"""
from __future__ import annotations

import shutil
import sys
from dataclasses import dataclass
from pathlib import Path

from . import paths


@dataclass
class Input:
    what: str
    path: Path
    how: str
    required: bool = True


def _inputs() -> list[Input]:
    return [
        Input("官方 renderer 产物（拆包）", paths.OFFICIAL_RENDERER,
              "aigo-re unpack asar（把官方 app.asar 展开到 _local/renderer）"),
        Input("官方安装目录 app.asar", paths.OFFICIAL_INSTALL / "resources" / "app.asar",
              "装官方 AIGO 客户端；只有取主题箭头图时才需要"),
        Input("官方 CSS 拆分结果", paths.OFFICIAL_CSS, "aigo-re css split", required=False),
        Input("四语言字典", paths.DATA / "i18n.json", "aigo-re lang extract"),
        Input("Windows SDK 的 dwrite.h", Path(r"C:\Program Files (x86)\Windows Kits\10\Include")
              / "10.0.26100.0" / "um" / "dwrite.h",
              "装 Windows SDK（校验 DWrite 的 vtable 顺序用）"),
        Input("参考图（圆弧/文字）", paths.REF_RENDER, "aigo-re render ref arc", required=False),
        Input("录包样本", paths.LOCAL, "aigo-re patch install --app-dir <解开的 app> --yes 后启动官方客户端录制",
              required=False),
    ]


def _describe(path: Path) -> str:
    if not path.exists():
        return "缺失"
    if path.is_dir():
        count = sum(1 for _ in path.iterdir())
        return f"在（{count} 项）"
    return f"在（{path.stat().st_size} 字节）"


def _firmware_samples() -> list[Path]:
    if not paths.LOCAL.exists():
        return []
    return sorted(p for p in paths.LOCAL.iterdir() if p.suffix.lower() in (".img", ".bin"))


def run() -> int:
    print(f"工程根 ROOT  = {paths.ROOT}")
    print(f"工作区 LOCAL = {paths.LOCAL}")
    print(f"数据目录     = {paths.DATA}")
    print()

    missing_required = 0
    for item in _inputs():
        state = _describe(item.path)
        flag = "OK  " if item.path.exists() else ("缺  " if item.required else "可选")
        if not item.path.exists() and item.required:
            missing_required += 1
        print(f"  [{flag}] {item.what:<26} {state}")
        if not item.path.exists():
            print(f"         → {item.how}")

    samples = _firmware_samples()
    print(f"\n  固件样本：{len(samples)} 个" + ("" if samples else "（放 *_local\\*.img 即可）"))
    for path in samples[:6]:
        print(f"         {path.name}（{path.stat().st_size} 字节）")

    print("\n运行环境：")
    print(f"  python {sys.version.split()[0]}")
    node = shutil.which("node")
    print(f"  node   {node or '缺失（lang extract 需要）'}")
    try:
        import PIL  # noqa: F401

        print(f"  Pillow {PIL.__version__}")
    except Exception:
        print("  Pillow 缺失（渲染对拍需要：pip install Pillow）")

    if missing_required:
        print(f"\n缺 {missing_required} 样必需输入，上面标 [缺] 的就是。")
        return 1
    print("\n必需输入齐全。")
    return 0
