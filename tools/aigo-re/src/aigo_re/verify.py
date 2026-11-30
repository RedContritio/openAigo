"""不变量检查：文档里说"可复算"的每一句，这里都要有一条能跑的断言。

现在有三条：

* `dwrite` —— `DWrite.cs` 里 COM 接口方法的声明顺序必须是 `dwrite.h` 里 vtable 顺序的**前缀**。
  声明顺序错一个槽位，后面的方法全部派发到别人身上（当初就是 `GetGdiInterop` 进了
  `CreateTextLayout`，返回 E_INVALIDARG）；
* `lang`  —— 库里的 `strings.tsv` / `aliases.tsv` 必须等于从 `i18n.json` 重算出来的表；
* `icons` —— `src/Aigo.App/Assets` 里的图标必须与官方产物逐字节一致。
"""
from __future__ import annotations

import re
import sys
from pathlib import Path

from . import paths

HEADER = Path(r"C:\Program Files (x86)\Windows Kits\10\Include\10.0.26100.0\um\dwrite.h")
CSHARP = paths.SRC / "Aigo.Render" / "Text" / "DWrite.cs"

DECL = r'DWRITE_DECLARE_INTERFACE\("([0-9a-fA-F-]+)"\)\s*%s\s*:\s*public\s+(\w+)'
METHOD = r"STDMETHOD_?\(\s*(?:[^,)]+,\s*)?(\w+)\s*\)"


def _header_body(source: str, name: str):
    hit = re.search(DECL % re.escape(name), source)
    if not hit:
        return None
    end = source.index("\n};", hit.end())
    return hit.group(1), hit.group(2), re.findall(METHOD, source[hit.end() : end])


def _vtable(source: str, name: str) -> list[str]:
    """接口在 vtable 里的完整方法序：先父接口自己的，再它自己的。

    `dwrite.h` 里 `IDWriteFontFamily` 继承 `IDWriteFontList`，父接口那 3 个槽位在 vtable 里
    是排在前面的；C# 的 ComImport 接口不能真继承，只能把父接口的方法一起声明出来，
    所以要按"父 + 子"的顺序比。
    """
    body = _header_body(source, name)
    if body is None:
        return []
    _iid, parent, own = body
    if parent == "IUnknown":
        return own
    return _vtable(source, parent) + own


def _csharp_body(source: str, name: str) -> list[str]:
    hit = re.search(r"interface\s+%s\s*\{" % re.escape(name), source)
    if not hit:
        return []
    end = source.index("\n    }", hit.end())
    return re.findall(r"int\s+(\w+)\s*\(", source[hit.end() : end])


def check_dwrite(verbose: bool = False) -> int:
    if not HEADER.exists():
        print(f"没有 {HEADER}")
        return 1
    header = HEADER.read_text(encoding="utf-8", errors="replace")
    csharp = CSHARP.read_text(encoding="utf-8", errors="replace")

    names = re.findall(r"private interface (IDWrite\w+)", csharp)
    if not names:
        print("DWrite.cs 里没找到任何 COM 接口声明")
        return 1

    bad = 0
    for name in names:
        parsed = _header_body(header, name)
        if parsed is None:
            print(f"  {name}: dwrite.h 里没有这个接口")
            bad += 1
            continue
        iid, parent, _own = parsed
        full = _vtable(header, name)
        declared = _csharp_body(csharp, name)
        if declared == full[: len(declared)]:
            state = "一致"
            if len(declared) < len(full):
                state += f"（只声明了前 {len(declared)}/{len(full)} 个，够用就够用）"
            print(f"  {name} {iid}: {state}")
            if verbose:
                for slot, method in enumerate(declared, 1):
                    print(f"      {slot:2d}  {method}")
        else:
            bad += 1
            print(f"  {name}: 顺序/名字与 dwrite.h 不符（父接口 {parent}）")
            for slot, (want, have) in enumerate(zip(full, declared), 1):
                if want != have:
                    print(f"      第 {slot} 槽：dwrite.h = {want}，DWrite.cs = {have}")
            if len(declared) > len(full):
                print(f"      DWrite.cs 多声明了 {len(declared) - len(full)} 个方法")
    return 1 if bad else 0


def check_lang() -> int:
    from .l10n import gen

    return gen.run(check=True)


def check_icons() -> int:
    from .official import icons

    return icons.sync(check=True)


def check_svg() -> int:
    from .official import svg

    return svg.sync(check=True)


CHECKS = {"dwrite": check_dwrite, "lang": check_lang, "icons": check_icons, "svg": check_svg}


def run(names: list[str]) -> int:
    wanted = list(names) or list(CHECKS)
    unknown = [name for name in wanted if name not in CHECKS]
    if unknown:
        print(f"没有这个检查：{', '.join(unknown)}（可选：{', '.join(CHECKS)}）")
        return 2

    failed = []
    for name in wanted:
        print(f"== {name}")
        if CHECKS[name]() != 0:
            failed.append(name)
        print()
    if failed:
        print(f"没通过：{', '.join(failed)}")
        return 1
    print(f"全部通过：{', '.join(wanted)}")
    return 0
