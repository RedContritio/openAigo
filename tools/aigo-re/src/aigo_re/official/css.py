"""官方样式表：拆成一条规则一行，或按选择器打印声明。

`split` 产出 `_local/official_css/*.txt`，文档里每一个 CSS 数值都从这儿取；`show` 是
"不跑程序也能对版式"的那一步 —— 给选择器，直接告诉你官方写了什么。
"""
from __future__ import annotations

import re
import sys
from pathlib import Path

from .. import paths
from . import bundle

MAX_BYTES = 200_000          # 单个样式表超过这个大小就不是组件样式，是全局重置，跳过


def rules(text: str) -> list[tuple[str, str]]:
    """(选择器, 声明体)。按顶层花括号配对切，字符串里的括号不算。"""
    text = re.sub(r"/\*.*?\*/", "", text, flags=re.S)
    out: list[tuple[str, str]] = []
    buf = ""
    i = 0
    while i < len(text):
        ch = text[i]
        if ch == "{":
            depth = 1
            j = i + 1
            while j < len(text):
                if text[j] == "{":
                    depth += 1
                elif text[j] == "}":
                    depth -= 1
                    if depth == 0:
                        break
                j += 1
            out.append((" ".join(buf.split()), text[i + 1 : j]))
            buf = ""
            i = j + 1
            continue
        if ch in "};":
            buf = ""
            i += 1
            continue
        buf += ch
        i += 1
    return [(sel, body) for sel, body in out if sel]


def declarations(body: str) -> list[str]:
    return [d.strip() for d in body.split(";") if d.strip()]


def split() -> int:
    dest = paths.OFFICIAL_CSS
    dest.mkdir(parents=True, exist_ok=True)
    written = 0
    for src in bundle.css_files():
        text = bundle.read_text(src)
        if len(text.encode("utf-8", "ignore")) > MAX_BYTES:
            print(f"{src.name}：{len(text) // 1024} KB，属于全局样式，跳过")
            continue
        lines = [f"{sel} {{ {'; '.join(declarations(body))} }}" for sel, body in rules(text)]
        target = dest / src.name.replace(".css", ".txt")
        target.write_text("\n".join(lines) + "\n", encoding="utf-8")
        written += 1
        print(f"{src.name} → {target.name}（{len(lines)} 条规则）")
    print(f"共 {written} 张样式表拆到 {dest}")
    return 0


def _locate(name: str) -> Path:
    """给裸文件名就去官方产物目录找，给路径就按路径用。"""
    candidate = Path(name)
    if candidate.exists():
        return candidate
    return paths.require(paths.OFFICIAL_CSS / name if (paths.OFFICIAL_CSS / name).exists()
                         else paths.OFFICIAL_RENDERER / name, "样式表")


def show(source: str, selectors: list[str]) -> int:
    path = _locate(source)
    text = bundle.read_latin1(path)
    parsed = rules(text)
    missing = 0
    for wanted in selectors:
        hits = [body for sel, body in parsed
                if wanted in [part.strip() for part in sel.split(",")]]
        if not hits:
            print(f"/* 没有这条规则 */ {wanted}")
            missing += 1
            continue
        for body in hits:
            print(wanted + " {")
            for decl in declarations(body):
                print("  " + decl + ";")
            print("}")
    return 1 if missing == len(selectors) else 0
