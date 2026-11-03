# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""QScope 探针：注入到独立运行的 PyQt6 程序中，探测所有窗口与 UI 元素。"""

from pathlib import Path


def _read_version() -> str:
    """版本号唯一来源：仓库根（发布后是 exe 同级目录）的 VERSION 文件。

    与 csproj 的 `<Version>` 同源，所以主壳标题栏、MCP 服务端、探针报的是同一个数字。
    以前这三个地方各写各的（1.3.12 / 1.1.0 / 0.1.0），用户报版本时对不上。

    读不到就退化成 0.0.0-dev，绝不抛：本模块在**被测程序**的进程里被加载，
    一个版本号读不到没有任何理由影响别人的程序启动。
    """
    try:
        base = Path(__file__).resolve()
        # base = <root>/agent/qscope_probe/__init__.py → parents[2] 是仓库根，
        # 发布包里是 <QScope>/agent/qscope_probe/__init__.py → parents[2] 同样是根
        for parent in (base.parents[2], base.parents[1]):
            f = parent / "VERSION"
            if f.is_file():
                text = f.read_text(encoding="utf-8").strip()
                if text:
                    return text
    except Exception:
        pass
    return "0.0.0-dev"


__version__ = _read_version()
