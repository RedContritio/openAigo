"""i18n.json → `src/Aigo.App/Lang/strings.tsv` + `aliases.tsv`。

`--check` 是这套工具里最重要的一条不变量：它断言"库里的表 == 现在重算出来的表"。
手工改过表、或者官方 bundle 升级过而没重新生成，这里就会红。
"""
from __future__ import annotations

import sys
from pathlib import Path

from . import tables


def _diff(name: str, expected: str, actual: str) -> list[str]:
    want = expected.splitlines()
    have = actual.splitlines()
    if want == have:
        return []
    out = [f"{name}: 不一致（重算 {len(want)} 行 / 库里 {len(have)} 行）"]
    only_want = [line for line in want if line not in set(have)]
    only_have = [line for line in have if line not in set(want)]
    for line in only_want[:8]:
        out.append("  缺 " + line.replace("\t", " | ")[:120])
    if len(only_want) > 8:
        out.append(f"  …… 还有 {len(only_want) - 8} 行缺失")
    for line in only_have[:8]:
        out.append("  多 " + line.replace("\t", " | ")[:120])
    if len(only_have) > 8:
        out.append(f"  …… 还有 {len(only_have) - 8} 行多余")
    return out


def run(check: bool = False, source: Path | None = None) -> int:
    strings, aliases, stat = tables.render(tables.load(source))
    targets = [(tables.STRINGS_TSV, strings), (tables.ALIASES_TSV, aliases)]

    if check:
        bad = 0
        for path, expected in targets:
            if not path.exists():
                print(f"{path.name}: 不存在")
                bad += 1
                continue
            problems = _diff(path.name, expected, path.read_text(encoding="utf-8"))
            if problems:
                bad += 1
                print("\n".join(problems))
        if bad:
            print(f"\n{stat['keys']} 个键、{stat['aliases']} 条别名重算完成，但有 {bad} 张表与库里不一致；"
                  "确认要更新就跑 aigo-re lang gen。")
            return 1
        print(f"两张表都与重算结果一致：{stat['keys']} 个键 × {len(tables.LOCALES)} 语言、{stat['aliases']} 条别名。")
        return 0

    for path, text in targets:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8", newline="\n")
        print(f"写了 {path}（{len(text.splitlines())} 行）")
    if stat["collisions"]:
        print(f"别名撞车 {len(stat['collisions'])} 处（保留键序第一个）：")
        for value, first, second in stat["collisions"][:10]:
            shown = value.encode("ascii", "backslashreplace").decode("ascii")
            print(f"  {shown}  {first} vs {second}")
    return 0
