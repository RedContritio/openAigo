"""AIGO 机箱屏逆向工具包。

对外只有三件东西：`aigo_re.paths`（工程根与工作区）、各域的子模块、以及 `aigo_re.cli`
这个统一入口。所有脚本共用的"读官方 bundle / 解析 CSS / 拆 i18n / 解 AIC.FW /
读 HID 录包 / 比图"都在域包里，不在单个脚本里复制一遍。
"""

__all__ = ["paths", "cli"]
