"""传输核对：录包里 `transport` 声明了多少字节，实际重组的载荷是不是那么多。

顺带把"末块标志字节到底是什么"摆出来 —— 它是 `0xFD`（满块）/`0x2E`（末块）之外的东西，
当年试过 sum/xor/crc 都对不上，结论是"不是校验和，是块类型标志"。这段代码就是那个结论的
可执行版本。
"""
from __future__ import annotations

import functools
import re
from pathlib import Path

from .. import paths
from . import recording

FILE_SIZE = re.compile(r'"fileSize":(\d+)')
FILE_NAME = re.compile(r'"fileName":"([^"]+)"')


def declarations(path: Path) -> list[tuple[float, str, int]]:
    """录包里每一条 `POST transport` 声明：(秒, 文件名, 声明字节数)。"""
    out: list[tuple[float, str, int]] = []
    for stamp, report in recording.records(path):
        if not recording.is_control(report) or report[2] != 0x00:
            continue
        total = report[3]
        if total < 5 or total > len(report):
            continue
        text = report[4 : 4 + total - 5].decode("utf-8", "ignore")
        if not text.startswith("POST transport"):
            continue
        size, name = FILE_SIZE.search(text), FILE_NAME.search(text)
        if size and name:
            out.append((stamp / 1000, name.group(1), int(size.group(1))))
    return out


def _resolve(name: str) -> Path:
    candidate = Path(name)
    if candidate.exists():
        return candidate
    for base in (paths.RECORDINGS, paths.LOCAL):
        hit = base / name
        if hit.exists():
            return hit
    raise SystemExit(f"找不到录包：{name}")


def check(recording_name: str, verbose: bool = False) -> int:
    source = _resolve(recording_name)

    sent = recording.transfers(source)
    declared = declarations(source)
    print(f"{source.name}：重组出 {len(sent)} 次传输，录到 {len(declared)} 条 transport 声明")

    ok = bad = 0
    for transfer, (stamp, name, size) in zip(sent, declared):
        match = len(transfer.payload) == size
        ok += match
        bad += not match
        if not match or verbose:
            print(f"  {stamp:8.2f}s {name[:44]:44} 声明={size:9} 实得={len(transfer.payload):9} "
                  f"{'一致' if match else '不一致'}")
    if declared:
        print(f"字节数一致：{ok}/{ok + bad}")

    print("\n末块标志字节 vs 载荷的各种校验（结论：不是校验和）")
    for transfer, (stamp, _name, _size) in list(zip(sent, declared))[:8]:
        payload = transfer.payload
        xor = functools.reduce(lambda a, c: a ^ c, payload, 0)
        print(f"  {stamp:8.2f}s 标志=0x{transfer.last_flag:02x} "
              f"sum&0xff=0x{sum(payload) & 0xFF:02x} xor=0x{xor:02x} "
              f"sum16=0x{sum(payload) & 0xFFFF:04x} 载荷={len(payload)} 字节")
    return 0 if bad == 0 else 1
