# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""复杂夹具工程的入口：模块化结构（main / ui / widgets / theme 四层）。

和 fixtures/pyqt_demo 的区别：
- pyqt_demo 是**单文件**，用来测控件类型覆盖；
- 本工程是**多文件**，用来测真实工程才会出现的情况：
  跨文件源码定位、跨文件补丁、模块内自定义控件、全局样式表、菜单栏/工具栏/状态栏、
  对话枽与浮动窗、运行时动态增删控件。

只依赖 PyQt6，不含任何第三方库，任何环境都能直接跑：

    python main.py
"""
import sys

from PyQt6.QtWidgets import QApplication

from theme import GLOBAL_QSS
from ui.main_window import MainWindow


def main() -> int:
    app = QApplication(sys.argv)
    app.setStyleSheet(GLOBAL_QSS)

    window = MainWindow()
    window.show()

    return app.exec()


if __name__ == "__main__":
    sys.exit(main())
