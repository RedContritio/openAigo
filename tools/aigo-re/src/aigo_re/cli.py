"""`aigo-re` 的命令行：click 组织，参数解析不再手写。

之前每个命令自己扫 `sys.argv`（`"--check" in argv`、`argv.index("--out") + 1`），既啰嗦又容易
错位。现在参数声明在这里，命令实现只收类型化参数，`--help`/退出码/参数校验都由 click 给。
"""
from __future__ import annotations

import sys
from pathlib import Path

import click


@click.group(context_settings={"help_option_names": ["-h", "--help"]})
def cli() -> None:
    """AIGO 机箱屏逆向工具：官方产物抽取、文案表、固件、录包、渲染对拍。"""


# ---------------------------------------------------------------- 体检 / 校验

@cli.command()
def doctor() -> None:
    """哪些输入缺失、从哪儿拿。"""
    from .doctor import run

    sys.exit(run())


@cli.command()
@click.argument("names", nargs=-1)
def verify(names: tuple[str, ...]) -> None:
    """不变量检查（不带名字就跑全部）：dwrite / lang / icons / svg。"""
    from .verify import run

    sys.exit(run(list(names)))


# ---------------------------------------------------------------------- 文案

@cli.group()
def lang() -> None:
    """官方文案表流水线。"""


@lang.command("extract")
@click.argument("out", required=False, type=click.Path(dir_okay=False))
def lang_extract(out: str | None) -> None:
    """官方 bundle → data/i18n.json（需要 node）。"""
    from .l10n import extract

    extract.run(out=out)


@lang.command("gen")
@click.option("--check", is_flag=True, help="只比对库里的表，不写盘")
def lang_gen(check: bool) -> None:
    """i18n.json → strings.tsv + aliases.tsv。"""
    from .l10n import gen

    sys.exit(gen.run(check=check))


@lang.command("coverage")
@click.argument("what", type=click.Choice(["literals", "uitree", "both"]), default="both")
@click.option("--write", is_flag=True, help="把清单写到 data/uncovered.txt")
def lang_coverage(what: str, write: bool) -> None:
    """文案覆盖率：源码字面量 / 屏幕上出现过的文案。"""
    from .l10n import coverage

    sys.exit(coverage.run(what=what, write=write))


# ------------------------------------------------------------------ 官方产物

@cli.group()
def css() -> None:
    """官方样式表。"""


@css.command("split")
def css_split() -> None:
    """官方 CSS → _local/official_css/*.txt。"""
    from .official import css as css_mod

    sys.exit(css_mod.split())


@css.command("show")
@click.argument("source")
@click.argument("selectors", nargs=-1, required=True)
def css_show(source: str, selectors: tuple[str, ...]) -> None:
    """打印某个选择器的声明。"""
    from .official import css as css_mod

    sys.exit(css_mod.show(source, list(selectors)))


@cli.group()
def js() -> None:
    """官方 renderer chunk 里的 JS。"""


@js.command("component")
@click.argument("name")
@click.option("--span", type=int, default=1600, show_default=True)
@click.option("--back", type=int, default=40, show_default=True)
def js_component(name: str, span: int, back: int) -> None:
    """按 __name 切出组件源码。"""
    from .official import js as js_mod

    click.echo(js_mod.component(name, span=span, back=back))


@js.command("slice")
@click.argument("source")
@click.argument("start", type=int)
@click.argument("stop", type=int)
def js_slice(source: str, start: int, stop: int) -> None:
    """按偏移切一段。"""
    from .official import js as js_mod

    click.echo(js_mod.slice_file(source, start, stop))


@cli.group()
def icons() -> None:
    """图标类素材。"""


@icons.command("sync")
@click.option("--check", is_flag=True, help="只比对，不写盘")
def icons_sync(check: bool) -> None:
    """导航 / 外壳 / 窗口按钮 / 对齐图标 → src/Aigo.App/Assets。"""
    from .official import icons as icons_mod

    sys.exit(icons_mod.sync(check=check))


@cli.group()
def svg() -> None:
    """状态概览页的内联 SVG。"""


@svg.command("sync")
@click.option("--check", is_flag=True, help="只比对，不写盘")
def svg_sync(check: bool) -> None:
    """生成 SystemInfoBackdrop.xaml。"""
    from .official import svg as svg_mod

    sys.exit(svg_mod.sync(check=check))


# ---------------------------------------------------------------------- 固件

@cli.group()
def fw() -> None:
    """AIC.FW 固件。"""


@fw.command("fit")
@click.argument("image", type=click.Path(exists=True, dir_okay=False))
def fw_fit(image: str) -> None:
    """容器头 + 组件表 + FIT/DTB 树。"""
    from .firmware import fit

    sys.exit(fit.show(image))


@fw.command("compare")
@click.argument("images", nargs=-1, type=click.Path(dir_okay=False))
def fw_compare(images: tuple[str, ...]) -> None:
    """与厂商 upgcmd -i 逐字段比对（不给镜像就比对 _local 下全部 *.img）。"""
    from .firmware import compare

    sys.exit(compare.run(list(images)))


# ---------------------------------------------------------------------- 录包

@cli.group()
def hid() -> None:
    """HID 录包。"""


@hid.command("frames")
@click.argument("recording")
@click.option("--out", type=click.Path(file_okay=False), help="把完整帧写到这里")
def hid_frames(recording: str, out: str | None) -> None:
    """命令清单 + 完整画面帧。"""
    from .hid import frames as frames_mod

    sys.exit(frames_mod.frames(recording, out=out))


@hid.command("timeline")
@click.argument("recording")
@click.option("--grep", "needle", help="只打含这个词的控制帧")
@click.option("--skip-ops", type=int, default=0, show_default=True)
def hid_timeline(recording: str, needle: str | None, skip_ops: int) -> None:
    """按时间打印控制帧。"""
    from .hid import frames as frames_mod

    sys.exit(frames_mod.timeline(recording, needle=needle, skip_ops=skip_ops))


@hid.command("transfer")
@click.argument("recording")
@click.option("--verbose", is_flag=True, help="把一致的传输也打出来")
def hid_transfer(recording: str, verbose: bool) -> None:
    """声明字节数 vs 实际重组载荷。"""
    from .hid import transfer

    sys.exit(transfer.check(recording, verbose=verbose))


@cli.group()
def unpack() -> None:
    """把官方客户端拆开。"""


@unpack.command("asar")
@click.option("--asar", "source", type=click.Path(dir_okay=False), help="默认取官方安装目录里的 app.asar")
@click.option("--out", type=click.Path(file_okay=False), help="默认解到 _local/renderer/out/renderer")
@click.option("--unpacked", type=click.Path(file_okay=False), help="app.asar.unpacked 目录")
def unpack_asar(source: str | None, out: str | None, unpacked: str | None) -> None:
    """Electron app.asar → 目录树（aigo-re 其他命令的输入）。"""
    from .unpack import asar

    sys.exit(asar.asar_cmd(source, out, unpacked))


@hid.command("validate")
@click.option("--probe", type=click.Path(dir_okay=False), help="默认 build\\out\\AigoProbe.exe")
@click.option("--only", help="只跑某一条命令")
@click.option("--yes", is_flag=True, help="真的发到设备（不加就只打印计划）")
def hid_validate(probe: str | None, only: str | None, yes: bool) -> None:
    """非破坏性载荷逐条真机核对。"""
    from .hid import validate

    sys.exit(validate.validate(probe, yes, only))


@cli.command(name="cdp", context_settings={"ignore_unknown_options": True, "allow_extra_args": True})
@click.argument("args", nargs=-1, type=click.UNPROCESSED)
def cdp_cmd(args: tuple[str, ...]) -> None:
    """用 DevTools 协议驱动官方客户端（原样透传：targets / eval / click / selftest）。"""
    from .cdp import run as cdp_run_mod

    sys.exit(cdp_run_mod.run(list(args)))


@cli.group()
def patch() -> None:
    """录包补丁（打进官方客户端的 node-hid）。"""


@patch.command("show")
def patch_show() -> None:
    """补丁在哪、要注入到哪、流程是什么。"""
    from .record import install

    sys.exit(install.show())


@patch.command("status")
@click.option("--app-dir", required=True, type=click.Path(file_okay=False), help="解开后的 app 目录")
def patch_status(app_dir: str) -> None:
    """目标文件里有没有补丁。"""
    from .record import install

    sys.exit(install.status(Path(app_dir)))


@patch.command("install")
@click.option("--app-dir", required=True, type=click.Path(file_okay=False), help="解开后的 app 目录")
@click.option("--yes", is_flag=True, help="确认写入（会先备份）")
def patch_install(app_dir: str, yes: bool) -> None:
    """追加补丁（先备份成 .bak-<时间戳>）。"""
    from .record import install

    sys.exit(install.install(Path(app_dir), yes))


# ---------------------------------------------------------------------- 渲染
@cli.group()
def render() -> None:
    """渲染对拍。"""


@render.command("stats")
@click.argument("left")
@click.argument("right")
def render_stats(left: str, right: str) -> None:
    """亮度 / 逐像素差 / 差异包围盒。"""
    from .render import stats

    sys.exit(stats.stats_cmd(left, right))


@render.command("ref")
@click.argument("kind", type=click.Choice(["arc", "text", "font"]))
@click.option("--out", type=click.Path(file_okay=False), help="默认 _local/refrender")
@click.option("--chrome", type=click.Path(exists=True, dir_okay=False), help="Chrome 可执行文件")
@click.argument("extra", nargs=-1, type=click.UNPROCESSED)
def render_ref(kind: str, out: str | None, chrome: str | None, extra: tuple[str, ...]) -> None:
    """参考图：arc 配色 / text 文字度量 / font 字形覆盖率。"""
    from .render import refcmd

    sys.exit(refcmd.run(kind, out, chrome, list(extra)))


@render.command("info")
@click.argument("image")
def render_info(image: str) -> None:
    """尺寸与体积。"""
    from .render import stats

    sys.exit(stats.info_cmd(image))
