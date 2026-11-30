"""在压缩成一行的官方产物里定位东西。

两条规矩：

* 官方 bundle 里常有非 UTF-8 字节，**样式表一律按 latin-1 读**，这样每个字节都原样保留，
  正则匹配到的 base64 与坐标不会被解码器悄悄改掉；
* 括号配对必须跳过字符串 —— `"{` 出现在模板串里是常事，不跳就会把切片切在半路。
"""
from __future__ import annotations

from pathlib import Path

from .. import paths

QUOTES = "\"'`"


def read_text(path: Path, encoding: str = "utf-8") -> str:
    return Path(path).read_text(encoding=encoding, errors="replace")


def read_latin1(path: Path) -> str:
    return Path(path).read_bytes().decode("latin-1")


def slice_balanced(text: str, open_index: int) -> str:
    """从 `text[open_index]` 的 `{` 起切出一个完整对象字面量（含首尾花括号）。"""
    depth = 0
    quote: str | None = None
    i = open_index
    while i < len(text):
        ch = text[i]
        if quote:
            if ch == "\\":
                i += 2
                continue
            if ch == quote:
                quote = None
            i += 1
            continue
        if ch in QUOTES:
            quote = ch
        elif ch == "{":
            depth += 1
        elif ch == "}":
            depth -= 1
            if depth == 0:
                return text[open_index : i + 1]
        i += 1
    raise SystemExit(f"括号不配平：起点 {open_index}")


def renderer_chunks() -> list[Path]:
    """官方 renderer 的所有 `index-*.js` chunk，按文件名排序。"""
    hits = sorted(paths.OFFICIAL_RENDERER.glob("index-*.js"))
    if not hits:
        raise SystemExit(
            f"没找到官方 renderer chunk：{paths.OFFICIAL_RENDERER}\\index-*.js\n"
            "先把官方客户端解包到 _local/renderer（见 aigo-re doctor）。"
        )
    return hits


def css_files() -> list[Path]:
    """官方样式表产物（`*.css`）。"""
    hits = sorted(paths.OFFICIAL_RENDERER.glob("*.css"))
    if not hits:
        raise SystemExit(f"没找到官方样式表：{paths.OFFICIAL_RENDERER}\\*.css")
    return hits


def find_in_chunks(marker: str) -> tuple[Path, int]:
    """在 renderer 的各个 chunk 里找标记，返回（文件, 下标）。"""
    for path in renderer_chunks():
        text = read_text(path)
        at = text.find(marker)
        if at >= 0:
            return path, at
    raise SystemExit(f"所有 renderer chunk 里都没有 {marker!r}：官方改版了，标记要重找。")
