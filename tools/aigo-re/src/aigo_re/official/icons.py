"""图标类素材：导航图标、外壳图、窗口按钮、对齐九宫格。

全部来自官方产物，但来源分散 —— 有的在 JS 里当 `new URL("data:image/png;base64,…")`，
有的在 CSS 里当 `background-image`，有的干脆是独立 PNG 文件。

**锚点尽量不写死**（这些是官方每次构建都会变的东西）：

* `data-v-XXXXXXXX` 作用域哈希：只匹配"任意 8 位十六进制"，不写具体值；
* 打包后的文件名带内容哈希（`logo-d9c71952.png`）：按**词干**去找（`logo-*.png`），
  找不到或找到多个都算问题；
* 导航图标的数量必须与已知菜单项数一致，否则报错而不是错位配对。

`sync(--check)` 会把上面这些"找不到/认不出"一并报出来并失败 —— 不能让官方改版变成
静默少写几个文件。
"""
from __future__ import annotations

import base64
import re
from dataclasses import dataclass, field
from pathlib import Path

from .. import paths
from . import bundle

ASSETS = paths.SRC / "Aigo.App" / "Assets"
PNG_SIG = b"\x89PNG\r\n\x1a\n"

# 官方导航菜单的顺序（spacer 是空位，没有图标）
NAV_ORDER = ["overview", "hardware", "device", "theme", "spacer", "setting"]
NAV_PATTERN = re.compile(r'icon:new URL\("data:image/png;base64,([A-Za-z0-9+/=]+)"')

# 对齐九宫格：.align.position01…09[data-v-…]{background-image:url(data:image/png;base64,…)}
ALIGN_PATTERN = re.compile(
    r"\.align\.position(0[1-9])\[data-v-[0-9a-f]{8}\]\{background-image:url\(data:image/png;base64,([A-Za-z0-9+/=]+)\)"
)

# 窗口按钮：.close / .min 作用域内联图；作用域哈希不写死
CHROME_PATTERN = re.compile(
    r"\.(close|min)\[data-v-[0-9a-f]{8}\]\{background-image:url\(data:image/png;base64,([A-Za-z0-9+/=]+)\)"
)

# 独立 PNG：按词干找，右侧是目标文件名
SHELL_STEMS = [
    ("logo", "logo.png"),
    ("p1", "device-preview.png"),
    ("bg_dashboard2", "bg-dashboard.png"),
]


@dataclass
class Collected:
    assets: dict[str, bytes] = field(default_factory=dict)
    problems: list[str] = field(default_factory=list)


def _trim_png(data: bytes, name: str) -> bytes:
    """打包器有时会在 PNG 签名前面留下字节，切掉。"""
    at = data.find(PNG_SIG)
    if at < 0:
        raise SystemExit(f"{name}: 不是 PNG（找不到签名）")
    return data[at:]


def _nav_icons(out: Collected) -> None:
    for chunk in bundle.renderer_chunks():
        found = NAV_PATTERN.findall(bundle.read_text(chunk))
        if not found:
            continue
        if len(found) != len(NAV_ORDER):
            raise SystemExit(
                f"{chunk.name}: 导航图标 {len(found)} 个，已知菜单项 {len(NAV_ORDER)} 个 —— "
                "官方菜单改了，按序号配对会错位，停在这里。"
            )
        for name, blob in zip(NAV_ORDER, found):
            if name == "spacer":
                continue
            out.assets[f"nav-{name}.png"] = base64.b64decode(blob)
        return
    out.problems.append("所有 renderer chunk 里都没有导航图标（`icon:new URL(\"data:image/png;base64,`）")


def _align_icons(out: Collected) -> None:
    for stylesheet in bundle.css_files():
        text = bundle.read_latin1(stylesheet)
        seen: dict[str, str] = {}
        for index, blob in ALIGN_PATTERN.findall(text):
            if index in seen and seen[index] != blob:
                raise SystemExit(f"{stylesheet.name}: position{index} 出现了两份不同的图")
            seen[index] = blob
        if not seen:
            continue
        if len(seen) != 9:
            raise SystemExit(f"{stylesheet.name}: 对齐图标 {len(seen)} 个，预期 9 个")
        for index, blob in sorted(seen.items()):
            out.assets[f"align-{index}.png"] = base64.b64decode(blob)
        return
    out.problems.append("所有官方样式表里都没有对齐九宫格（.align.position0N）")


def _chrome_icons(out: Collected) -> None:
    for stylesheet in bundle.css_files():
        text = bundle.read_latin1(stylesheet)
        for cls, blob in CHROME_PATTERN.findall(text):
            name = "chrome-close.png" if cls == "close" else "chrome-min.png"
            out.assets.setdefault(name, base64.b64decode(blob))
    for name in ("chrome-close.png", "chrome-min.png"):
        if name not in out.assets:
            out.problems.append(f"没找到窗口按钮图：{name}（.close/.min 的内联 background-image）")


def _shell_pngs(out: Collected) -> None:
    for stem, target in SHELL_STEMS:
        hits = sorted(paths.OFFICIAL_RENDERER.glob(f"{stem}-*.png"))
        if not hits:
            out.problems.append(f"官方产物里没有 {stem}-*.png（{target} 的来源）")
            continue
        if len(hits) > 1:
            out.problems.append(f"{stem}-*.png 有 {len(hits)} 个，无法确定用哪个：{hits[0].name} …")
            continue
        out.assets[target] = _trim_png(hits[0].read_bytes(), target)


def collect() -> Collected:
    """目标文件名 → 官方原始字节，外加"应该拿到但没拿到"的清单。"""
    out = Collected()
    _nav_icons(out)
    _chrome_icons(out)
    _align_icons(out)
    _shell_pngs(out)
    return out


def sync(check: bool = False) -> int:
    taken = collect()
    for problem in taken.problems:
        print("  问题：" + problem)

    if check:
        missing, differ = [], []
        for name, data in sorted(taken.assets.items()):
            target = ASSETS / name
            if not target.exists():
                missing.append(name)
            elif target.read_bytes() != data:
                differ.append(name)
        if not missing and not differ and not taken.problems:
            print(f"{len(taken.assets)} 个图标与官方产物逐字节一致。")
            return 0
        for name in missing:
            print(f"  缺 {name}")
        for name in differ:
            print(f"  与官方不一致 {name}")
        return 1

    ASSETS.mkdir(parents=True, exist_ok=True)
    for name, data in sorted(taken.assets.items()):
        (ASSETS / name).write_bytes(data)
        print(f"写了 {name}（{len(data)} 字节）")
    print(f"共 {len(taken.assets)} 个图标 → {ASSETS}")
    return 1 if taken.problems else 0
