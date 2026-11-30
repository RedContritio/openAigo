"""状态概览页的背景线稿：官方内联 SVG → `SystemInfoBackdrop.xaml`。

背景是作用域 `data-v-*` 里一段静态标记，含 14 个内联 `<svg>`，每个带自己的定位类
（`svg_lt1`…`svg17`）。**位置不写死在代码里**：从 `aigo-re css split` 产出的官方样式表
（`_local/official_css/`）里按类名读 `left`/`right`/`top`，官方改了版式，重新生成就跟着变；
样式表不在时才退回内置的那份快照。

产出是同尺寸的 `Canvas`：每个 svg 一个子 `Canvas` 摆在 CSS 位置上，形状用原始几何与渐变；
`<mask>` 变成 `Canvas.OpacityMask` 的 `DrawingBrush`。

`sync(--check)` 断言库里的 XAML 就是现在重算出来的那份。标记里出现样式表没有的定位类
属于**硬错误**（位置不知道，画出来一定是错的），不会静默按 0,0 摆上去。
"""
from __future__ import annotations

import re
import xml.etree.ElementTree as ET
from pathlib import Path

from .. import paths

SRC = paths.OFFICIAL_UI / "system-info.js.txt"
DEST = paths.SRC / "Aigo.App" / "Views" / "SystemInfoBackdrop.xaml"
PAGE_W = 1023.0
SVG_NS = "{http://www.w3.org/2000/svg}"

# 内置快照：样式表不可用时的兜底。左/上取自 Index-426d0dc4.css；`right` 记成负的 left 标记。
FALLBACK_POSITIONS = {
    "svg_lt1": ("left", 9, 11),
    "svg_lt2": ("left", 32, 72),
    "svg_lt3": ("left", 76.01, 150.52),
    "svg_lt4": ("left", 56, 135),
    "svg_lt5": ("left", 167, 298),
    "svg_lt6": ("left", 49, 275),
    "svg7": ("right", 37, 72),
    "svg8": ("right", 14, 11),
    "svg9": ("right", 61.06, 135),
    "svg10": ("right", 81.07, 150.52),
    "svg11": ("right", 163, 298),
    "svg12": ("left", 402.42, 275),
    "svg13": ("right", 54, 275),
    "svg14": ("left", 450.73, 410.58),
    "svg15": ("right", 93.06, 158),
    "svg16": ("left", 88, 158),
    "svg17": ("left", 433.25, 137.71),
}

NUMBER = re.compile(r"[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?")
RULE = re.compile(r"^\.([A-Za-z_][\w\-]*)\[data-v-[0-9a-f]{8}\]\s*\{\s*([^}]*)\}")

HEADER = """<?xml version="1.0" encoding="utf-8"?>
<!--
  状态概览页的背景线稿，由 tools/aigo-re 的 `aigo-re svg sync` 从官方内联 SVG 生成。
  坐标来自 _local/official_css/ 里 .svg_lt* / .svg* 规则的 left/right/top，
  画布就是官方 .sys_info 的 1023×589 上部区域。
-->
<Canvas x:Class="Aigo.App.SystemInfoBackdrop"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="1023" Height="589" ClipToBounds="True">
"""


def num(value) -> float:
    return 0.0 if value is None else float(value)


def fmt(value: float) -> str:
    text = f"{value:.4f}".rstrip("0").rstrip(".")
    return text if text not in ("", "-0") else "0"


def _px(declarations: str, name: str) -> float | None:
    hit = re.search(rf"(?:^|;)\s*{name}\s*:\s*(-?[\d.]+)px", declarations)
    return float(hit.group(1)) if hit else None


def positions() -> tuple[dict[str, tuple[str, float, float]], str]:
    """定位表 + 来源说明：优先从官方样式表读，读不到才用内置快照。"""
    for path in sorted(paths.OFFICIAL_CSS.glob("*.txt")):
        table: dict[str, tuple[str, float, float]] = {}
        for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
            hit = RULE.match(line.strip())
            if not hit:
                continue
            cls, body = hit.group(1), hit.group(2)
            top = _px(body, "top")
            left = _px(body, "left")
            right = _px(body, "right")
            if top is None:
                continue
            if left is not None:
                table[cls] = ("left", left, top)
            elif right is not None:
                table[cls] = ("right", right, top)
        if any(cls.startswith("svg") for cls in table):
            return table, f"{path.name}（{len(table)} 条定位规则）"
    return dict(FALLBACK_POSITIONS), "内置快照（没找到 _local/official_css/*.txt，先跑 aigo-re css split）"


def clean_path(d: str) -> str:
    """把 SVG 路径数据重新吐成带空格分隔的形式。

    SVG 允许 `3.0517` 紧跟 `.0001`（小数点本身就能开一个新数）；WPF 的几何解析是贪婪的，
    会把两个数连起来读，所以每个命令和数字之间都补空格。
    """
    out: list[str] = []
    i = 0
    while i < len(d):
        ch = d[i]
        if ch.isalpha():
            out.append(" " + ch + " ")
            i += 1
            continue
        hit = NUMBER.match(d, i)
        if hit and hit.group(0) not in ("", "+", "-"):
            out.append(" " + hit.group(0) + " ")
            i = hit.end()
            continue
        i += 1
    return " ".join("".join(out).split())


def _stops(node) -> list[tuple[float, str, str]]:
    return [(num(stop.get("offset", "0")), stop.get("stop-color", "#000"),
             stop.get("stop-opacity", "1")) for stop in node]


def gradients(root) -> dict:
    table = {}
    for tag in ("linearGradient", "radialGradient"):
        for node in root.iter(SVG_NS + tag):
            table[node.get("id")] = (tag, node, _stops(node))
    return table


def _color(color: str, opacity: str) -> str:
    alpha = int(round(float(opacity) * 255))
    rgb = color.lstrip("#")
    if len(rgb) == 3:
        rgb = "".join(c * 2 for c in rgb)
    return f"#{alpha:02X}{rgb.upper()}"


def brush_xaml(entry, indent: int) -> str:
    tag, node, stops = entry
    pad = " " * indent
    if tag == "linearGradient":
        out = [f'{pad}<LinearGradientBrush MappingMode="Absolute" '
               f'StartPoint="{fmt(num(node.get("x1")))},{fmt(num(node.get("y1")))}" '
               f'EndPoint="{fmt(num(node.get("x2")))},{fmt(num(node.get("y2")))}">']
        for offset, color, opacity in stops:
            out.append(f'{pad}  <GradientStop Offset="{fmt(offset)}" Color="{_color(color, opacity)}"/>')
        out.append(f"{pad}</LinearGradientBrush>")
        return "\n".join(out)

    cx, cy, r = num(node.get("cx")), num(node.get("cy")), num(node.get("r", "1"))
    fx, fy = num(node.get("fx", cx)), num(node.get("fy", cy))
    out = [f'{pad}<RadialGradientBrush MappingMode="Absolute" Center="{fmt(cx)},{fmt(cy)}" '
           f'GradientOrigin="{fmt(fx)},{fmt(fy)}" RadiusX="{fmt(r)}" RadiusY="{fmt(r)}">']
    for offset, color, opacity in stops:
        out.append(f'{pad}  <GradientStop Offset="{fmt(offset)}" Color="{_color(color, opacity)}"/>')
    out.append(f"{pad}</RadialGradientBrush>")
    return "\n".join(out)


def fill_attr(node, grads) -> str:
    fill = node.get("fill", "")
    hit = re.match(r"url\(#(.+)\)", fill)
    if hit and hit.group(1) in grads:
        return "\n" + brush_xaml(grads[hit.group(1)], 0)
    if fill and fill != "none":
        return fill
    return "#00000000"


def emit_shape(node, grads, indent: int, tag: str):
    pad = " " * indent
    fill, stroke = node.get("fill", ""), node.get("stroke", "")
    grad = re.match(r"url\(#(.+)\)", fill)
    stroke_grad = re.match(r"url\(#(.+)\)", stroke)
    width = num(node.get("stroke-width", "1"))

    if tag == "path":
        data = clean_path(node.get("d", ""))
        if not data:
            return None
        attrs = f'Data="{data}"'
        children = []
        if grad and grad.group(1) in grads:
            children.append(f"{pad}  <Path.Fill>\n"
                            f"{brush_xaml(grads[grad.group(1)], indent + 4)}\n{pad}  </Path.Fill>")
        elif fill and fill != "none":
            attrs += f' Fill="{fill}"'
        if stroke_grad and stroke_grad.group(1) in grads:
            children.append(f"{pad}  <Path.Stroke>\n"
                            f"{brush_xaml(grads[stroke_grad.group(1)], indent + 4)}\n{pad}  </Path.Stroke>")
        elif stroke and stroke != "none":
            attrs += f' Stroke="{stroke}" StrokeThickness="{fmt(width)}"'
        if not children:
            if "Fill=" not in attrs and "Stroke=" not in attrs:
                return None
            return f"{pad}<Path {attrs}/>"
        return f"{pad}<Path {attrs}>\n" + "\n".join(children) + f"\n{pad}</Path>"

    if tag == "circle":
        cx, cy, r = num(node.get("cx")), num(node.get("cy")), num(node.get("r"))
        box = (f'Canvas.Left="{fmt(cx - r)}" Canvas.Top="{fmt(cy - r)}" '
               f'Width="{fmt(2 * r)}" Height="{fmt(2 * r)}"')
        if grad and grad.group(1) in grads:
            return (f"{pad}<Ellipse {box}>\n{pad}  <Ellipse.Fill>\n"
                    f"{brush_xaml(grads[grad.group(1)], indent + 4)}\n{pad}  </Ellipse.Fill>\n{pad}</Ellipse>")
        return f'{pad}<Ellipse {box} Fill="{fill_attr(node, grads)}"/>'
    return None


def convert(block: str, table: dict, indent: int) -> tuple[str, str]:
    """一个 `<svg>` → 一个定位到 CSS 坐标的 `Canvas`。"""
    root = ET.fromstring(block)
    cls = root.get("class", "")
    width, height = num(root.get("width")), num(root.get("height"))
    grads = gradients(root)

    if not cls and abs(width - 196) < 0.5 and abs(height - 196) < 0.5:
        # 唯一没有 class 的那段 196×196 圆就是 .mid-circle2
        cls = "mid-circle2"
        if cls not in table:
            table = dict(table)
            table[cls] = ("left", 411, 116)
    if not cls:
        return "", ""
    if cls not in table:
        raise SystemExit(
            f"标记里有 class={cls!r} 的 <svg>，但样式表里没有它的定位规则 —— "
            "位置不知道就画不对，停在这里。先跑 aigo-re css split 再重生成。"
        )
    where, anchor, top = table[cls]
    left = anchor if where == "left" else PAGE_W - anchor - width

    pad = " " * indent
    out = [f'{pad}<Canvas Width="{fmt(width)}" Height="{fmt(height)}" '
           f'Canvas.Left="{fmt(left)}" Canvas.Top="{fmt(top)}" ClipToBounds="False">']

    masks = {mask.get("id"): list(mask) for mask in root.iter(SVG_NS + "mask")}

    for group in root.iter(SVG_NS + "g"):
        ref = re.match(r"url\(#(.+)\)", group.get("mask", ""))
        if not ref or ref.group(1) not in masks:
            continue
        out.append(f"{pad}  <Canvas>")
        shape = masks[ref.group(1)][0]
        data = clean_path(shape.get("d", ""))
        if data:
            out.append(f"{pad}    <Canvas.OpacityMask>")
            out.append(f"{pad}      <DrawingBrush>")
            out.append(f"{pad}        <DrawingBrush.Drawing>")
            out.append(f'{pad}          <GeometryDrawing Brush="White" Geometry="{data}"/>')
            out.append(f"{pad}        </DrawingBrush.Drawing>")
            out.append(f"{pad}      </DrawingBrush>")
            out.append(f"{pad}    </Canvas.OpacityMask>")
        for child in group:
            piece = emit_shape(child, grads, indent + 4, child.tag.split("}")[-1])
            if piece:
                out.append(piece)
        out.append(f"{pad}  </Canvas>")

    for child in root:
        tag = child.tag.split("}")[-1]
        if tag == "defs" or (tag == "g" and child.get("mask")):
            continue
        piece = emit_shape(child, grads, indent + 2, tag)
        if piece:
            out.append(piece)

    out.append(f"{pad}</Canvas>")
    return cls, "\n".join(out)


def render(source: Path | None = None) -> tuple[str, list[str], str]:
    """返回（XAML 全文, 生成的类, 定位来源说明）。"""
    src = Path(source or SRC)
    if not src.exists():
        raise SystemExit(
            f"没有 {src}：这是官方 system-info 那段的标记文本。\n"
            "先把它落到 _local/official_ui/system-info.js.txt（见 aigo-re doctor）。"
        )
    table, origin = positions()
    text = re.sub(r"\s+data-v-[0-9a-f]{8}", "", src.read_text(encoding="utf-8", errors="replace"))
    blocks = re.findall(r"<svg[^>]*>.*?</svg>", text, flags=re.S)

    body: list[str] = []
    seen: list[str] = []
    for block in blocks:
        cls, xaml = convert(block, table, 2)
        if not xaml:
            continue
        seen.append(cls)
        body.append(f"    <!-- {cls} -->")
        body.append(xaml)

    return HEADER + "\n".join(body) + "\n</Canvas>\n", seen, origin


def sync(check: bool = False) -> int:
    text, seen, origin = render()
    print(f"定位来源：{origin}")
    if check:
        if not DEST.exists():
            print(f"{DEST} 不存在")
            return 1
        have = DEST.read_text(encoding="utf-8")
        if have == text:
            print(f"{DEST.name} 与重算结果逐字节一致（{len(seen)} 段 SVG）。")
            return 0
        print(f"{DEST.name} 与重算结果不一致（重算 {len(text.splitlines())} 行 / 库里 {len(have.splitlines())} 行）")
        for index, (a, b) in enumerate(zip(text.splitlines(), have.splitlines()), 1):
            if a != b:
                print(f"  第 {index} 行起不同：")
                print("    重算: " + a[:140])
                print("    库里: " + b[:140])
                break
        return 1

    DEST.write_text(text, encoding="utf-8", newline="\n")
    print(f"写了 {DEST}（{len(text)} 字节，{len(seen)} 段 SVG）：" + ", ".join(seen))
    return 0
