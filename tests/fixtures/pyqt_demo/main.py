# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""HostSmoke / acceptance_pyqt_project.py 的被测夹具工程。

刻意覆盖探针的各类分支：顶层窗口、布局内的几何只读控件、文本与富文本、
按钮/勾选/单选、输入与数值控件、下拉、列表/表格/树、进度与滑块、
带图标与图片的控件、以及容器（QGroupBox / QTabWidget / QSplitter）。

保持零外部依赖（只用 PyQt6），这样在任何环境里都能直接跑：
    set QSCOPE_TEST_APP=<本目录>
    set QSCOPE_TEST_PYTHON=<带 PyQt6 的 python.exe>
"""
import sys

from PyQt6.QtCore import Qt
from PyQt6.QtGui import QIcon, QPixmap
from PyQt6.QtWidgets import (
    QApplication, QCheckBox, QComboBox, QFrame, QGroupBox, QHBoxLayout, QLabel,
    QLineEdit, QListWidget, QMainWindow, QPlainTextEdit, QProgressBar,
    QPushButton, QRadioButton, QSlider, QSpinBox, QSplitter, QTabWidget,
    QTableWidget, QTableWidgetItem, QTreeWidget, QTreeWidgetItem, QVBoxLayout,
    QWidget,
)


def build_window() -> QMainWindow:
    win = QMainWindow()
    win.setObjectName("mainWindow")
    win.setWindowTitle("QScope 夹具工程")
    win.resize(880, 620)

    central = QWidget(win)
    central.setObjectName("central")
    win.setCentralWidget(central)
    root = QVBoxLayout(central)

    # --- 文本区：纯文本 / 富文本 / 输入框 ---
    text_group = QGroupBox("文本与输入", central)
    text_group.setObjectName("textGroup")
    tv = QVBoxLayout(text_group)
    tv.addWidget(QLabel("普通标签 plain", text_group))
    rich = QLabel('<b>粗体</b> 与 <span style="color:#FF3296">彩色</span> 片段', text_group)
    rich.setObjectName("richLabel")
    tv.addWidget(rich)
    line = QLineEdit(text_group)
    line.setObjectName("nameEdit")
    line.setPlaceholderText("请输入名称")
    tv.addWidget(line)
    tv.addWidget(QPlainTextEdit("多行文本\n第二行", text_group))
    root.addWidget(text_group)

    # --- 按钮与勾选 ---
    btn_group = QGroupBox("按钮与勾选", central)
    btn_group.setObjectName("buttonGroup")
    bh = QHBoxLayout(btn_group)
    ok_btn = QPushButton("确定", btn_group)
    ok_btn.setObjectName("okButton")
    bh.addWidget(ok_btn)
    bh.addWidget(QPushButton("取消", btn_group))
    check = QCheckBox("启用选项", btn_group)
    check.setObjectName("enableCheck")
    check.setChecked(True)
    bh.addWidget(check)
    bh.addWidget(QRadioButton("单选 A", btn_group))
    bh.addWidget(QRadioButton("单选 B", btn_group))
    root.addWidget(btn_group)

    # --- 数值与下拉 ---
    num_group = QGroupBox("数值与下拉", central)
    num_group.setObjectName("numGroup")
    nh = QHBoxLayout(num_group)
    spin = QSpinBox(num_group)
    spin.setObjectName("countSpin")
    spin.setRange(0, 1000)
    spin.setValue(12)
    nh.addWidget(spin)
    combo = QComboBox(num_group)
    combo.setObjectName("modeCombo")
    combo.addItems(["模式一", "模式二", "模式三"])
    nh.addWidget(combo)
    slider = QSlider(Qt.Orientation.Horizontal, num_group)
    slider.setObjectName("levelSlider")
    slider.setValue(40)
    nh.addWidget(slider)
    bar = QProgressBar(num_group)
    bar.setObjectName("loadBar")
    bar.setValue(35)
    nh.addWidget(bar)
    root.addWidget(num_group)

    # --- 容器：标签页 + 分隔条 + 列表/表格/树 ---
    tabs = QTabWidget(central)
    tabs.setObjectName("mainTabs")

    list_tab = QWidget()
    lv = QVBoxLayout(list_tab)
    lst = QListWidget(list_tab)
    lst.setObjectName("itemList")
    lst.addItems(["条目一", "条目二", "条目三"])
    lv.addWidget(lst)
    tabs.addTab(list_tab, "列表")

    table_tab = QWidget()
    tvv = QVBoxLayout(table_tab)
    table = QTableWidget(2, 2, table_tab)
    table.setObjectName("dataTable")
    table.setItem(0, 0, QTableWidgetItem("A"))
    tvv.addWidget(table)
    tabs.addTab(table_tab, "表格")

    tree_tab = QWidget()
    trv = QVBoxLayout(tree_tab)
    tree = QTreeWidget(tree_tab)
    tree.setObjectName("navTree")
    tree.setHeaderLabels(["名称"])
    tree.addTopLevelItem(QTreeWidgetItem(["根节点"]))
    trv.addWidget(tree)
    tabs.addTab(tree_tab, "树")
    root.addWidget(tabs)

    split = QSplitter(Qt.Orientation.Horizontal, central)
    split.setObjectName("mainSplitter")
    left = QFrame(split)
    left.setObjectName("leftPane")
    QVBoxLayout(left).addWidget(QLabel("左栏", left))
    right = QFrame(split)
    right.setObjectName("rightPane")
    QVBoxLayout(right).addWidget(QLabel("右栏", right))
    split.addWidget(left)
    split.addWidget(right)
    root.addWidget(split)

    # --- 带图标/图片的控件（覆盖 pixmap / icon 分支）---
    media_group = QGroupBox("图标与图片", central)
    media_group.setObjectName("mediaGroup")
    mh = QHBoxLayout(media_group)
    pix = QLabel(media_group)
    pix.setObjectName("previewLabel")
    pm = QPixmap(24, 24)
    pm.fill(Qt.GlobalColor.darkCyan)
    pix.setPixmap(pm)
    mh.addWidget(pix)
    icon_btn = QPushButton("带图标按钮", media_group)
    icon_btn.setObjectName("iconButton")
    icon_btn.setIcon(QIcon(pm))
    mh.addWidget(icon_btn)
    root.addWidget(media_group)

    return win


def main() -> int:
    app = QApplication(sys.argv)
    win = build_window()
    win.show()
    return app.exec()


if __name__ == "__main__":
    sys.exit(main())
