"""AIC.FW 固件：容器头、FIT（DTB）结构树、以及在镜像里的落点。

原脚本把 FIT 偏移写死成 `0x00063600`、镜像写死成某一个 `.img`，换一块板子就得改代码。
这里改成**扫魔数**找 FIT（`0xd00dfeed`），并把容器头一起解出来 —— 厂商工具 `upgcmd -i`
打印的就是这些字段。
"""
from __future__ import annotations

import struct
from dataclasses import dataclass, field
from pathlib import Path

from .. import paths

FIT_MAGIC = 0xD00DFEED
CONTAINER_MAGIC = b"AIC.FW"

FDT_BEGIN_NODE, FDT_END_NODE, FDT_PROP, FDT_NOP, FDT_END = 1, 2, 3, 4, 9
INTERESTING = ("data-position", "data-offset", "data-size", "load", "entry", "description")


@dataclass
class Container:
    """AIC.FW 的头。偏移来自反读厂商工具的输出，见 docs/protocol.md 的固件一节。"""

    path: Path
    size: int
    platform: str = ""
    product: str = ""
    version: str = ""
    media_type: str = ""
    media_id: str = ""
    meta_offset: int = 0
    meta_size: int = 0
    data_offset: int = 0
    data_size: int = 0
    components: list[dict] = field(default_factory=list)


def _cstr(raw: bytes, offset: int, width: int) -> str:
    end = raw.find(b"\x00", offset, offset + width)
    if end < 0:
        end = offset + width
    return raw[offset:end].decode("utf-8", "replace")


def _u32(raw: bytes, offset: int) -> int:
    return struct.unpack_from("<I", raw, offset)[0]


def parse_container(raw: bytes, path: Path) -> Container:
    box = Container(path=path, size=len(raw))
    if not raw.startswith(CONTAINER_MAGIC):
        return box
    box.platform = _cstr(raw, 0x008, 64)
    box.product = _cstr(raw, 0x048, 64)
    box.version = _cstr(raw, 0x088, 64)
    box.media_type = _cstr(raw, 0x0C8, 64)
    box.media_id = _cstr(raw, 0x108, 64)
    box.meta_offset = _u32(raw, 0x14C)
    box.meta_size = _u32(raw, 0x150)
    box.data_offset = _u32(raw, 0x154)
    box.data_size = _u32(raw, 0x158)

    at = box.meta_offset
    end = min(box.meta_offset + box.meta_size, len(raw))
    while at + 0x200 <= end:
        if raw[at : at + 4] == b"META":
            box.components.append(
                {
                    "name": _cstr(raw, at + 0x08, 64),
                    "offset": _u32(raw, at + 0x88),
                    "size": _u32(raw, at + 0x8C),
                    "crc32": _u32(raw, at + 0x90),
                    "ram": _u32(raw, at + 0x94),
                    "attributes": _cstr(raw, at + 0x98, 32),
                }
            )
        at += 0x200
    return box


def find_fit(raw: bytes) -> int:
    """第一个 `0xd00dfeed` 的位置；没有就是 -1。"""
    magic = struct.pack(">I", FIT_MAGIC)
    return raw.find(magic)


def walk_fit(raw: bytes, fit: int) -> list[tuple[int, str, str]]:
    """走一遍 FDT 结构块，返回（深度, 节点路径, 一行描述）。"""
    totalsize = struct.unpack_from(">I", raw, fit + 4)[0]
    off_struct = struct.unpack_from(">I", raw, fit + 8)[0]
    off_strings = struct.unpack_from(">I", raw, fit + 12)[0]
    strings = fit + off_strings

    rows: list[tuple[int, str, str]] = []
    rows.append((0, "", f"FIT 头 magic=0x{FIT_MAGIC:08x} totalsize={totalsize} off_dt_struct={off_struct}"))

    p = fit + off_struct
    path: list[str] = []
    limit = fit + totalsize
    while p + 4 <= min(limit, len(raw)):
        token = struct.unpack_from(">I", raw, p)[0]
        p += 4
        if token == FDT_BEGIN_NODE:
            end = raw.index(b"\x00", p)
            name = raw[p:end].decode("latin-1")
            p = (end + 4) & ~3
            path.append(name)
            joined = "/".join(n for n in path if n)
            if name:
                rows.append((len(path), joined, "节点 " + joined))
        elif token == FDT_END_NODE:
            if path:
                path.pop()
        elif token == FDT_PROP:
            length = struct.unpack_from(">I", raw, p)[0]
            nameoff = struct.unpack_from(">I", raw, p + 4)[0]
            p += 8
            data = raw[p : p + length]
            p = (p + length + 3) & ~3
            end = raw.index(b"\x00", strings + nameoff)
            prop = raw[strings + nameoff : end].decode("latin-1")
            if prop in INTERESTING:
                if length and length % 4 == 0:
                    value = struct.unpack(">" + "I" * (length // 4), data[: length // 4 * 4])
                else:
                    value = data
                rows.append((len(path), "/".join(n for n in path if n), f"{prop} = {value}"))
        elif token == FDT_NOP:
            continue
        elif token == FDT_END:
            break
    return rows


def load(path: Path) -> tuple[bytes, Container]:
    raw = paths.require(Path(path), "固件镜像").read_bytes()
    return raw, parse_container(raw, Path(path))


def show(image: str) -> int:
    raw, box = load(Path(image))
    print(f"镜像 {box.path.name}：{box.size} 字节")
    if box.size and box.platform:
        print(f"  平台 {box.platform} / 产品 {box.product} / 版本 {box.version}"
              f" / 介质 {box.media_type} {box.media_id}")
        print(f"  meta @0x{box.meta_offset:X}（{box.meta_size} 字节）、载荷 @0x{box.data_offset:X}（{box.data_size} 字节）")
        for part in box.components:
            print("  组件 %-16s off 0x%08X size 0x%06X crc 0x%08X ram 0x%08X %s"
                  % (part["name"], part["offset"], part["size"], part["crc32"], part["ram"], part["attributes"]))
    else:
        print("  不是 AIC.FW 容器头（或头部为空），按裸镜像继续找 FIT")

    fit = find_fit(raw)
    if fit < 0:
        print("没有 FIT 魔数 0xd00dfeed —— 这个镜像里没有设备树。")
        return 1
    print(f"\nFIT @0x{fit:X}")
    for depth, _path, line in walk_fit(raw, fit):
        print("  " * depth + line)
    return 0
