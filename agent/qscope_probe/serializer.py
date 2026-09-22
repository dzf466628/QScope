# -*- coding: utf-8 -*-
"""控件序列化：把活的 QWidget 树翻译成纯 JSON 数据。"""
from __future__ import annotations

import os
from typing import Any

# 控件类名 -> 归一化角色
_ROLE_MAP: dict[str, str] = {
    "QPushButton": "Button", "QToolButton": "Button", "QCommandLinkButton": "Button",
    "QRadioButton": "Radio", "QCheckBox": "CheckBox",
    "QLineEdit": "Input", "QTextEdit": "TextArea", "QPlainTextEdit": "TextArea",
    "QSpinBox": "SpinBox", "QDoubleSpinBox": "SpinBox",
    "QComboBox": "ComboBox", "QFontComboBox": "ComboBox",
    "QSlider": "Slider", "QDial": "Slider", "QScrollBar": "ScrollBar",
    "QLabel": "Label", "QLCDNumber": "Label",
    "QListWidget": "List", "QListView": "List",
    "QTreeWidget": "Tree", "QTreeView": "Tree",
    "QTableWidget": "Table", "QTableView": "Table",
    "QTabWidget": "Tab", "QTabBar": "TabBar", "QStackedWidget": "Page",
    "QMenu": "Menu", "QMenuBar": "MenuBar",
    "QDialog": "Dialog", "QMessageBox": "Dialog", "QFileDialog": "Dialog",
    "QInputDialog": "Dialog", "QDockWidget": "Dock",
    "QMainWindow": "Window", "QWizard": "Window",
    "QProgressBar": "Progress",
    "QSplitter": "Splitter", "QGroupBox": "Group",
    "QToolBar": "ToolBar",
    "QScrollArea": "Panel", "QFrame": "Panel", "QWidget": "Panel",
    "QStatusBar": "StatusBar",
}


def _hex(color) -> str:
    try:
        return "#{:02X}{:02X}{:02X}".format(color.red(), color.green(), color.blue())
    except Exception:
        return ""


def _safe(call, default=None):
    try:
        return call()
    except Exception:
        return default


def role_of(cls_name: str) -> str:
    return _ROLE_MAP.get(cls_name, "Unknown")


def window_kind(w) -> str:
    """顶层窗口分类。"""
    cls_name = type(w).__name__
    if _safe(lambda: w.inherits("QMainWindow")):
        return "main"
    if _safe(lambda: w.inherits("QMenu")):
        return "menu"
    if _safe(lambda: w.inherits("QDialog")):
        return "dialog"
    if _safe(lambda: w.inherits("QToolTip")):
        return "tooltip"
    return "window" if cls_name == "QWidget" else "window"


def _looks_rich(t: str) -> bool:
    """判断文本是否为 Qt 富文本（HTML）。"""
    if not t or "<" not in t:
        return False
    import re
    return re.search(r"<\s*(span|div|b|i|u|font|p|br|h\d|img|a|table|style)\b", t, re.I) is not None


def _plain_text(t: str) -> str:
    """把 Qt 富文本转成纯文本；转换失败则原样返回。"""
    if not _looks_rich(t):
        return t
    try:
        from PyQt6.QtGui import QTextDocument
        doc = QTextDocument()
        doc.setHtml(t)
        plain = doc.toPlainText()
        if plain:
            return plain
    except Exception:
        pass
    return t


def _custom_painted_text(w) -> str:
    """提取少数常见自绘控件的可读文本。

    自绘 QWidget 没有 text()；QScope 不能解析 paintEvent 的像素，
    但像 AppNameLabel 这类控件会把文本拆成字符串字段。
    """
    parts = []
    for attr in ("_head", "_rest", "_tail"):
        value = getattr(w, attr, None)
        if not isinstance(value, str):
            return ""
        parts.append(value)
    version = getattr(w, "_version", None)
    if isinstance(version, str) and version:
        parts.append(f" {version}")
    return "".join(parts).strip()


def widget_text(w) -> str:
    text = ""
    if hasattr(w, "text"):
        try:
            t = w.text()
            if isinstance(t, str):
                text = t
        except Exception:
            pass
    if not text:
        text = _custom_painted_text(w)
    if not text:
        text = _safe(lambda: w.toolTip(), "") or ""
    if not text and _safe(lambda: w.isWindow()):
        text = _safe(lambda: w.windowTitle(), "") or ""
    if not text:
        text = _safe(lambda: w.objectName(), "") or ""
    # 富文本（如 HTML 拼出的艺术字 Logo）转纯文本，避免树里显示一堆 <span>
    return _plain_text(text).strip()


def serialize(w, source_records: dict[int, tuple[str | None, int | None]]) -> dict[str, Any]:
    """序列化单个控件（不含 children）。"""
    from PyQt6.QtGui import QPalette

    cls_name = type(w).__name__
    g = _safe(lambda: w.geometry())
    node: dict[str, Any] = {
        "id": f"q{id(w):x}",
        "cls": cls_name,
        "role": role_of(cls_name),
        "objectName": _safe(lambda: w.objectName(), "") or "",
        "name": widget_text(w),
        "x": g.x() if g else 0,
        "y": g.y() if g else 0,
        "w": g.width() if g else 0,
        "h": g.height() if g else 0,
        "visible": bool(_safe(lambda: w.isVisible(), False)),
        "hidden": bool(_safe(lambda: w.isHidden(), False)),
        "enabled": bool(_safe(lambda: w.isEnabled(), True)),
        "isWindow": bool(_safe(lambda: w.isWindow(), False)),
    }

    # 富文本原文（QLabel 用 HTML 拼艺术字/拼色时，保留原始 HTML 另存一栏）
    if hasattr(w, "text"):
        rt = _safe(lambda: w.text(), "") or ""
        if isinstance(rt, str) and _looks_rich(rt):
            node["richText"] = rt

    # 屏幕坐标
    if g:
        tl = _safe(lambda: w.mapToGlobal(g.topLeft()))
        if tl is not None:
            node["screenX"] = tl.x()
            node["screenY"] = tl.y()

    # 顶层窗口附加信息
    if node["isWindow"]:
        node["windowKind"] = window_kind(w)
        node["windowTitle"] = _safe(lambda: w.windowTitle(), "") or ""
        node["modal"] = bool(_safe(lambda: w.isModal(), False))
        node["hwnd"] = int(_safe(lambda: w.winId(), 0) or 0)
        # 归属窗口（带 parent 的对话框，QObject 父级通常是主窗口）
        owner = _safe(lambda: w.parentWidget())
        if owner is not None:
            node["ownerWindowId"] = f"q{id(owner):x}"
            node["ownerWindowTitle"] = _safe(lambda: owner.windowTitle(), "") or ""

    # 状态类属性
    checked = _safe(lambda: w.isChecked())
    if checked is not None:
        node["checked"] = bool(checked)

    # sizeHint / sizePolicy
    sh = _safe(lambda: w.sizeHint())
    if sh is not None and (sh.width() >= 0 or sh.height() >= 0):
        node["sizeHint"] = {"w": sh.width(), "h": sh.height()}
    sp = _safe(lambda: w.sizePolicy())
    if sp is not None:
        try:
            node["sizePolicy"] = {
                "h": str(sp.horizontalPolicy()).split(".")[-1],
                "v": str(sp.verticalPolicy()).split(".")[-1],
            }
        except Exception:
            pass

    # 字体 / 颜色（最终生效值）
    f = _safe(lambda: w.font())
    if f is not None:
        node["font"] = {
            "family": _safe(lambda: f.family(), ""),
            "size": _safe(lambda: f.pointSize(), 0),
            "bold": bool(_safe(lambda: f.bold(), False)),
        }
    pal = _safe(lambda: w.palette())
    if pal is not None:
        node["fg"] = _hex(_safe(lambda: pal.color(QPalette.ColorRole.WindowText)))
        node["bg"] = _hex(_safe(lambda: pal.color(QPalette.ColorRole.Window)))
    node["styleSheet"] = _safe(lambda: w.styleSheet(), "") or ""

    # 所属布局
    lay = _safe(lambda: w.layout())
    if lay is not None:
        m = _safe(lambda: lay.contentsMargins())
        node["layout"] = {
            "type": type(lay).__name__,
            "margin": [m.left(), m.top(), m.right(), m.bottom()] if m else [0, 0, 0, 0],
            "spacing": _safe(lambda: lay.spacing(), 0),
        }

    # 源码创建位置
    src = source_records.get(id(w))
    if src and src[0]:
        node["srcFile"] = os.path.basename(src[0])
        node["srcPath"] = f"{src[0]}:{src[1]}"
        node["srcLine"] = src[1]

    return node


def child_widgets(w, include_windows: bool = False):
    """只返回 parentWidget 关系上的直接子控件（避免跨层级重复）。

    带 parent 的 QDialog 等虽然 QObject 父级是主窗口，但它们是独立顶层窗口
    （isWindow=True），不能在父窗口树里递归——否则会在树里重复、且从窗口列表消失。
    """
    from PyQt6.QtWidgets import QWidget

    out = []
    for c in _safe(lambda: w.children(), []) or []:
        if not isinstance(c, QWidget):
            continue
        if _safe(lambda: c.parentWidget()) is not w:
            continue
        if not include_windows and _safe(lambda: c.isWindow(), False):
            continue
        out.append(c)
    return out


def build_windows(source_records: dict, exclude_ids: set[int] | None = None) -> dict[str, Any]:
    """枚举所有顶层窗口，递归序列化整棵树。"""
    from PyQt6.QtWidgets import QApplication, QWidget

    exclude_ids = exclude_ids or set()
    app = QApplication.instance()
    windows: list[dict[str, Any]] = []
    seen: set[int] = set()
    total = 0

    def walk(w, depth: int) -> dict[str, Any] | None:
        nonlocal total
        rid = id(w)
        if rid in seen or rid in exclude_ids:
            return None
        seen.add(rid)
        try:
            node = serialize(w, source_records)
        except Exception as e:
            node = {
                "id": f"q{rid:x}", "cls": type(w).__name__, "role": "Unknown",
                "objectName": "", "name": "", "x": 0, "y": 0, "w": 0, "h": 0,
                "visible": False, "hidden": True, "enabled": False,
                "isWindow": False, "serializeError": repr(e),
            }
        total += 1
        kids: list[dict[str, Any]] = []
        for c in child_widgets(w):
            cn = walk(c, depth + 1)
            if cn is not None:
                kids.append(cn)
        node["children"] = kids
        node["childCount"] = len(kids)
        return node

    if app is not None:
        for top in app.topLevelWidgets():
            if id(top) in exclude_ids:
                continue
            # 探针自身的独立顶层窗口排除
            if getattr(top, "_QSCOPE_overlay", False):
                continue
            n = walk(top, 0)
            if n is not None:
                # Qt 内部顶层窗口（菜单内部容器/拖拽预览内部件等）：
                # 无源码位置、无 objectName、无标题 —— 数据保留，标记为 internal
                n["internal"] = not (
                    n.get("srcPath") or n.get("objectName") or n.get("windowTitle")
                )
                windows.append(n)

    # 窗口排序：主窗口在前，其次对话框，其余按标题
    order = {"main": 0, "dialog": 1, "menu": 2, "window": 3, "tooltip": 4}
    windows.sort(key=lambda n: (order.get(n.get("windowKind", "window"), 9), n.get("windowTitle", "")))
    return {"windows": windows, "count": total}
