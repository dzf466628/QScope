# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""探针序列化：控件覆盖度回归（文本取值 / 角色 / 数据项 / 内部件）。

这一批以前全是"看着有、其实没有"的地方：

1. `widget_text()` 只认 `text()`，下拉框、文本域、分组框、选项卡、状态栏、
   进度对话框在树里都是空标题 —— 用户没法区分"哪个是哪个"。
2. `role_of()` 只按精确类名匹配，自定义子类与未收录的派生类全是 `Unknown`，
   连带把属性面板段落、树的类别徽标一起带偏。
3. 列表 / 表格 / 树 / 下拉 / 页签 / 表头的数据项**都不是 QWidget**，
   `child_widgets()` 看不到 → 这些控件在树里只剩一个空壳。
4. Qt 自建的内部件（`qt_scrollarea_*` 等）挤在树里纯噪声，但判定必须保守，
   否则 Designer 生成的工程会被整片误标隐藏。
"""
import os
import sys

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
_AGENT = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), "agent")
sys.path.insert(0, _AGENT)

from PyQt6.QtWidgets import (  # noqa: E402
    QApplication, QComboBox, QGroupBox, QLabel, QListWidget, QMainWindow, QMenu,
    QMenuBar, QPlainTextEdit, QPushButton, QStatusBar, QTableWidget,
    QTableWidgetItem, QTabWidget, QTextEdit, QTreeWidget, QTreeWidgetItem, QWidget,
)
from qscope_probe import serializer as S  # noqa: E402

app = QApplication([])
checks: dict[str, bool] = {}


# ---------------- 1. 文本取值适配 ----------------
combo = QComboBox()
combo.addItems(["北京", "上海", "广州"])
combo.setCurrentIndex(1)
checks["下拉框取当前选中项"] = S.widget_text(combo) == "上海"

te = QTextEdit()
te.setPlainText("第一行\n第二行")
checks["文本域取文档内容"] = "第一行" in S.widget_text(te)

pte = QPlainTextEdit()
pte.setPlainText("纯文本内容")
checks["纯文本域取内容"] = "纯文本内容" in S.widget_text(pte)

gb = QGroupBox("高级选项")
checks["分组框取 title"] = S.widget_text(gb) == "高级选项"

tabs = QTabWidget()
tabs.addTab(QLabel("页一"), "设置")
tabs.addTab(QLabel("页二"), "关于")
tabs.setCurrentIndex(1)
checks["选项卡取当前页签名"] = S.widget_text(tabs) == "关于"

status = QStatusBar()
status.showMessage("已保存 3 个文件")
checks["状态栏取当前提示"] = S.widget_text(status) == "已保存 3 个文件"

menu = QMenu()
menu.setTitle("文件")
checks["菜单取 title（窗口标题对菜单是空的）"] = S.widget_text(menu) == "文件"

mbar = QMenuBar()
mbar.addMenu("编辑")
mbar.addMenu("视图")
checks["菜单栏拼出挂载的菜单名"] = S.widget_text(mbar) == "菜单栏：编辑 / 视图"

# 长文本必须截断：文本域可能有几十万字，全塞进 JSON 会让每次 dump 都变慢
long_edit = QTextEdit()
long_edit.setPlainText("字" * 500)
_clipped = S.widget_text(long_edit)
checks["长文本被截断（≤200 字 + 省略号）"] = len(_clipped) <= 201 and _clipped.endswith("…")

# 密码框仍然不回传明文（这条是既有承诺，不能被上面的适配破坏）
from PyQt6.QtWidgets import QLineEdit  # noqa: E402
pwd = QLineEdit("hunter2")
pwd.setEchoMode(QLineEdit.EchoMode.Password)
checks["密码框不回传明文"] = S.widget_text(pwd) == "••••"


# ---------------- 2. 角色：精确类名 + MRO 兜底 ----------------
class MyFancyButton(QPushButton):
    """用户自定义子类：以前 role=Unknown，现在要能落到 Button。"""


checks["自定义子类走 MRO 命中 Button"] = S.role_of(MyFancyButton("x")) == "Button"
checks["字符串入参保持旧行为"] = S.role_of("QPushButton") == "Button"
checks["字符串入参未收录仍是 Unknown"] = S.role_of("不存在的控件") == "Unknown"

from PyQt6.QtWidgets import QDateTimeEdit, QToolBox  # noqa: E402
from PyQt6.QtCore import QDateTime  # noqa: E402

checks["日期时间框有角色（不再 Unknown）"] = S.role_of(QDateTimeEdit(QDateTime.currentDateTime())) == "DateTime"
checks["折叠面板有角色"] = S.role_of(QToolBox()) == "ToolBox"

# QHeaderView 需要真实父视图才稳定；用表格的表头来验（这是它在真实工程里的形态）
tbl_role = QTableWidget(2, 2)
checks["表格表头走 Header 角色"] = S.role_of(tbl_role.horizontalHeader()) == "Header"


# ---------------- 3. 数据项（非 QWidget 的子项） ----------------
lw = QListWidget()
lw.addItems(["第一行", "第二行", "第三行"])
items = S.data_items(lw)
checks["列表项全部枚举"] = [i["name"] for i in items] == ["第一行", "第二行", "第三行"]
checks["列表项带 isItem 标记（宿主据此只读）"] = all(i.get("isItem") for i in items)

combo2 = QComboBox()
combo2.addItems(["甲", "乙"])
combo2.setCurrentIndex(1)
ci = S.data_items(combo2)
checks["下拉选项枚举且标出当前项"] = len(ci) == 2 and "（当前）" in ci[1]["name"]
checks["下拉选项的当前项带 selected"] = ci[1].get("selected") is True and not ci[0].get("selected")

tbl = QTableWidget(2, 2)
tbl.setHorizontalHeaderLabels(["列A", "列B"])
tbl.setItem(0, 0, QTableWidgetItem("A1"))
tbl.setItem(0, 1, QTableWidgetItem("B1"))
rows = S.data_items(tbl)
row_nodes = [i for i in rows if i["cls"] == "QTableRow"]
checks["表格按行枚举"] = len(row_nodes) == 2
checks["表格行标题拼出该行内容"] = "A1" in row_nodes[0]["name"] and "B1" in row_nodes[0]["name"]
checks["列数不多时展开单元格"] = row_nodes[0]["childCount"] == 2

tree = QTreeWidget()
root = QTreeWidgetItem(tree, ["根"])
QTreeWidgetItem(root, ["子"])
tn = S.data_items(tree)
checks["树节点递归枚举"] = len(tn) == 1 and tn[0]["childCount"] == 1
checks["树子节点名字正确"] = tn[0]["children"][0]["name"] == "子"

tab2 = QTabWidget()
tab2.addTab(QLabel("a"), "设置")
tab2.addTab(QLabel("b"), "关于")
tab2.setCurrentIndex(1)
ti = S.data_items(tab2)
checks["页签枚举且标出当前页"] = len(ti) == 2 and "（当前页）" in ti[1]["name"]

hv = tbl.horizontalHeader()
heads = S.data_items(hv)
checks["表头段枚举"] = [i["name"] for i in heads] == ["列A", "列B"]

# 限量：25 行只出 20 行 + 一条"被截断"提示（不然后台表格会撑爆整棵树）
big = QTableWidget(25, 3)
big_rows = [i for i in S.data_items(big) if i["cls"] == "QTableRow"]
checks["大表格只取前 20 行"] = len([r for r in big_rows if r["name"].startswith("第")]) == 20
checks["大表格给出截断提示"] = any(i.get("itemNote") == "truncated" for i in big_rows)

# 列很多时不展开单元格，避免节点数按行×列爆炸
wide = QTableWidget(2, 10)
wide_rows = [i for i in S.data_items(wide) if i["cls"] == "QTableRow"]
checks["宽表格不展开单元格"] = all(r["childCount"] == 0 for r in wide_rows)


# ---------------- 4. 内部件标记 ----------------
win = QMainWindow()
win.setWindowTitle("内部件测试")
central = QWidget()
win.setCentralWidget(central)
inner = QWidget(central)
inner.setObjectName("qt_scrollarea_viewport")   # Qt 自动命名的形状
normal = QLabel("普通控件", central)

snap = S.build_windows({})
nodes: dict[str, dict] = {}


def collect(n):
    nodes[n.get("objectName") or n.get("name") or n.get("cls")] = n
    for c in n.get("children", []):
        collect(c)


for w in snap["windows"]:
    if w.get("windowTitle") == "内部件测试":
        collect(w)

checks["qt_ 前缀且无源码位置 → 标内部件"] = nodes.get("qt_scrollarea_viewport", {}).get("internal") is True
checks["普通控件不标内部件"] = not nodes.get("普通控件", {}).get("internal")

# 有源码位置就绝不能标内部件：Designer / 动态创建的控件没有创建栈，
# 只看"无源码位置"会把整片界面误隐藏，所以判定必须两条同时成立
snap2 = S.build_windows({inner: ("ui_form.py", 12)})
n2 = {}


def collect2(n):
    n2[n.get("objectName") or n.get("cls")] = n
    for c in n.get("children", []):
        collect2(c)


for w in snap2["windows"]:
    if w.get("windowTitle") == "内部件测试":
        collect2(w)
checks["有源码位置的同类控件不标内部件"] = not n2.get("qt_scrollarea_viewport", {}).get("internal")


# ---------------- 5. 可写性标记 ----------------
node_map = {n["cls"]: n for n in (S.serialize(w, {}) for w in
                                  (QLabel("x"), QComboBox(), QGroupBox("g"), QTableWidget(1, 1)))}
checks["QLabel 文本可改"] = node_map["QLabel"]["textEditable"] is True
checks["下拉框文本不可改（值为 currentText，没有 setText）"] = node_map["QComboBox"]["textEditable"] is False
checks["分组框文本不可改（走 setTitle）"] = node_map["QGroupBox"]["textEditable"] is False

from PyQt6.QtWidgets import QSpinBox, QLCDNumber  # noqa: E402
checks["SpinBox 数值可改"] = S.serialize(QSpinBox(), {})["valueEditable"] is True
checks["LCDNumber 数值不可改（没有 setValue）"] = S.serialize(QLCDNumber(), {})["valueEditable"] is False

# 条数 / 当前页：数据类控件光有外壳不够，还要能回答"一共几条、现在停在第几个"
checks["列表上报条数"] = S.serialize(lw, {})["itemCount"] == 3
checks["选项卡上报当前页"] = S.serialize(tabs, {})["currentIndex"] == 1
checks["表格上报行列数"] = (lambda n: n["rowCount"] == 2 and n["columnCount"] == 2)(S.serialize(tbl, {}))


# ---- _qss_color：常态色解析只认"我们 override 的位置"（收尾复查发现的问题）----
# 1) 用户旧块在前、override 块在后 → 取 override 的（CSS 后者生效，不能读回旧值）
checks["_qss_color：用户旧块不认，取 override 块"] = (
    S._qss_color('QLabel#x { color: #111111; }\nQLabel#x { color: #222222; }',
                 "color", "x", "QLabel") == "#222222")
# 2) :hover 块里的 color 是悬浮色，不能读成常态文字色
checks["_qss_color：跳过 :hover 块"] = (
    S._qss_color('QLabel#x { color: #111111; }\nQLabel#x:hover { color: #333333; }',
                 "color", "x", "QLabel") == "#111111")
# 3) 无选择器的顶层声明串（override 的无 base 形态）也要认
checks["_qss_color：顶层声明串"] = (
    S._qss_color("color: #ABCDEF; font-size: 14px;", "color", "", "QLabel") == "#ABCDEF")
# 4) 别的控件的块不认（宁缺勿错，回落调色板）
checks["_qss_color：非本控件的块不认"] = (
    S._qss_color('QPushButton#other { color: #444444; }', "color", "x", "QLabel") is None)
# 5) background-color 不被 color 的正则误命中
checks["_qss_color：bg 与 fg 分开解析"] = (
    S._qss_color('QLabel#x { background-color: #555555; }', "background-color", "x", "QLabel")
    == "#555555"
    and S._qss_color('QLabel#x { background-color: #555555; }', "color", "x", "QLabel") is None)

for k, v in checks.items():
    print(f"  {k}: {'OK' if v else 'FAIL'}")
_ok = all(checks.values())
print("SERIALIZER_COVERAGE_TEST", "PASS" if _ok else "FAIL")
raise SystemExit(0 if _ok else 1)
