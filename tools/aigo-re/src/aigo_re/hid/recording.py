"""录包格式与两类解包：控制帧、数据块。

数据块头 25 字节（在 1025 字节报告里）：

    00 5C 03 FD | seq u16LE | total u16LE | idx u8 | b9 | 00×15 | 数据（≤1000）

`idx` 只有一个字节，所以超过 256 块的传输会分 chunk 发：每个 chunk 把 `idx` 归零重排，
它的 `total` 字段是"从这个 chunk 起到传输结束还剩多少块"。最后那个 chunk 的 total 就是总块数。
"""
from __future__ import annotations

import struct
from dataclasses import dataclass, field
from pathlib import Path

CONTROL = 0x5A
BLOCK = 0x5C
BLOCK_HEADER = 25


@dataclass
class Transfer:
    """一次传输（按 seq 归并的一串数据块）。"""

    seq: int
    start_ms: int
    parts: list[bytes] = field(default_factory=list)
    blocks: int = 0
    chunks: int = 0
    last_total: int = 0
    last_flag: int = 0

    @property
    def payload(self) -> bytes:
        return b"".join(self.parts)

    @property
    def complete(self) -> bool:
        """"块数 == total" 才算完整；分 chunk 时以最后一个 chunk 的 total 为准。"""
        return self.blocks >= self.last_total > 0


def records(path: Path) -> list[tuple[int, bytes]]:
    """把录包读成 [(相对毫秒, 报告字节)]。"""
    data = Path(path).read_bytes()
    out: list[tuple[int, bytes]] = []
    at = 0
    while at + 8 <= len(data):
        stamp, length = struct.unpack("<II", data[at : at + 8])
        at += 8
        if length == 0 or at + length > len(data):
            break
        out.append((stamp, data[at : at + length]))
        at += length
    return out


def is_block(report: bytes) -> bool:
    return len(report) > BLOCK_HEADER and report[1] == BLOCK


def is_control(report: bytes) -> bool:
    return len(report) > 5 and report[1] == CONTROL


def block_fields(report: bytes) -> tuple[int, int, int]:
    """(seq, total, idx)。"""
    seq = struct.unpack("<H", report[4:6])[0]
    total = struct.unpack("<H", report[6:8])[0]
    return seq, total, report[8]


def control_text(report: bytes) -> tuple[str, str]:
    """(命令词, 整段文本)。命令词取方法行里的第二段，即 `POST conn 1` 的 `conn`。"""
    if not is_control(report):
        return "", ""
    if report[2] == 0x00:
        length = report[3]
        text = report[4 : 4 + length - 5].decode("utf-8", "ignore")
    else:
        # 0x03 一类的长帧：整条报告都是文本。
        text = report[4:].decode("utf-8", "ignore").rstrip("\x00")
    head = text.split("\r\n")[0].split(" ")
    return (head[1] if len(head) > 1 else ""), text


def body_of(text: str) -> str:
    return text.split("\r\n\r\n", 1)[1] if "\r\n\r\n" in text else ""


def transfers(path: Path) -> list[Transfer]:
    """按 seq 归并数据块，得到这次录包里的全部传输。"""
    out: list[Transfer] = []
    current: Transfer | None = None
    for stamp, report in records(path):
        if not is_block(report):
            continue
        seq, total, idx = block_fields(report)
        if current is None or seq != current.seq:
            if current is not None:
                out.append(current)
            current = Transfer(seq=seq, start_ms=stamp)
        current.parts.append(report[BLOCK_HEADER:])
        current.blocks += 1
        current.last_total = total
        current.last_flag = report[3]
        if idx == 0:
            current.chunks += 1
    if current is not None:
        out.append(current)
    return out


def frames_by_seq(path: Path) -> list[tuple[int, int, bytes]]:
    """只收"块号齐全"的帧，返回 [(seq, total, 字节)]，按首块时间排序。

    这是最严格的口径：缺一块就整帧丢掉 —— 当初就是靠它确认"每帧 15569 个满块 + 一个短块"。
    """
    groups: dict[tuple[int, int], dict[int, tuple[int, bytes]]] = {}
    for stamp, report in records(path):
        if not is_block(report) or report[2] != 0x03:
            continue
        seq, total, idx = block_fields(report)
        groups.setdefault((seq, total), {})[idx] = (stamp, report[BLOCK_HEADER:])

    out: list[tuple[int, int, int, bytes]] = []
    for (seq, total), parts in groups.items():
        if len(parts) != total:
            continue
        started = min(part[0] for part in parts.values())
        blob = b"".join(parts[idx][1] for idx in range(total))
        out.append((started, seq, total, blob))
    out.sort()
    return [(seq, total, blob) for _started, seq, total, blob in out]


def kind_of(payload: bytes) -> str:
    if payload[:4] == b"\x89PNG":
        return "png"
    if payload[:2] == b"\xff\xd8":
        return "jpg"
    if payload[4:8] == b"ftyp":
        return "mp4"
    return "bin"
