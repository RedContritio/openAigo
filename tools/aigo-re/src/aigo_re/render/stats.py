"""两张图的数值对比：亮度、逐像素差、差异包围盒。

以前这是手写的双层循环（1920×462 就是 88 万次 Python 迭代，几秒钟）；现在全交给 Pillow：
`ImageChops.difference` 出差值图，`ImageStat` 出均值，`getbbox` 出包围盒。没有新增依赖，
代码从三十多行降到十几行，还快两个数量级。
"""
from __future__ import annotations

from pathlib import Path

from PIL import Image, ImageChops, ImageStat

from .. import paths

SEARCH = ("frames_theme", "refrender")          # _local 下按名字找图的目录顺序


def _open(path: Path) -> Image.Image:
    return Image.open(path).convert("RGBA")


def _resolve(name: str) -> Path:
    candidate = Path(name)
    if candidate.exists():
        return candidate
    for part in SEARCH:
        hit = paths.LOCAL / part / name
        if hit.exists():
            return hit
    hit = paths.LOCAL / name
    if hit.exists():
        return hit
    raise SystemExit(f"找不到图：{name}")


def compare(left: Path, right: Path) -> dict:
    """同尺寸比较；尺寸不同时按左上角对齐，多出来的部分算作差异。"""
    a, b = _open(left), _open(right)
    width, height = max(a.width, b.width), max(a.height, b.height)
    if (a.width, a.height) != (width, height):
        padded = Image.new("RGBA", (width, height), (0, 0, 0, 0))
        padded.paste(a, (0, 0))
        a = padded
    if (b.width, b.height) != (width, height):
        padded = Image.new("RGBA", (width, height), (0, 0, 0, 0))
        padded.paste(b, (0, 0))
        b = padded

    diff = ImageChops.difference(a, b)
    box = diff.getbbox()
    mean = ImageStat.Stat(diff).mean
    peak = max(channel[1] for channel in diff.getextrema())

    return {
        "size": (width, height),
        "bbox": box,
        "mean_abs": sum(mean) / len(mean),
        "peak": peak,
        "brightness": (ImageStat.Stat(a).mean[0], ImageStat.Stat(b).mean[0]),
        "identical": box is None,
    }


def stats_cmd(left_name: str, right_name: str) -> int:
    left, right = _resolve(left_name), _resolve(right_name)
    stat = compare(left, right)
    print(f"{left.name}  vs  {right.name}")
    print(f"  尺寸        {stat['size'][0]}×{stat['size'][1]}")
    print(f"  平均亮度    A={stat['brightness'][0]:.2f}  B={stat['brightness'][1]:.2f}（0..255）")
    if stat["identical"]:
        print("  两张图逐像素完全相同")
        return 0
    x0, y0, x1, y1 = stat["bbox"]
    print(f"  差异包围盒  x {x0}..{x1}, y {y0}..{y1}（{x1 - x0}×{y1 - y0}）")
    print(f"  平均差值    {stat['mean_abs']:.2f} / 255")
    print(f"  最大差值    {stat['peak']} / 255")
    return 0


def info_cmd(image_name: str) -> int:
    path = _resolve(image_name)
    image = _open(path)
    print(f"{path.name}：{image.width}×{image.height} {path.stat().st_size} 字节")
    return 0
