# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""全局样式表。

真实工程里样式往往单独一个模块，改颜色时补丁要落到**这个文件**而不是界面文件——
这正是跨文件回写最容易出错的地方，夹具刻意把它拆出来。
"""

GLOBAL_QSS = """
QMainWindow { background: #F7F8FA; }
QWidget#sidePanel { background: #FFFFFF; border-right: 1px solid #E5E7EB; }
QLabel#appTitle { font-size: 18px; font-weight: 700; color: #1F2937; }
QLabel#appSubtitle { font-size: 12px; color: #6B7280; }
QPushButton#btnPrimary {
    background: #2563EB; color: #FFFFFF; border-radius: 6px;
    padding: 6px 14px; font-weight: 600;
}
QPushButton#btnPrimary:hover { background: #1D4ED8; }
QPushButton#btnGhost { background: transparent; color: #2563EB; border: 1px solid #BFDBFE; }
QLineEdit#lineSearch { border: 1px solid #D1D5DB; border-radius: 6px; padding: 5px 8px; }
QGroupBox { font-weight: 600; border: 1px solid #E5E7EB; border-radius: 8px; margin-top: 8px; }
QGroupBox::title { subcontrol-origin: margin; left: 10px; padding: 0 4px; }
QFrame#statsCard { background: #FFFFFF; border: 1px solid #E5E7EB; border-radius: 10px; }
QFrame#statsCard QLabel#cardValue { font-size: 22px; font-weight: 700; color: #111827; }
QFrame#statsCard QLabel#cardHint { font-size: 11px; color: #9CA3AF; }
QTreeWidget#navTree { border: none; background: transparent; }
QTabWidget::pane { border: 1px solid #E5E7EB; border-radius: 8px; }
QStatusBar { color: #6B7280; }
"""

# 主题色：真实工程里这些常量常被界面文件引用，回写时不能把它们改坏。
ACCENT = "#2563EB"
DANGER = "#DC2626"
