# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""对话框。

真实工程一定有对话枽，而 QScope 的探针要能钻进模态/非模态窗口里改东西，
所以这里两种都造：SettingsDialog（模态）和 AboutDialog（非模态）。
"""
from PyQt6.QtCore import Qt
from PyQt6.QtWidgets import (
    QCheckBox,
    QComboBox,
    QDialog,
    QDialogButtonBox,
    QFormLayout,
    QLabel,
    QLineEdit,
    QPlainTextEdit,
    QSpinBox,
    QVBoxLayout,
)


class SettingsDialog(QDialog):
    """模态设置窗：表单 + 两个按钮。"""

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setObjectName("settingsDialog")
        self.setWindowTitle("设置")
        self.resize(420, 320)

        layout = QVBoxLayout(self)
        layout.setContentsMargins(16, 16, 16, 16)
        layout.setSpacing(12)

        heading = QLabel("偏好设置", self)
        heading.setObjectName("settingsHeading")
        layout.addWidget(heading)

        form = QFormLayout()
        form.setSpacing(10)

        self.name_edit = QLineEdit(self)
        self.name_edit.setObjectName("settingsName")
        self.name_edit.setText("默认配置")
        form.addRow("配置名称", self.name_edit)

        self.theme_combo = QComboBox(self)
        self.theme_combo.setObjectName("settingsTheme")
        self.theme_combo.addItems(["浅色", "深色", "跟随系统"])
        form.addRow("主题", self.theme_combo)

        self.interval_spin = QSpinBox(self)
        self.interval_spin.setObjectName("settingsInterval")
        self.interval_spin.setRange(1, 600)
        self.interval_spin.setValue(30)
        self.interval_spin.setSuffix(" 秒")
        form.addRow("刷新间隔", self.interval_spin)

        self.telemetry_check = QCheckBox("匿名使用统计", self)
        self.telemetry_check.setObjectName("settingsTelemetry")
        self.telemetry_check.setChecked(True)
        form.addRow("", self.telemetry_check)

        layout.addLayout(form)

        self.note_edit = QPlainTextEdit(self)
        self.note_edit.setObjectName("settingsNote")
        self.note_edit.setPlaceholderText("备注（可选）")
        self.note_edit.setFixedHeight(70)
        layout.addWidget(self.note_edit)

        buttons = QDialogButtonBox(
            QDialogButtonBox.StandardButton.Ok | QDialogButtonBox.StandardButton.Cancel,
            Qt.Orientation.Horizontal,
            self,
        )
        buttons.setObjectName("settingsButtons")
        buttons.accepted.connect(self.accept)
        buttons.rejected.connect(self.reject)
        layout.addWidget(buttons)


class AboutDialog(QDialog):
    """非模态关于窗：富文本 + 长文本，用来看富文本段落能不能被正确拆段。"""

    def __init__(self, parent=None):
        super().__init__(parent)
        self.setObjectName("aboutDialog")
        self.setWindowTitle("关于")
        self.resize(380, 260)
        self.setModal(False)

        layout = QVBoxLayout(self)
        layout.setContentsMargins(18, 18, 18, 18)
        layout.setSpacing(10)

        title = QLabel("QScope 复杂夹具", self)
        title.setObjectName("aboutTitle")
        title.setStyleSheet("font-size: 16px; font-weight: 700;")
        layout.addWidget(title)

        body = QLabel(
            "<p>这是一个<b>多文件</b>夹具工程，用来验证：</p>"
            "<ul>"
            "<li>跨文件源码定位</li>"
            "<li>自定义控件内部子控件的取值</li>"
            "<li>富文本与纯文本混排</li>"
            "</ul>"
            "<p style='color:#6B7280'>段落文字用于验证富文本逐段编辑。</p>",
            self,
        )
        body.setObjectName("aboutBody")
        body.setWordWrap(True)
        body.setTextFormat(Qt.TextFormat.RichText)
        layout.addWidget(body, 1)
