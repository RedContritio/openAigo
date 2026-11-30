"""从录包里还原画面帧、打印命令清单。

`frames` 是当年验证"官方每帧 15569 个满块 + 一个 25+n 的短块"的那条路：只认块号齐全的帧。
`timeline` 是按时间顺序的命令流水，遥测噪声可以过滤掉。
"""
from __future__ import annotations

from collections import Counter, defaultdict
from pathlib import Path

from .. import paths
from . import recording


def _resolve(name: str) -> Path:
    candidate = Path(name)
    if candidate.exists():
        return candidate
    for base in (paths.RECORDINGS, paths.LOCAL):
        hit = base / name
        if hit.exists():
            return hit
    raise SystemExit(f"找不到录包：{name}（可放在 _local\\ 下）")


def _resolve_dir(name: str) -> Path:
    candidate = Path(name)
    if candidate.is_dir():
        return candidate
    hit = paths.RECORDINGS / name
    return hit if hit.is_dir() else paths.require(candidate, "输出目录")


def frames(recording_name: str, out: str | None = None) -> int:
    source = _resolve(recording_name)
    out_dir = _resolve_dir(out) if out else None

    recs = recording.records(source)
    span = max((r[0] for r in recs), default=0) / 1000
    print(f"录包 {source.name}：{len(recs)} 条报告，{span:.1f} 秒")

    counts: Counter[str] = Counter()
    samples: dict[str, list[str]] = defaultdict(list)
    blocks = 0
    for _stamp, report in recs:
        if recording.is_block(report):
            blocks += 1
            continue
        word, text = recording.control_text(report)
        if not word:
            continue
        head = text.split("\r\n")[0].strip()
        key = head.split(" 1")[0]
        counts[key] += 1
        body = recording.body_of(text)
        if body and len(samples[key]) < 3:
            samples[key].append(body[:300])

    print("\n=== 命令 ===")
    for key, seen in counts.most_common():
        print(f"  {seen:6}  {key}")
    print(f"  {blocks:6}  <数据块>")

    if samples:
        print("\n=== 载荷样例 ===")
        for key in counts:
            if not samples.get(key):
                continue
            print(f"  【{key}】")
            for body in samples[key]:
                print(f"     {body}")

    frames = recording.frames_by_seq(source)
    print(f"\n完整帧 {len(frames)} 个")
    for seq, total, blob in frames[:8]:
        print(f"  seq={seq:5} 块={total:2} {len(blob):7}B {recording.kind_of(blob)}")

    if out_dir is not None:
        out_dir.mkdir(parents=True, exist_ok=True)
        for seq, _total, blob in frames:
            target = out_dir / f"seq{seq:05d}.{recording.kind_of(blob)}"
            target.write_bytes(blob)
        print(f"写出 {len(frames)} 帧 → {out_dir}")
    return 0


def timeline(recording_name: str, needle: str | None = None, skip_ops: int = 0) -> int:
    source = _resolve(recording_name)

    shown = 0
    for stamp, report in recording.records(source):
        word, text = recording.control_text(report)
        if not word:
            continue
        if needle and needle not in text:
            continue
        shown += 1
        if shown <= skip_ops:
            continue
        head = text.split("\r\n")[0].strip()
        body = recording.body_of(text).strip()
        line = f"{stamp / 1000:9.3f}s  {head}"
        if body:
            line += "  " + body[:200].replace("\r\n", " ")
        print(line)
    print(f"\n共 {shown} 条控制帧" + (f"（按 {needle!r} 过滤）" if needle else ""))
    return 0
