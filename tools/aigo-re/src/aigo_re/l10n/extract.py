"""从官方 renderer bundle 里抽出 `messages` 对象 → `data/i18n.json`。

这一步必须留在 Node 里：官方那份字典是 JS 对象字面量，里面既有展开运算符拼进来的
子表，也有"先建空对象、再用 `TABLE[e + ':'] = \\`Drive ${e}\\`` 循环填满"的写法。
用 Python 重新实现等于写半个 JS 解释器；直接让 V8 求值最省事也最准。

bundle 是哪个文件**不看文件名**（官方 chunk 名带内容哈希，Windows 上大小写还会一起匹配），
messages 对象在哪儿也**不看压缩后的变量名** —— 先按 `Ti={` 快路径认，认不到就按语言键
`zh-cn`/`zh-tw`/`ko`/`en` 回溯出那个对象字面量。官方改版只会让快路径失效，不会让识别失效。
"""
from __future__ import annotations

import json
import shutil
import subprocess
from pathlib import Path

from .. import paths

HERE = Path(__file__).resolve().parent
SCRIPT = HERE / "node" / "extract_i18n.js"
DEFAULT_OUT = paths.DATA / "i18n.json"
LOCALE_KEYS = ("zh-cn", "zh-tw", "ko", "en")


def bundle() -> Path:
    """含 i18n 字典的那个 chunk：按语言键找，不按文件名猜。"""
    for path in sorted(paths.OFFICIAL_RENDERER.glob("index*.js")):
        text = path.read_text(encoding="utf-8", errors="replace")
        if all(key in text for key in LOCALE_KEYS):
            return path
    raise SystemExit(
        f"{paths.OFFICIAL_RENDERER} 里没有同时含 {LOCALE_KEYS} 的 chunk —— "
        "官方改版了，或者 _local/renderer 没解开（见 aigo-re doctor）。"
    )


def run(out: Path | None = None, source: Path | None = None) -> Path:
    node = shutil.which("node")
    if node is None:
        raise SystemExit("需要 node 来求值官方 bundle 里的 JS 对象字面量：装 Node 后重试。")
    out = Path(out or DEFAULT_OUT)
    source = Path(source or bundle())
    out.parent.mkdir(parents=True, exist_ok=True)
    done = subprocess.run(
        [node, str(SCRIPT), str(source), str(out)],
        capture_output=True, text=True, encoding="utf-8", errors="replace",
    )
    if done.stdout:
        print(done.stdout.rstrip())
    if done.returncode != 0:
        raise SystemExit(f"抽取失败（退出码 {done.returncode}）：\n{done.stderr}")

    # V8 给出的键序取决于对象插入顺序，换一次 bundle 排列就可能变；重排一次让文件字节稳定，
    # 这样"重抽一遍是不是同一个文件"才是可比的。
    data = json.loads(out.read_text(encoding="utf-8"))
    out.write_text(
        json.dumps(data, ensure_ascii=False, indent=1, sort_keys=True) + "\n",
        encoding="utf-8", newline="\n",
    )
    print("写好了 %s：%s" % (out, "、".join("%s %d 条" % (k, len(v)) for k, v in sorted(data.items()))))
    return out
