"""AIC.FW 解析结果 vs 厂商工具：逐字段比对。

厂商那边是 `upgcmd.exe -i`（随官方客户端发布的 Upgrade_Tools）；我们这边是 `firmware.fit`。
两边对不上就说明我们的容器解析错了 —— 这条比"看着像"强得多。

原脚本比的是 `AigoLive.exe --fw-info` 的输出，那个可执行文件在重构里没了；现在直接比
Python 解析结果，不再依赖 C# 侧。
"""
from __future__ import annotations

import re
import subprocess
from pathlib import Path

from .. import paths
from . import fit

UPGCMD = paths.OFFICIAL_INSTALL / "resources" / "static" / "Upgrade_Tools" / "upgcmd.exe"

HEAD_FIELD = re.compile(r"^(platform|product|version|media type)\s*:\s*(.*)$")
NAME_FIELD = re.compile(r"^name\s*:\s*(.*)$")
COMP_FIELD = re.compile(r"^(offset|size|CRC|RAM|Attributes)\s*:\s*(.*)$")


def vendor(image: Path) -> tuple[dict[str, str], list[dict[str, str]]]:
    if not UPGCMD.exists():
        raise SystemExit(f"没有厂商工具：{UPGCMD}（装官方 AIGO 客户端才有）")
    done = subprocess.run([str(UPGCMD), "-i", str(image)],
                          capture_output=True, text=True, errors="replace")
    head: dict[str, str] = {}
    comps: list[dict[str, str]] = []
    current: dict[str, str] | None = None
    for raw in done.stdout.splitlines():
        line = raw.strip()
        hit = HEAD_FIELD.match(line)
        if hit:
            head[hit.group(1)] = hit.group(2).strip()
            continue
        hit = NAME_FIELD.match(line)
        if hit:
            current = {"name": hit.group(1).strip()}
            comps.append(current)
            continue
        hit = COMP_FIELD.match(line)
        if hit and current is not None:
            current[hit.group(1)] = hit.group(2).strip()
    return head, comps


def run(images: list[str]) -> int:
    targets = [Path(a) for a in images]
    if not targets:
        images = sorted(p for p in paths.LOCAL.glob("*.img"))
        if not images:
            print("用法：aigo-re fw compare <镜像.img>…（_local 下也没有 *.img）")
            return 2
        targets = images

    bad_total = 0
    for image in targets:
        raw, ours = fit.load(image)
        if not ours.platform:
            print(f"{image.name}: 不是 AIC.FW 容器，跳过")
            continue
        head, comps = vendor(image)

        head_bad = [
            (field, head.get(field, ""), value)
            for field, value in (("platform", ours.platform), ("product", ours.product),
                                 ("version", ours.version), ("media type", ours.media_type))
            if head.get(field, "") != value
        ]
        print(f"{image.name}: 头 {('一致' if not head_bad else '不一致')}"
              f"（{ours.product} {ours.version}），组件 厂商 {len(comps)} / 我们 {len(ours.components)}")
        for field, theirs, mine in head_bad:
            print(f"  {field}: 厂商 {theirs!r} / 我们 {mine!r}")

        bad = 0
        for theirs, mine in zip(comps, ours.components):
            same = (theirs.get("name") == mine["name"]
                    and int(theirs.get("offset", "0"), 16) == mine["offset"]
                    and int(theirs.get("size", "0"), 16) == mine["size"]
                    and int(theirs.get("CRC", "0"), 16) == mine["crc32"])
            if not same:
                bad += 1
                print(f"  组件不一致：厂商 {theirs} / 我们 {mine}")
        print(f"  组件不一致 {bad} 个")
        bad_total += bad + len(head_bad)

    return 0 if bad_total == 0 else 1
