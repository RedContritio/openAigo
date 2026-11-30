"""官方 renderer chunk 里的组件源码：按 `__name` 切，或按偏移切一段。

`component` 是"官方那个控件的默认值长什么样"的取证手段 —— `Kinds.Template` 里每一格
默认值都是这么抄出来的。`slice` 是更粗暴的一把刀：给定文件和起止偏移直接打印。
"""
from __future__ import annotations

import sys
from pathlib import Path

from .. import paths
from . import bundle


def component(name: str, span: int = 1600, back: int = 40) -> str:
    """按 `__name:"<name>"` 标记切出组件源码片段。"""
    marker = '__name:"' + name + '"'
    try:
        path, at = bundle.find_in_chunks(marker)
    except SystemExit:
        # 兼容旧路径：早期是在另一份解包目录（aigo-instr）里切的。
        legacy = Path.home() / "aigo-instr" / "resources" / "app" / "out" / "renderer" / "assets"
        hits = sorted(legacy.glob("index*.js")) if legacy.exists() else []
        if not hits:
            raise
        path = hits[0]
        at = bundle.read_text(path).find(marker)
        if at < 0:
            raise SystemExit(f"{path.name} 里没有 {marker!r}")
    text = bundle.read_text(path)
    print(f"// {path.name} @ {at}", file=sys.stderr)
    return text[max(0, at - back) : at + span]


def slice_file(source: str, start: int, stop: int) -> str:
    path = Path(source)
    if not path.exists():
        path = paths.require(paths.OFFICIAL_RENDERER / source, "renderer 产物")
    return bundle.read_text(path)[start:stop]
