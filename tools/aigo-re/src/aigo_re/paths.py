"""工程根、工作区与常用输入目录。

这是全包唯一的路径来源：任何脚本都不许再写 `D:\\Tools\\openAigo\\...`，也不许自己
`Path(__file__).parent.parent`。

ROOT 的解析顺序，按"打包之后还能用"来排：

1. 环境变量 `AIGO_ROOT` —— 明确指定，最高优先；
2. 从当前工作目录往上找带 `Aigo.slnx` 的那一级 —— `pip install` 之后仍在仓库里跑；
3. 从本文件往上找 —— 源码树内直接跑（`tools/aigo-re/src/aigo_re/paths.py`）。

`AIGO_LOCAL` 同理可以覆盖 `_local`（录包、拆出来的官方包、固件样本都在那儿，被 git 忽略）。
"""
from __future__ import annotations

import os
from pathlib import Path

MARKER = "Aigo.slnx"


def _walk_up(start: Path) -> Path | None:
    for parent in [start, *start.parents]:
        if (parent / MARKER).exists():
            return parent
    return None


def _resolve_root() -> Path:
    env = os.environ.get("AIGO_ROOT")
    if env:
        return Path(env).resolve()
    from_cwd = _walk_up(Path.cwd().resolve())
    if from_cwd is not None:
        return from_cwd
    from_file = _walk_up(Path(__file__).resolve().parent)
    if from_file is not None:
        return from_file
    raise SystemExit(
        "找不到工程根：往上没有 Aigo.slnx。设置 AIGO_ROOT 指向 openAigo 仓库根目录。"
    )


ROOT = _resolve_root()
LOCAL = Path(os.environ.get("AIGO_LOCAL") or (ROOT / "_local")).resolve()
DOCS = ROOT / "docs"
SRC = ROOT / "src"
TOOLS = ROOT / "tools"
DATA = Path(__file__).resolve().parent / "data"

# 官方客户端安装位置与它拆出来的产物
OFFICIAL_INSTALL = Path(r"C:\Program Files\AIGO")
OFFICIAL_RENDERER = LOCAL / "renderer" / "out" / "renderer" / "assets"
OFFICIAL_MAIN = LOCAL / "renderer" / "out" / "renderer"
OFFICIAL_CSS = LOCAL / "official_css"
OFFICIAL_UI = LOCAL / "official_ui"
RECORDINGS = LOCAL / "recordings"
FRAMES = LOCAL / "frames_theme"
REF_RENDER = LOCAL / "refrender"


def local(*parts: str) -> Path:
    """工作区（`_local`）里的一个路径。"""
    return LOCAL.joinpath(*parts)


def require(path: Path, what: str = "输入") -> Path:
    """缺文件时给人话，而不是甩一个裸的 FileNotFoundError。"""
    if not path.exists():
        raise SystemExit(f"{what} 不存在：{path}（可用 AIGO_ROOT / AIGO_LOCAL 指到别处）")
    return path


def renderer_asset(name: str) -> Path:
    """官方 renderer 目录里的一个文件（`index-*.js`、`themeData-*.css` 之类）。"""
    return require(OFFICIAL_RENDERER / name, "官方 renderer 产物")
