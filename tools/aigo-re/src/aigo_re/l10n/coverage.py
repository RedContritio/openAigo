"""覆盖率：源码里 / 屏幕上出现的文案，官方字典有没有对应条目。

两条口径分开看，因为它们的结论不一样：

* `literals` 扫源码里的中文字符串字面量 —— 那些是编辑器自己拼的文案，官方没 key 就该
  改成 `Lang.T(...)`；
* `uitree` 扫 `--dump-all` 产出的可视树里的 `text="…"` —— 那是真到过屏幕上的东西，
  里面混着数字、单位、主题名、设备号，这些本来就该"没有 key"。
"""
from __future__ import annotations

import re
from collections import defaultdict
from pathlib import Path

from .. import paths
from . import tables

SOURCE_DIRS = [paths.SRC / "Aigo.App"]
UITREE_DIRS = [paths.DATA / "uitree"]

CJK_LITERAL = re.compile(r'"([^"\r\n]*[\u4e00-\u9fff][^"\r\n]*)"')
UITREE_TEXT = re.compile(r'text="([^"]*)"')


def covered() -> set[str]:
    """官方任意语言下的任意非空字符串 —— 与 `Lang.T` 的判定一致。"""
    data = tables.load()
    values: set[str] = set()
    for locale in data:
        for value in data[locale].values():
            if value and value.strip():
                values.add(value)
                values.add(value.strip())
    return values


def _strip_comment(line: str) -> str:
    line = re.sub(r"//.*$", "", line)
    return re.sub(r"<!--.*?-->", "", line)


def literals(source_dirs: list[Path] | None = None) -> list[tuple[str, int, str]]:
    known = covered()
    rows: list[tuple[str, int, str]] = []
    for root in source_dirs or SOURCE_DIRS:
        for path in sorted(root.rglob("*")):
            if path.suffix not in (".cs", ".xaml"):
                continue
            rel = path.relative_to(paths.ROOT).as_posix()
            for number, line in enumerate(path.read_text(encoding="utf-8", errors="replace").splitlines(), 1):
                for hit in CJK_LITERAL.finditer(_strip_comment(line)):
                    text = hit.group(1)
                    if text not in known:
                        rows.append((rel, number, text))
    return rows


def uitree(roots: list[Path] | None = None) -> dict[str, set[str]]:
    known = covered()
    found: dict[str, set[str]] = defaultdict(set)
    for root in roots or UITREE_DIRS:
        if not root.exists():
            continue
        for path in sorted(root.rglob("*.txt")):
            for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
                hit = UITREE_TEXT.search(line)
                if not hit:
                    continue
                text = hit.group(1).strip()
                if not text or text in known:
                    continue
                found[text].add(path.parent.name + "/" + path.name)
    return found


def run(what: str = "both", write: bool = False) -> int:
    known = covered()
    code = 0

    if what in ("both", "literals"):
        rows = literals()
        print(f"源码里没有官方 key 的中文字面量：{len(rows)} 处")
        for rel, number, text in rows[:40]:
            print(f"  {rel}:{number}\t{text}")
        if len(rows) > 40:
            print(f"  …… 还有 {len(rows) - 40} 处（aigo-re lang coverage literals 看全量）")
        if write:
            out = paths.DATA / "uncovered.txt"
            out.write_text("\n".join(f"{rel}:{n}\t{t}" for rel, n, t in rows) + "\n", encoding="utf-8")
            print(f"写了 {out}")
        code = code or (1 if rows else 0)

    if what in ("both", "uitree"):
        found = uitree()
        print(f"屏幕上出现过、但官方没有对应 key 的文案：{len(found)} 条")
        for text, where in sorted(found.items(), key=lambda kv: -len(kv[1]))[:40]:
            print("  %s   [%s]" % (text, ", ".join(sorted(where)[:4])))
        code = code or (1 if found else 0)

    return code
