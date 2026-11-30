"""四语言表：键集合、缺失回退、别名映射。

`gen`（生成）和 `coverage`（覆盖率）都用这里的规则，否则两边说的"覆盖"不是一回事：

* 键集合取所有语言的并集 —— `theme.line` 只在渲染器的 `en` 对象里，vue-i18n 会回退到
  别的语言而不是把这个字符串弄丢；
* 缺的那一格复制该键第一个有值的语言；
* 别名 = 任意语言下的任意官方字符串 → 它的规范键，供旧调用点按原文反查。
"""
from __future__ import annotations

import json
from pathlib import Path

from .. import paths

LOCALES = ["zh-cn", "en", "zh-tw", "ko"]
DEFAULT_I18N = paths.DATA / "i18n.json"
STRINGS_TSV = paths.SRC / "Aigo.App" / "Lang" / "strings.tsv"
ALIASES_TSV = paths.SRC / "Aigo.App" / "Lang" / "aliases.tsv"


def load(path: Path | None = None) -> dict[str, dict[str, str]]:
    src = Path(path or DEFAULT_I18N)
    if not src.exists():
        raise SystemExit(f"没有 {src}：先跑 aigo-re lang extract。")
    return json.loads(src.read_text(encoding="utf-8"))


def matrix(data: dict[str, dict[str, str]]) -> tuple[list[str], dict[str, dict[str, str]]]:
    """补齐后的四语言矩阵：键有序，每格都有值。"""
    keys = sorted({k for locale in LOCALES for k in data[locale]})
    filled: dict[str, dict[str, str]] = {locale: {} for locale in LOCALES}
    for key in keys:
        available = [data[locale][key] for locale in LOCALES if key in data[locale]]
        for locale in LOCALES:
            filled[locale][key] = data[locale].get(key, available[0])
    return keys, filled


def rows(keys: list[str], filled: dict[str, dict[str, str]]) -> list[str]:
    out = []
    for key in keys:
        cells = [filled[locale][key] for locale in LOCALES]
        for cell in cells:
            if any(ord(ch) < 0x20 for ch in cell) or "\t" in cell:
                raise SystemExit(f"键 {key} 的文案里有控制字符，TSV 装不下")
        out.append("\t".join([key] + cells))
    return out


def aliases(keys: list[str], filled: dict[str, dict[str, str]]) -> list[str]:
    """原文 → 规范键。按键的字典序取第一个，保证输出确定；撞车只记账不覆盖。"""
    seen: dict[str, str] = {}
    collisions: list[tuple[str, str, str]] = []
    for key in keys:
        for locale in LOCALES:
            value = filled[locale][key]
            if not value.strip():
                continue
            if value in seen and seen[value] != key:
                collisions.append((value, seen[value], key))
                continue
            seen[value] = key
    return sorted(value + "\t" + key for value, key in seen.items()), collisions


def render(data: dict[str, dict[str, str]]) -> tuple[str, str, dict]:
    keys, filled = matrix(data)
    strings = "\n".join(rows(keys, filled)) + "\n"
    alias_rows, collisions = aliases(keys, filled)
    alias_text = "\n".join(alias_rows) + "\n"
    return strings, alias_text, {"keys": len(keys), "aliases": len(alias_rows), "collisions": collisions}
