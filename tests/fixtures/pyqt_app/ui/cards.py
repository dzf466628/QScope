# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""自定义控件。

QScope 要能钻进自定义控件的内部子控件去改（比如卡片里的数值标签），
所以这里刻意用「继承 QFrame + 内部多个具名子控件」的写法，而不是直接用 QLabel。
"""
from PyQt6.QtCore import Qt
from PyQt6.QtWidgets import QFrame, QHBoxLayout, QLabel, QPushButton, QVBoxLayout

from theme import DANGER


class StatsCard(QFrame):
    """统计卡片：标题 / 数值 / 提示 + 一个趋势按钮。"""

    def __init__(self, title: str, value: str, hint: str, parent=None):
        super().__init__(parent)
        self.setObjectName("statsCard")
        self.setFrameShape(QFrame.Shape.StyledPanel)

        outer = QHBoxLayout(self)
        outer.setContentsMargins(14, 12, 14, 12)
        outer.setSpacing(10)

        left = QVBoxLayout()
        left.setSpacing(2)

        self.title_label = QLabel(title, self)
        self.title_label.setObjectName("cardTitle")

        self.value_label = QLabel(value, self)
        self.value_label.setObjectName("cardValue")

        self.hint_label = QLabel(hint, self)
        self.hint_label.setObjectName("cardHint")
        self.hint_label.setStyleSheet(f"color: {DANGER};")

        left.addWidget(self.title_label)
        left.addWidget(self.value_label)
        left.addWidget(self.hint_label)

        self.trend_button = QPushButton("查看", self)
        self.trend_button.setObjectName("btnGhost")
        self.trend_button.setCursor(Qt.CursorShape.PointingHandCursor)

        outer.addLayout(left, 1)
        outer.addWidget(self.trend_button, 0, Qt.AlignmentFlag.AlignBottom)
