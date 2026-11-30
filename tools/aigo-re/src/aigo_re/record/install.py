"""录包补丁的安装与检查。

补丁本身是 JS（要打进官方客户端的 `node-hid`），文件在 `node/hid-recorder-patch.js`。
这里管的是"装到哪、装没装、怎么回滚"：

* `show`   —— 补丁路径、目标文件、注入位置、两个环境变量；
* `status` —— 目标文件里已经有补丁的标记行没有；
* `install` —— 先备份成 `nodehid.js.bak-<时间戳>`，再把补丁追加进去。

写的是官方安装目录（通常在 `C:\\Program Files` 下），所以 `install` 必须显式 `--yes`。
"""
from __future__ import annotations

import shutil
from datetime import datetime
from pathlib import Path

PATCH = Path(__file__).resolve().parent / "node" / "hid-recorder-patch.js"
MARKER = "aigo-re session recorder"
TARGET_REL = Path("node_modules") / "node-hid" / "nodehid.js"


def target(app_dir: Path) -> Path:
    return Path(app_dir) / TARGET_REL


def applied(app_dir: Path) -> bool:
    path = target(app_dir)
    if not path.exists():
        return False
    return MARKER in path.read_text(encoding="utf-8", errors="replace")


def show() -> int:
    print(f"补丁文件：{PATCH}")
    print(f"目标文件：<app_dir>/{TARGET_REL.as_posix()}")
    print("注入方式：把补丁整段追加到 nodehid.js 末尾（不是覆盖）")
    print("环境变量：AIGO_REC_DIR 录包目录（默认 %APPDATA% 外的一个 session 目录）、"
          "AIGO_REC_MAX 单方向条数上限")
    print()
    print("流程：aigo-re unpack asar --out <安装目录>/resources/app")
    print("      aigo-re patch install --app-dir <安装目录>/resources/app --yes")
    return 0


def status(app_dir: Path) -> int:
    path = target(app_dir)
    if not path.exists():
        print(f"没有这个文件：{path}（app.asar 解开了吗？）")
        return 1
    print(f"{path}：" + ("已装补丁" if applied(app_dir) else "未装补丁"))
    return 0


def install(app_dir: Path, yes: bool) -> int:
    path = target(app_dir)
    if not path.exists():
        print(f"没有这个文件：{path}")
        return 1
    if applied(app_dir):
        print(f"{path} 里已经有补丁，不重复追加。")
        return 0
    if not yes:
        print(f"将要修改：{path}（先备份成 .bak-<时间戳>，再追加 {PATCH.stat().st_size} 字节）")
        print("确认就加 --yes 重跑。")
        return 3

    backup = path.with_suffix(path.suffix + ".bak-" + datetime.now().strftime("%Y%m%d-%H%M%S"))
    shutil.copy2(path, backup)
    with path.open("a", encoding="utf-8", newline="\n") as handle:
        handle.write("\n" + PATCH.read_text(encoding="utf-8"))
    print(f"已追加补丁：{path}")
    print(f"备份：{backup}")
    return 0
