# -*- coding: utf-8 -*-
"""控件序列化：把活的 QWidget 树翻译成纯 JSON 数据。"""
from __future__ import annotations

import math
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
    if _safe(lambda: w.inherits("QMainWindow")):
        return "main"
    if _safe(lambda: w.inherits("QMenu")):
        return "menu"
    if _safe(lambda: w.inherits("QDialog")):
        return "dialog"
    if _safe(lambda: w.inherits("QToolTip")):
        return "tooltip"
    return "window"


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


# ---------------- 自绘控件文本适配 ----------------
# 少数控件不用 setText，而是在 paintEvent 里按若干字符串字段自绘
# （典型：把 Logo 拆成 _head/_rest/_tail/_version 分段绘制的 AppNameLabel）。
# 探针无法解析 paintEvent 的像素，只能按约定字段读写；以后遇到新的自绘控件，
# 实现一个 CustomTextAdapter 注册进 CUSTOM_TEXT_ADAPTERS 即可，无需改动 runtime。

class CustomTextAdapter:
    """自绘控件文本适配器：识别控件、读取可读文本、回写文本。"""

    def matches(self, w) -> bool:
        raise NotImplementedError

    def get_text(self, w) -> str:
        raise NotImplementedError

    def set_text(self, w, value: str) -> bool:
        raise NotImplementedError


class HeadRestTailAdapter(CustomTextAdapter):
    """适配把文本拆成 _head/_rest/_tail（+可选 _version）分段自绘的控件。

    这类控件常在构造时用 QFontMetrics 缓存固定宽度（_fm_head/_fm_base/
    _fm_version、_width），回写文本后必须同步重算，否则新文字会被裁剪。
    """

    FIELDS = ("_head", "_rest", "_tail", "_version")

    def matches(self, w) -> bool:
        return all(isinstance(getattr(w, attr, None), str) for attr in self.FIELDS)

    def get_text(self, w) -> str:
        parts = [w._head, w._rest, w._tail]
        if w._version:
            parts.append(f" {w._version}")
        return "".join(parts).strip()

    def set_text(self, w, value: str) -> bool:
        head, tail, version = w._head, w._tail, w._version

        # 输入完整显示文本时，识别并保留版本号；没有版本号则清空它。
        base = value.strip()
        new_version = ""
        if version and base.endswith(version):
            base = base[: -len(version)].rstrip()
            new_version = version
        elif " " in base:
            candidate, maybe_version = base.rsplit(" ", 1)
            if maybe_version.lower().startswith("v"):
                base, new_version = candidate, maybe_version

        head_len, tail_len = len(head), len(tail)
        if len(base) < head_len + tail_len:
            new_head, new_rest, new_tail = base, "", ""
        else:
            new_head = base[:head_len]
            new_tail = base[-tail_len:] if tail_len else ""
            end = len(base) - tail_len if tail_len else len(base)
            new_rest = base[head_len:end]

        w._head, w._rest, w._tail, w._version = (
            new_head, new_rest, new_tail, new_version
        )

        # 同步构造时缓存的固定宽度，否则新文字会被裁剪
        fm_head = getattr(w, "_fm_head", None)
        fm_base = getattr(w, "_fm_base", None)
        fm_version = getattr(w, "_fm_version", None)
        if fm_head is not None and fm_base is not None:
            width = fm_head.horizontalAdvance(new_head) + fm_base.horizontalAdvance(new_rest + new_tail)
            if new_version and fm_version is not None:
                width += getattr(w, "VERSION_GAP", 0) + fm_version.horizontalAdvance(new_version)
            w._width = width
            if hasattr(w, "setFixedSize"):
                w.setFixedSize(int(math.ceil(width)) + 2, w.height())
        for meth in ("updateGeometry", "update"):
            fn = getattr(w, meth, None)
            if callable(fn):
                fn()
        return True


CUSTOM_TEXT_ADAPTERS: list[CustomTextAdapter] = [HeadRestTailAdapter()]


def custom_painted_text(w) -> str:
    """提取自绘控件的可读文本；没有适配器命中返回空串。"""
    for adapter in CUSTOM_TEXT_ADAPTERS:
        try:
            if adapter.matches(w):
                text = adapter.get_text(w)
                if text:
                    return text
        except Exception:
            continue
    return ""


def set_custom_text(w, value: str) -> bool:
    """回写自绘控件文本；没有适配器命中返回 False。"""
    for adapter in CUSTOM_TEXT_ADAPTERS:
        try:
            if adapter.matches(w):
                return adapter.set_text(w, value)
        except Exception:
            continue
    return False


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
        text = custom_painted_text(w)
    if not text:
        text = _safe(lambda: w.toolTip(), "") or ""
    if not text and _safe(lambda: w.isWindow()):
        text = _safe(lambda: w.windowTitle(), "") or ""
    if not text:
        text = _safe(lambda: w.objectName(), "") or ""
    # 富文本（如 HTML 拼出的艺术字 Logo）转纯文本，避免树里显示一堆 <span>
    return _plain_text(text).strip()


def _is_in_layout(w) -> bool:
    """判断控件是否被父级布局管理（直接 setGeometry 会被布局顶回来）。"""
    parent = _safe(lambda: w.parentWidget())
    lay = _safe(lambda: parent.layout()) if parent is not None else None
    if lay is None:
        return False

    def visit(l) -> bool:
        try:
            count = l.count()
        except Exception:
            return False
        for i in range(count):
            it = l.itemAt(i)
            if it is None:
                continue
            if it.widget() is w:
                return True
            sub = it.layout()
            if sub is not None and visit(sub):
                return True
        return False

    return visit(lay)


def serialize(w, source_records) -> dict[str, Any]:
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
        "inLayout": bool(_is_in_layout(w)),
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

    # 源码创建位置（records 以控件对象本身为键，WeakKeyDictionary 自动清理）
    src = source_records.get(w)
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
