# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""主窗口：菜单栏 / 工具栏 / 状态栏 / 左侧导航 + 右侧标签页。

刻意做成真实工程的样子，而不是「所有控件平铺在一个布局里」：
- 左侧是 QTreeWidget（层级导航），右侧是 QTabWidget（三个页）
- 每个页里再嵌布局，形成 4~5 层嵌套
- 有一个按钮会在运行时**动态添加**卡片，用来验证树里能不能看到新控件
"""
from PyQt6.QtCore import Qt
from PyQt6.QtGui import QAction
from PyQt6.QtWidgets import (
    QCheckBox,
    QComboBox,
    QFormLayout,
    QFrame,
    QGroupBox,
    QHBoxLayout,
    QLabel,
    QLineEdit,
    QListWidget,
    QMainWindow,
    QPlainTextEdit,
    QProgressBar,
    QPushButton,
    QRadioButton,
    QSlider,
    QSpinBox,
    QSplitter,
    QStatusBar,
    QTabWidget,
    QTableWidget,
    QTableWidgetItem,
    QTreeWidget,
    QTreeWidgetItem,
    QVBoxLayout,
    QWidget,
)

from theme import ACCENT
from ui.cards import StatsCard
from ui.dialogs import AboutDialog, SettingsDialog


class MainWindow(QMainWindow):
    def __init__(self):
        super().__init__()
        self.setObjectName("mainWindow")
        self.setWindowTitle("复杂夹具 · 控制台")
        self.resize(1120, 720)

        self._card_count = 3
        self._about = None

        self._build_actions()
        self._build_menu()
        self._build_toolbar()
        self._build_status()
        self._build_central()

    # ---- 菜单 / 工具栏 / 状态栏 ----

    def _build_actions(self) -> None:
        self.act_refresh = QAction("刷新", self)
        self.act_refresh.setObjectName("actRefresh")

        self.act_quit = QAction("退出", self)
        self.act_quit.setObjectName("actQuit")
        self.act_quit.triggered.connect(self.close)

        self.act_settings = QAction("设置…", self)
        self.act_settings.setObjectName("actSettings")
        self.act_settings.triggered.connect(self.open_settings)

        self.act_about = QAction("关于…", self)
        self.act_about.setObjectName("actAbout")
        self.act_about.triggered.connect(self.open_about)

    def _build_menu(self) -> None:
        file_menu = self.menuBar().addMenu("文件")
        file_menu.setObjectName("menuFile")
        file_menu.addAction(self.act_refresh)
        file_menu.addSeparator()
        file_menu.addAction(self.act_quit)

        view_menu = self.menuBar().addMenu("视图")
        view_menu.setObjectName("menuView")
        view_menu.addAction(self.act_settings)

        help_menu = self.menuBar().addMenu("帮助")
        help_menu.setObjectName("menuHelp")
        help_menu.addAction(self.act_about)

    def _build_toolbar(self) -> None:
        bar = self.addToolBar("主工具栏")
        bar.setObjectName("mainToolbar")
        bar.setMovable(False)
        bar.addAction(self.act_refresh)
        bar.addSeparator()
        bar.addAction(self.act_settings)

    def _build_status(self) -> None:
        status = QStatusBar(self)
        status.setObjectName("mainStatus")
        self.setStatusBar(status)

        self.status_label = QLabel("就绪")
        self.status_label.setObjectName("statusMessage")
        status.addWidget(self.status_label)

        self.status_count = QLabel("控件 0")
        self.status_count.setObjectName("statusCount")
        status.addPermanentWidget(self.status_count)

    # ---- 中央区域 ----

    def _build_central(self) -> None:
        splitter = QSplitter(Qt.Orientation.Horizontal, self)
        splitter.setObjectName("centralSplitter")

        splitter.addWidget(self._build_side_panel())
        splitter.addWidget(self._build_tabs())
        splitter.setStretchFactor(0, 0)
        splitter.setStretchFactor(1, 1)

        self.setCentralWidget(splitter)

    def _build_side_panel(self) -> QWidget:
        panel = QWidget(self)
        panel.setObjectName("sidePanel")
        panel.setMinimumWidth(220)

        layout = QVBoxLayout(panel)
        layout.setContentsMargins(14, 14, 14, 14)
        layout.setSpacing(10)

        title = QLabel("QScope 复杂夹具", panel)
        title.setObjectName("appTitle")
        layout.addWidget(title)

        subtitle = QLabel("多文件 / 多窗口 / 动态控件", panel)
        subtitle.setObjectName("appSubtitle")
        layout.addWidget(subtitle)

        self.search_edit = QLineEdit(panel)
        self.search_edit.setObjectName("lineSearch")
        self.search_edit.setPlaceholderText("搜索节点…")
        layout.addWidget(self.search_edit)

        self.nav_tree = QTreeWidget(panel)
        self.nav_tree.setObjectName("navTree")
        self.nav_tree.setHeaderHidden(True)

        overview = QTreeWidgetItem(["概览"])
        overview.setExpanded(True)
        for name in ("统计卡片", "快捷表单", "动态区域"):
            overview.addChild(QTreeWidgetItem([name]))

        detail = QTreeWidgetItem(["详情"])
        for name in ("数据表格", "富文本", "备注"):
            detail.addChild(QTreeWidgetItem([name]))

        nav_root = QTreeWidgetItem(["工作区"])
        nav_root.addChild(overview)
        nav_root.addChild(detail)
        nav_root.setExpanded(True)
        self.nav_tree.addTopLevelItem(nav_root)

        layout.addWidget(self.nav_tree, 1)

        self.btn_primary = QPushButton("新建任务", panel)
        self.btn_primary.setObjectName("btnPrimary")
        layout.addWidget(self.btn_primary)

        return panel

    def _build_tabs(self) -> QWidget:
        tabs = QTabWidget(self)
        tabs.setObjectName("contentTabs")
        tabs.addTab(self._build_overview_tab(), "概览")
        tabs.addTab(self._build_detail_tab(), "详情")
        tabs.addTab(self._build_log_tab(), "日志")
        return tabs

    def _build_overview_tab(self) -> QWidget:
        page = QWidget()
        page.setObjectName("overviewPage")

        layout = QVBoxLayout(page)
        layout.setContentsMargins(16, 16, 16, 16)
        layout.setSpacing(14)

        # 三张卡片横排
        cards_row = QHBoxLayout()
        cards_row.setSpacing(12)
        self.card_views = StatsCard("今日构建", "128", "比昨日 +12%")
        self.card_views.setObjectName("statsCardBuild")
        self.card_users = StatsCard("活跃用户", "3,204", "比昨日 -4%")
        self.card_users.setObjectName("statsCardUsers")
        self.card_errors = StatsCard("错误数", "7", "需要关注")
        self.card_errors.setObjectName("statsCardErrors")
        for card in (self.card_views, self.card_users, self.card_errors):
            cards_row.addWidget(card, 1)
        layout.addLayout(cards_row)

        # 动态卡片区：点按钮往里加卡片
        self.dynamic_host = QWidget(page)
        self.dynamic_host.setObjectName("dynamicHost")
        self.dynamic_layout = QHBoxLayout(self.dynamic_host)
        self.dynamic_layout.setContentsMargins(0, 0, 0, 0)
        self.dynamic_layout.setSpacing(12)

        self.btn_add_card = QPushButton("添加卡片", page)
        self.btn_add_card.setObjectName("btnAddCard")
        self.btn_add_card.clicked.connect(self.add_card)

        layout.addWidget(self.dynamic_host)
        layout.addWidget(self.btn_add_card, 0, Qt.AlignmentFlag.AlignLeft)

        layout.addWidget(self._build_quick_form(page), 1)
        return page

    def _build_quick_form(self, parent: QWidget) -> QWidget:
        group = QGroupBox("快捷设置", parent)
        group.setObjectName("quickForm")

        form = QFormLayout(group)
        form.setContentsMargins(14, 18, 14, 14)
        form.setSpacing(10)

        self.project_edit = QLineEdit(group)
        self.project_edit.setObjectName("fieldProject")
        self.project_edit.setText("QScope")
        form.addRow("项目名", self.project_edit)

        self.env_combo = QComboBox(group)
        self.env_combo.setObjectName("fieldEnv")
        self.env_combo.addItems(["开发", "预发", "生产"])
        form.addRow("环境", self.env_combo)

        self.workers_spin = QSpinBox(group)
        self.workers_spin.setObjectName("fieldWorkers")
        self.workers_spin.setRange(1, 64)
        self.workers_spin.setValue(4)
        form.addRow("并发数", self.workers_spin)

        self.margin_slider = QSlider(Qt.Orientation.Horizontal, group)
        self.margin_slider.setObjectName("fieldMargin")
        self.margin_slider.setRange(0, 40)
        self.margin_slider.setValue(12)
        form.addRow("边距", self.margin_slider)

        self.cache_check = QCheckBox("启用缓存", group)
        self.cache_check.setObjectName("fieldCache")
        self.cache_check.setChecked(True)
        form.addRow("", self.cache_check)

        self.mode_a = QRadioButton("标准模式", group)
        self.mode_a.setObjectName("fieldModeStandard")
        self.mode_b = QRadioButton("调试模式", group)
        self.mode_b.setObjectName("fieldModeDebug")
        self.mode_a.setChecked(True)
        form.addRow("模式", self.mode_a)
        form.addRow("", self.mode_b)

        return group

    def _build_detail_tab(self) -> QWidget:
        page = QWidget()
        page.setObjectName("detailPage")

        layout = QVBoxLayout(page)
        layout.setContentsMargins(16, 16, 16, 16)
        layout.setSpacing(12)

        self.table = QTableWidget(4, 3, page)
        self.table.setObjectName("dataTable")
        self.table.setHorizontalHeaderLabels(["任务", "状态", "耗时"])
        rows = [
            ("构建", "成功", "12s"),
            ("单测", "成功", "38s"),
            ("打包", "运行中", "—"),
            ("上传", "等待", "—"),
        ]
        for r, row in enumerate(rows):
            for c, text in enumerate(row):
                self.table.setItem(r, c, QTableWidgetItem(text))
        layout.addWidget(self.table, 1)

        self.rich_label = QLabel(
            "<p><b>构建摘要</b></p>"
            "<p>本次共 <span style='color:#2563EB'>128</span> 次构建，"
            "失败 <span style='color:#DC2626'>7</span> 次。</p>",
            page,
        )
        self.rich_label.setObjectName("richSummary")
        self.rich_label.setTextFormat(Qt.TextFormat.RichText)
        self.rich_label.setWordWrap(True)
        layout.addWidget(self.rich_label)

        self.note_editor = QPlainTextEdit(page)
        self.note_editor.setObjectName("noteEditor")
        self.note_editor.setPlainText("备注第一行\n备注第二行")
        self.note_editor.setFixedHeight(80)
        layout.addWidget(self.note_editor)

        self.progress = QProgressBar(page)
        self.progress.setObjectName("buildProgress")
        self.progress.setRange(0, 100)
        self.progress.setValue(64)
        layout.addWidget(self.progress)

        return page

    def _build_log_tab(self) -> QWidget:
        page = QWidget()
        page.setObjectName("logPage")

        layout = QVBoxLayout(page)
        layout.setContentsMargins(16, 16, 16, 16)
        layout.setSpacing(10)

        hint = QLabel("只读日志（验证只读控件不会被面板变成输入框）", page)
        hint.setObjectName("logHint")
        layout.addWidget(hint)

        self.log_list = QListWidget(page)
        self.log_list.setObjectName("logList")
        for i in range(1, 9):
            self.log_list.addItem(f"[{i:02d}] 构建步骤 {i} 完成")
        layout.addWidget(self.log_list)

        self.log_view = QPlainTextEdit(page)
        self.log_view.setObjectName("logView")
        self.log_view.setReadOnly(True)
        self.log_view.setPlainText("2026-11-08 14:00:00 启动\n2026-11-08 14:00:01 就绪")
        layout.addWidget(self.log_view, 1)

        return page

    # ---- 槽 ----

    def add_card(self) -> None:
        """运行时动态添加控件：树里应当能看到第 4、5… 张卡片。"""
        self._card_count += 1
        index = self._card_count
        card = StatsCard(f"动态指标 {index}", str(index * 11), "运行时创建")
        card.setObjectName(f"statsCardDyn{index}")
        self.dynamic_layout.addWidget(card, 1)
        self.status_label.setText(f"已添加动态卡片 {index}")
        if self._card_count >= 5:
            self.btn_add_card.setEnabled(False)

    def open_settings(self) -> None:
        dialog = SettingsDialog(self)
        dialog.exec()

    def open_about(self) -> None:
        if self._about is None:
            self._about = AboutDialog(self)
        self._about.show()
        self._about.raise_()

    def refresh_status(self, count: int) -> None:
        self.status_count.setText(f"控件 {count}")
        self.status_label.setText("已刷新")
        self.status_label.setStyleSheet(f"color: {ACCENT};")
