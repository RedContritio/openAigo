"""Electron `app.asar` 解包。

这是整条逆向链的**第一步**：`_local/renderer` 里那堆 `index-*.js` / `*.css` 就是从
`C:\\Program Files\\AIGO\\resources\\app.asar` 里展开出来的，`aigo-re` 的其他命令全都吃它。

两条安全约束是这个格式的坑，写在这里而不是靠运气：

* 头部的长度字段必须校验 —— 截断的文件不能读到乱数据，更不能空转；
* 条目名直接来自归档，`../../x` 这种必须拦住，否则会写到输出目录外面。
"""
from __future__ import annotations

import json
import struct
from pathlib import Path

from .. import paths

HEADER_PROBE = 8
MAX_HEADER = 64 * 1024 * 1024
CHUNK = 1024 * 1024


class Asar:
    """一个已打开的 asar：头里是文件树，条目偏移相对 8 + header_size。"""

    def __init__(self, path: Path):
        self.path = Path(path)
        self._file = self.path.open("rb")
        head = self._file.read(HEADER_PROBE)
        if len(head) < HEADER_PROBE:
            raise SystemExit(f"{self.path.name}: 头部被截断（只有 {len(head)}/8 字节）")
        header_size = struct.unpack("<I", head[4:8])[0]
        if header_size < HEADER_PROBE or header_size > MAX_HEADER:
            raise SystemExit(f"{self.path.name}: 头部长度不合理（{header_size}）")

        buf = b""
        while len(buf) < header_size:
            chunk = self._file.read(header_size - len(buf))
            if not chunk:
                raise SystemExit(f"{self.path.name}: 头部在 {len(buf)}/{header_size} 处截断")
            buf += chunk

        json_size = struct.unpack("<I", buf[4:8])[0]
        if json_size == 0 or json_size + 8 > header_size:
            raise SystemExit(f"{self.path.name}: 头部 JSON 长度不合理（{json_size}）")
        self.tree = json.loads(buf[8 : 8 + json_size].decode("utf-8"))
        self.base = HEADER_PROBE + header_size
        self.size = self.path.stat().st_size

    def close(self) -> None:
        self._file.close()

    def __enter__(self) -> "Asar":
        return self

    def __exit__(self, *_exc) -> None:
        self.close()

    def entries(self, node: dict | None = None, prefix: str = ""):
        """(相对路径, 条目) 的全部叶子。"""
        for name, entry in (node if node is not None else self.tree.get("files", {})).items():
            here = f"{prefix}/{name}" if prefix else name
            if "files" in entry:
                yield from self.entries(entry["files"], here)
            else:
                yield here, entry

    def read(self, entry: dict, rel: str) -> bytes:
        size = int(entry.get("size", 0))
        offset = int(entry.get("offset", 0))
        if size < 0 or self.base + offset + size > self.size:
            raise SystemExit(f"{rel}: 条目越界（offset {offset}, size {size}）")
        self._file.seek(self.base + offset)
        out = b""
        while len(out) < size:
            chunk = self._file.read(min(CHUNK, size - len(out)))
            if not chunk:
                raise SystemExit(f"{rel}: 读到 {len(out)}/{size} 就没了")
            out += chunk
        return out


def _target(root: Path, rel: str) -> Path:
    """解析目标路径，并确认它仍在输出目录里（条目名可能带 `../`）。"""
    full = (root / rel).resolve()
    if not str(full).startswith(str(root.resolve()) + ("" if str(root.resolve()).endswith("\\") else "\\")) \
            and not str(full).startswith(str(root.resolve()) + "/"):
        raise SystemExit(f"条目想写到输出目录外面：{rel}")
    return full


def extract(asar_path: Path, out_dir: Path, unpacked_dir: Path | None = None) -> int:
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    count = 0
    with Asar(asar_path) as archive:
        for rel, entry in archive.entries():
            target = _target(out_dir, rel)
            target.parent.mkdir(parents=True, exist_ok=True)
            if entry.get("unpacked") and unpacked_dir is not None:
                source = Path(unpacked_dir) / rel
                if source.exists():
                    target.write_bytes(source.read_bytes())
                    count += 1
                else:
                    print(f"  跳过 unpacked 条目（外部文件不在）：{rel}")
                continue
            target.write_bytes(archive.read(entry, rel))
            count += 1
    print(f"解包 {count} 个文件 → {out_dir}")
    return count


def asar_cmd(source: str | None, out: str | None, unpacked: str | None) -> int:
    asar = Path(source) if source else paths.OFFICIAL_INSTALL / "resources" / "app.asar"
    if not Path(asar).exists():
        raise SystemExit(f"找不到 {asar}（装官方客户端，或用 --asar 指定）")
    # 归档里的路径是 `out/renderer/...`，所以默认解到 `_local/renderer`，
    # 解开后正好是 `_local/renderer/out/renderer/*`（= paths.OFFICIAL_RENDERER）。
    dest = Path(out) if out else paths.LOCAL / "renderer"
    extract(Path(asar), dest, Path(unpacked) if unpacked else None)
    return 0
