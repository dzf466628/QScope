# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""控件序列化：把活的 QWidget 树翻译成纯 JSON 数据。"""
from __future__ import annotations
from PyQt6 import sip

import html as _html
import math
import os
import re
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


def _ptr(obj):
    try:
        return sip.unwrapinstance(obj)
    except Exception:
        return id(obj)


def _safe(call, default=None):
    try:
        return call()
    except Exception:
        return default


def role_of(cls_name: str) -> str:
    return _ROLE_MAP.get(cls_name, "Unknown")


def window_kind(w) -> str:
    """顶层窗口分类。"""
    # Qt 的 tooltip 实际类是内部的 QTipLabel（QToolTip 本身不是 QWidget，
    # inherits("QToolTip") 永远为 False），按类名识别。
    cls_name = _safe(lambda: w.metaObject().className(), "") or ""
    if "TipLabel" in cls_name:
        return "tooltip"
    # 手工用 ToolTip 窗口标志创建的提示窗（类名不是 QTipLabel）。
    # ToolTip 是组合标志（Popup|Sheet），必须做子集判断：
    # 普通 Window(0x1) 与 ToolTip(0xD) 按位与非零，直接用 & 会误判。
    wt = _safe(lambda: w.windowType())
    if wt is not None:
        try:
            from PyQt6.QtCore import Qt
            tt = int(Qt.WindowType.ToolTip)
            if (int(wt) & tt) == tt:
                return "tooltip"
        except Exception:
            pass
    if _safe(lambda: w.inherits("QMainWindow")):
        return "main"
    if _safe(lambda: w.inherits("QMenu")):
        return "menu"
    if _safe(lambda: w.inherits("QDialog")):
        return "dialog"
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


def _rich_style(t: str) -> dict[str, str]:
    """Read the first inline HTML style, which overrides QLabel's base QFont."""
    if not isinstance(t, str) or not _looks_rich(t):
        return {}
    import re
    m = re.search(r"<(?P<tag>span|div|font)\b[^>]*\bstyle\s*=\s*(['\"])(?P<style>.*?)\2",
                  t, re.I | re.S)
    if not m:
        return {}
    out: dict[str, str] = {}
    for part in m.group("style").split(";"):
        if ":" not in part:
            continue
        key, value = part.split(":", 1)
        out[key.strip().lower()] = value.strip()
    return out


def _style_from_tag(token: str, inherited: dict[str, str]) -> dict[str, str]:
    """Merge a basic HTML tag's inline style into the inherited CSS map."""
    out = dict(inherited)
    m = re.match(r"<\s*([A-Za-z0-9]+)\b([^>]*)>", token, re.S)
    if not m:
        return out
    tag = m.group(1).lower()
    attrs = m.group(2) or ""
    if tag in ("b", "strong"):
        out["font-weight"] = "bold"
    elif tag in ("i", "em"):
        out["font-style"] = "italic"
    elif tag == "u":
        old = out.get("text-decoration", "")
        out["text-decoration"] = (old + " underline").strip()
    style_m = re.search(r"\bstyle\s*=\s*(['\"])(.*?)\1", attrs, re.I | re.S)
    if style_m:
        for part in style_m.group(2).split(";"):
            if ":" not in part:
                continue
            key, value = part.split(":", 1)
            out[key.strip().lower()] = value.strip()
    color_m = re.search(r"\bcolor\s*=\s*(['\"])(.*?)\1", attrs, re.I | re.S)
    if color_m and "color" not in out:
        out["color"] = color_m.group(2).strip()
    return out


def _rich_text_nodes(t: str) -> list[dict[str, Any]]:
    """Return visible text nodes with raw offsets and inherited inline CSS."""
    if not isinstance(t, str) or not _looks_rich(t):
        return []
    nodes: list[dict[str, Any]] = []
    stack: list[dict[str, str]] = [{}]
    tag_stack: list[str] = []
    token_re = re.compile(r"<[^>]*>|[^<]+", re.S)
    for match in token_re.finditer(t):
        token = match.group(0)
        if token.startswith("<"):
            close = re.match(r"<\s*/\s*([A-Za-z0-9]+)", token)
            if close:
                closing = close.group(1).lower()
                while tag_stack:
                    tag = tag_stack.pop()
                    stack.pop()
                    if tag == closing:
                        break
                continue
            opening = re.match(r"<\s*([A-Za-z0-9]+)\b", token)
            if not opening or token.rstrip().endswith("/>"):
                continue
            tag = opening.group(1).lower()
            tag_stack.append(tag)
            stack.append(_style_from_tag(token, stack[-1]))
            continue
        if not token.strip():
            continue
        style = dict(stack[-1])
        text = _html.unescape(token)
        size_m = re.search(r"[-+]?\d+(?:\.\d+)?", style.get("font-size", ""))
        decoration = style.get("text-decoration", "").lower()
        weight = style.get("font-weight", "").lower()
        nodes.append({
            "index": len(nodes),
            "text": text,
            "start": match.start(),
            "end": match.end(),
            "_style": style,
            "color": style.get("color", ""),
            "fontSize": max(1, round(float(size_m.group(0)))) if size_m else 0,
            "fontFamily": style.get("font-family", "").strip(" '\""),
            "bold": weight in ("bold", "bolder") or (weight.isdigit() and int(weight) >= 600),
            "italic": style.get("font-style", "").lower() in ("italic", "oblique"),
            "underline": "underline" in decoration,
            "strikeout": "line-through" in decoration,
        })
    return nodes


def rich_segments(t: str) -> list[dict[str, Any]]:
    """Serialize visible rich-text runs for the host property editor."""
    return [{k: v for k, v in node.items() if not k.startswith("_") and k not in ("start", "end")}
            for node in _rich_text_nodes(t)]


def update_rich_segment(t: str, index: int, prop: str, value: str) -> str:
    """Wrap one visible rich-text run with a targeted style override."""
    nodes = _rich_text_nodes(t)
    if index < 0 or index >= len(nodes):
        raise IndexError(f"rich-text segment out of range: {index}")
    node = nodes[index]
    style = dict(node.get("_style", {}))
    truthy = str(value).lower() in ("1", "true", "yes", "on")
    if prop == "color":
        style["color"] = value.strip()
    elif prop == "fontSize":
        style["font-size"] = f"{max(1, int(float(value)))}px"
    elif prop == "fontFamily":
        family = value.strip().replace("\\", "\\\\").replace("'", "\\'")
        style["font-family"] = f"'{family}'"
    elif prop == "bold":
        style["font-weight"] = "bold" if truthy else "normal"
    elif prop == "italic":
        style["font-style"] = "italic" if truthy else "normal"
    elif prop in ("underline", "strikeout"):
        decoration = set(style.get("text-decoration", "").lower().split())
        has_underline = "underline" in decoration
        has_strikeout = "line-through" in decoration
        if prop == "underline":
            has_underline = truthy
        else:
            has_strikeout = truthy
        parts = []
        if has_underline:
            parts.append("underline")
        if has_strikeout:
            parts.append("line-through")
        style["text-decoration"] = " ".join(parts) or "none"
    elif prop == "text":
        raw = _html.escape(str(value), quote=False)
        css = " ".join(f"{k}: {v};" for k, v in style.items())
        return t[:node["start"]] + f"<span style='{css}'>{raw}</span>" + t[node["end"]:]
    else:
        raise ValueError(f"unknown rich-text segment property: {prop}")
    css = " ".join(f"{k}: {v};" for k, v in style.items())
    raw = t[node["start"]:node["end"]]
    return t[:node["start"]] + f"<span style='{css}'>{raw}</span>" + t[node["end"]:]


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
    SEGMENT_FIELDS = ("_head", "_rest", "_tail", "_version")

    """适配把文本拆成 _head/_rest/_tail（+可选 _version）分段自绘的控件。

    这类控件常在构造时用 QFontMetrics 缓存固定宽度（_fm_head/_fm_base/
    _fm_version、_width），回写文本后必须同步重算，否则新文字会被裁剪。
    """

    FIELDS = ("_head", "_rest", "_tail", "_version")

    def matches(self, w) -> bool:
        return all(isinstance(getattr(w, attr, None), str) for attr in self.FIELDS[:3]) and (
            not hasattr(w, "_version") or isinstance(getattr(w, "_version", None), str))

    def get_text(self, w) -> str:
        parts = [w._head, w._rest, w._tail]
        version = getattr(w, "_version", "")
        if version:
            parts.append(f" {version}")
        return "".join(parts).strip()

    def set_text(self, w, value: str) -> bool:
        head, tail, version = w._head, w._tail, getattr(w, "_version", "")

        # 输入完整显示文本时，识别并保留版本号；没有版本号则清空它。
        base = value.strip()
        new_version = ""
        if version and base.endswith(version):
            base = base[: -len(version)].rstrip()
            new_version = version
        elif " " in base:
            import re as _re
            candidate, maybe_version = base.rsplit(" ", 1)
            # 严格匹配版本号：v 开头后跟数字，如 v1、v2.0、v1.2.3-beta
            if _re.match(r"^v\d+", maybe_version, _re.IGNORECASE):
                base, new_version = candidate, maybe_version

        head_len, tail_len = len(head), len(tail)
        if len(base) < head_len + tail_len:
            new_head, new_rest, new_tail = base, "", ""
        else:
            new_head = base[:head_len]
            new_tail = base[-tail_len:] if tail_len else ""
            end = len(base) - tail_len if tail_len else len(base)
            new_rest = base[head_len:end]

        w._head, w._rest, w._tail = (
            new_head, new_rest, new_tail
        )
        if hasattr(w, "_version") or new_version:
            w._version = new_version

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




def _custom_segment_style(w, field: str) -> dict[str, Any]:
    """Read best-effort per-segment style attributes exposed by custom widgets."""
    stem = field.lstrip("_")
    out: dict[str, Any] = {}

    def first_attr(names):
        for name in names:
            if hasattr(w, name):
                try:
                    return getattr(w, name)
                except Exception:
                    continue
        return None

    color = first_attr((f"{field}_color", f"{stem}_color", f"{field}Color", f"{stem}Color"))
    if color is not None:
        if isinstance(color, str):
            out["color"] = color
        else:
            value = _hex(color)
            if value:
                out["color"] = value

    font = first_attr((f"{field}_font", f"{stem}_font", f"{field}Font", f"{stem}Font"))
    if font is None:
        font = _safe(lambda: w.font())
    if font is not None:
        family = _safe(lambda: font.family(), "") or ""
        size = _safe(lambda: font.pointSizeF(), 0) or 0
        if size <= 0:
            size = _safe(lambda: font.pointSize(), 0) or 0
        if family:
            out["fontFamily"] = str(family)
        if size:
            out["fontSize"] = max(1, round(float(size)))
        out["bold"] = bool(_safe(lambda: font.bold(), False))
        out["italic"] = bool(_safe(lambda: font.italic(), False))
        out["underline"] = bool(_safe(lambda: font.underline(), False))
        out["strikeout"] = bool(_safe(lambda: font.strikeOut(), False))
    return out


def custom_text_segments(w) -> list[dict[str, Any]]:
    """Serialize custom-painted text fields using the same shape as richSegments."""
    for adapter in CUSTOM_TEXT_ADAPTERS:
        try:
            if not adapter.matches(w):
                continue
            fields = getattr(adapter, "SEGMENT_FIELDS", ())
            result: list[dict[str, Any]] = []
            for field in fields:
                value = getattr(w, field, None)
                if not isinstance(value, str) or not value:
                    continue
                item = {"index": len(result), "text": value, "_field": field}
                item.update(_custom_segment_style(w, field))
                item.setdefault("color", "")
                item.setdefault("fontFamily", "")
                item.setdefault("fontSize", 0)
                for key in ("bold", "italic", "underline", "strikeout"):
                    item.setdefault(key, False)
                result.append(item)
            return result
        except Exception:
            continue
    return []


def update_custom_text_segment(w, index: int, prop: str, value: str) -> bool:
    """Update one custom-painted text field or an exposed per-segment style."""
    segments = custom_text_segments(w)
    if index < 0 or index >= len(segments):
        raise IndexError(f"custom-text segment out of range: {index}")
    field = segments[index].get("_field")
    if not field:
        raise ValueError("custom text segment has no field mapping")
    if prop == "text":
        setattr(w, field, str(value))
    else:
        stem = str(field).lstrip("_")
        candidates = {
            "color": (f"{field}_color", f"{stem}_color", f"{field}Color", f"{stem}Color"),
            "fontFamily": (f"{field}_fontFamily", f"{stem}_fontFamily", f"{field}FontFamily", f"{stem}FontFamily"),
            "fontSize": (f"{field}_fontSize", f"{stem}_fontSize", f"{field}FontSize", f"{stem}FontSize"),
            "bold": (f"{field}_bold", f"{stem}_bold", f"{field}Bold", f"{stem}Bold"),
            "italic": (f"{field}_italic", f"{stem}_italic", f"{field}Italic", f"{stem}Italic"),
            "underline": (f"{field}_underline", f"{stem}_underline", f"{field}Underline", f"{stem}Underline"),
            "strikeout": (f"{field}_strikeout", f"{stem}_strikeout", f"{field}Strikeout", f"{stem}Strikeout"),
        }.get(prop, ())
        target = next((name for name in candidates if hasattr(w, name)), None)
        if target is None:
            raise ValueError(f"custom text segment does not expose {prop}")
        if prop == "fontSize":
            setattr(w, target, max(1, int(float(value))))
        elif prop in ("bold", "italic", "underline", "strikeout"):
            setattr(w, target, str(value).lower() in ("1", "true", "yes", "on"))
        else:
            setattr(w, target, str(value))
    for meth in ("updateGeometry", "update"):
        fn = getattr(w, meth, None)
        if callable(fn):
            fn()
    return True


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
    # 密码/掩码输入框：不回传明文（树界面与 %TEMP% JSON 都可能被旁观或留存）。
    # 注意 PyQt6 枚举不支持 int() 直转，必须取 .value。
    if hasattr(w, "echoMode"):
        try:
            em = getattr(w.echoMode(), "value", w.echoMode())
            if int(em) != 0:  # QLineEdit.EchoMode.Normal == 0
                return "••••"
        except Exception:
            pass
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
    if not text and _safe(lambda: w.isWindow()):
        text = _safe(lambda: w.windowTitle(), "") or ""
    if not text:
        text = _safe(lambda: w.objectName(), "") or ""
    # 富文本（如 HTML 拼出的艺术字 Logo）转纯文本，避免树里显示一堆 <span>
    return _plain_text(text).strip()


def _find_parent_layout(w):
    """返回 (直接管理 w 的布局, w 在该布局中的索引)。找不到返回 (None, -1)。"""
    parent = _safe(lambda: w.parentWidget())
    lay = _safe(lambda: parent.layout()) if parent is not None else None
    if lay is None:
        return None, -1

    def visit(l):
        try:
            count = l.count()
        except Exception:
            return None
        for i in range(count):
            it = l.itemAt(i)
            if it is None:
                continue
            if it.widget() is w:
                return (l, i)
            sub = it.layout()
            if sub is not None:
                r = visit(sub)
                if r is not None:
                    return r
        return None

    result = visit(lay)
    if result is None:
        return None, -1
    return result


def _is_in_layout(w) -> bool:
    """判断控件是否被父级布局管理（直接 setGeometry 会被布局顶回来）。"""
    lay, _ = _find_parent_layout(w)
    return lay is not None


def _is_user_custom_paint(w) -> bool:
    """判断是否为用户自定义的自绘控件。

    沿 MRO 找第一个在自身 __dict__ 中定义了 paintEvent 的类：
    - 若是 PyQt6 标准模块（QPushButton/QLineEdit 等自己就重写了 paintEvent），不算自绘；
    - 若是用户工程里的子类自己重写了 paintEvent，才算自绘。
    """
    cls = type(w)
    try:
        for base in cls.__mro__:
            if "paintEvent" in getattr(base, "__dict__", {}):
                return not getattr(base, "__module__", "").startswith("PyQt6")
    except Exception:
        pass
    return False


def serialize(w, source_records, pixmap_paths_direct: dict | None = None, pixmap_paths_from_icon: dict | None = None, widget_pixmap_paths: dict | None = None, icon_paths: dict | None = None, widget_icon_paths: dict | None = None) -> dict[str, Any]:
    """序列化单个控件（不含 children）。"""
    from PyQt6.QtGui import QPalette

    cls_name = type(w).__name__
    g = _safe(lambda: w.geometry())
    # 父级布局查询只做一次：inLayout 与 parentLayout 共用同一结果。
    # _find_parent_layout 要对父容器的整棵布局树做递归，按控件数量累计接近 O(n²)，
    # 而 dump 每 1~2 秒就可能跑一次，因此不做重复遍历。
    parent_layout, parent_index = _find_parent_layout(w)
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
        "inLayout": parent_layout is not None,
    }

    # 富文本原文（QLabel 用 HTML 拼艺术字/拼色时，保留原始 HTML 另存一栏）
    if hasattr(w, "text"):
        rt = _safe(lambda: w.text(), "") or ""
        if isinstance(rt, str) and _looks_rich(rt):
            node["richText"] = rt
            node["richSegments"] = rich_segments(rt)
    if "richSegments" not in node:
        custom_segments = custom_text_segments(w)
        if custom_segments:
            node["richSegments"] = [
                {k: v for k, v in item.items() if not k.startswith("_")}
                for item in custom_segments
            ]
            node["customTextSegments"] = True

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
    node["enabled"] = bool(_safe(lambda: w.isEnabled(), True))

    # 掩码输入框（密码等）：宿主据此禁用文本编辑，避免把占位掩码写回控件
    if hasattr(w, "echoMode"):
        em = _safe(lambda: getattr(w.echoMode(), "value", w.echoMode()))
        if em is not None:
            try:
                if int(em) != 0:
                    node["masked"] = True
            except Exception:
                pass

    # 数值控件当前值（QSpinBox/QDoubleSpinBox/QSlider/QScrollBar/QProgressBar/QDial 等）
    val = _safe(lambda: w.value())
    if val is not None and isinstance(val, (int, float)):
        node["value"] = val

    # 工具提示 / 占位符
    tt = _safe(lambda: w.toolTip(), "")
    if tt:
        node["toolTip"] = tt
    ph = _safe(lambda: w.placeholderText(), "")
    if ph:
        node["placeholderText"] = ph

    # 最小/最大尺寸
    mins = _safe(lambda: w.minimumSize())
    if mins is not None and (mins.width() > 0 or mins.height() > 0):
        node["minimumSize"] = {"w": mins.width(), "h": mins.height()}
    maxs = _safe(lambda: w.maximumSize())
    if maxs is not None and (maxs.width() < 16777215 or maxs.height() < 16777215):
        node["maximumSize"] = {"w": maxs.width(), "h": maxs.height()}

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
        # pointSize() 返回 -1 表示使用 pixelSize；都为 -1 时用 pointSizeF() 取实际渲染大小
        fsize = _safe(lambda: f.pointSize(), 0)
        if fsize == -1:
            fsize = _safe(lambda: f.pixelSize(), 0)
        if fsize == -1 or fsize == 0:
            fsize = _safe(lambda: round(f.pointSizeF()), 0)
        node["font"] = {
            "family": _safe(lambda: f.family(), ""),
            "size": fsize,
            "bold": bool(_safe(lambda: f.bold(), False)),
            "italic": bool(_safe(lambda: f.italic(), False)),
            "underline": bool(_safe(lambda: f.underline(), False)),
            "strikeout": bool(_safe(lambda: f.strikeOut(), False)),
        }
        # QLabel rich text uses inline CSS instead of the widget QFont. Expose
        # the effective first span style so the property editor shows real values.
        rich_css = _rich_style(node.get("richText", ""))
        if rich_css:
            family = rich_css.get("font-family")
            if family:
                node["font"]["family"] = family.strip(" '\"")
            size = rich_css.get("font-size", "")
            msize = __import__("re").search(r"[-+]?\d+(?:\.\d+)?", size)
            if msize:
                node["font"]["size"] = max(1, round(float(msize.group(0))))
            weight = rich_css.get("font-weight", "").lower()
            if weight:
                node["font"]["bold"] = weight in ("bold", "bolder") or (weight.isdigit() and int(weight) >= 600)
            if "font-style" in rich_css:
                node["font"]["italic"] = rich_css["font-style"].lower() in ("italic", "oblique")
            if "text-decoration" in rich_css:
                decoration = rich_css["text-decoration"].lower()
                node["font"]["underline"] = "underline" in decoration
                node["font"]["strikeout"] = "line-through" in decoration
    # 文字对齐（QLabel/QPushButton 等有 alignment 的控件）
    align = _safe(lambda: w.alignment())
    if align is not None:
        try:
            node["alignment"] = int(align)
        except Exception:
            pass
    pal = _safe(lambda: w.palette())
    if pal is not None:
        node["fg"] = _hex(_safe(lambda: pal.color(QPalette.ColorRole.WindowText)))
        node["bg"] = _hex(_safe(lambda: pal.color(QPalette.ColorRole.Window)))
    node["styleSheet"] = _safe(lambda: w.styleSheet(), "") or ""

    # 图片 / 图标（只读展示，运行时改图片路径走源码回写）
    pm = _safe(lambda: w.pixmap())
    if pm is not None and not pm.isNull():
        node["hasPixmap"] = True
        node["pixmapSize"] = {"w": pm.width(), "h": pm.height()}
        # 优先通过控件查（setPixmap 时记录的，最可靠）：同时用 _ptr 和 id
        p = None
        if widget_pixmap_paths:
            p = widget_pixmap_paths.get(_ptr(w)) or widget_pixmap_paths.get(id(w))
            if p:
                node["pixmapPathSource"] = "from_widget"
        if p is None and pixmap_paths_direct:
            p = pixmap_paths_direct.get(_ptr(pm)) or pixmap_paths_direct.get(id(pm))
            if p:
                node["pixmapPathSource"] = "direct"
        if p is None and pixmap_paths_from_icon:
            p = pixmap_paths_from_icon.get(_ptr(pm)) or pixmap_paths_from_icon.get(id(pm))
            if p:
                node["pixmapPathSource"] = "from_icon"
        if p is None:
            p = getattr(pm, "_qscope_path", None)
            if p:
                node["pixmapPathSource"] = "from_attr"
        if p:
            node["pixmapPath"] = p
    else:
        node["hasPixmap"] = False
    # scaledContents：图片是否自适应控件大小
    sc = _safe(lambda: w.scaledContents())
    if sc is not None:
        node["scaledContents"] = bool(sc)
    ic = _safe(lambda: w.icon())
    if ic is not None and not ic.isNull():
        node["hasIcon"] = True
        isz = _safe(lambda: w.iconSize())
        if isz is not None:
            node["iconSize"] = {"w": isz.width(), "h": isz.height()}
        # 图标路径：优先控件映射（setIcon 时记录，最可靠），再查 icon_paths
        ip = None
        if widget_icon_paths:
            ip = widget_icon_paths.get(_ptr(w)) or widget_icon_paths.get(id(w))
            if ip:
                node["iconPathSource"] = "from_widget"
        if ip is None and icon_paths:
            ip = icon_paths.get(_ptr(ic)) or icon_paths.get(id(ic))
            if ip:
                node["iconPathSource"] = "direct"
        if ip is None:
            ip = getattr(ic, "_qscope_path", None)
            if ip:
                node["iconPathSource"] = "from_attr"
        if ip:
            node["iconPath"] = ip
    else:
        node["hasIcon"] = False

    # 自绘控件：用户自定义子类自己重写了 paintEvent。
    # 注意：QPushButton/QLineEdit 等 Qt 标准控件本身也重写了 paintEvent，
    # 不能简单用「cls.paintEvent is not QWidget.paintEvent」判断，否则所有
    # 标准控件都会被误标为自绘。沿 MRO 找第一个定义 paintEvent 的类，
    # 若是 PyQt6 标准模块则不算用户自绘。
    node["isCustomPaint"] = _is_user_custom_paint(w)

    # SVG 文本：如果 text 是 <svg> 字符串，提取 stroke 颜色/宽度供回写
    txt = _safe(lambda: w.text(), "")
    if isinstance(txt, str) and txt.lstrip().startswith("<svg"):
        import re
        m = re.search(r'stroke="([^"]+)"', txt)
        if m:
            node["svgStroke"] = m.group(1)
        m2 = re.search(r'stroke-width="([^"]+)"', txt)
        if m2:
            node["svgStrokeWidth"] = m2.group(1)

    # 所属布局（本控件自己管理的子布局）
    lay = _safe(lambda: w.layout())
    if lay is not None:
        m = _safe(lambda: lay.contentsMargins())
        node["layout"] = {
            "type": type(lay).__name__,
            "margin": [m.left(), m.top(), m.right(), m.bottom()] if m else [0, 0, 0, 0],
            "spacing": _safe(lambda: lay.spacing(), 0),
        }

    # 父级布局参数（本控件被哪个布局管、边距/间距/拉伸）——复用上方已算出的结果
    if parent_layout is not None:
        pm = _safe(lambda: parent_layout.contentsMargins())
        stretch = _safe(lambda: parent_layout.stretch(parent_index), 0)
        node["parentLayout"] = {
            "type": type(parent_layout).__name__,
            "margin": [pm.left(), pm.top(), pm.right(), pm.bottom()] if pm else [0, 0, 0, 0],
            "spacing": _safe(lambda: parent_layout.spacing(), 0),
            "index": parent_index,
            "stretch": int(stretch or 0),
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


def menu_actions(w):
    """枚举 QMenu / QMenuBar 上的菜单项（QAction）。

    为什么要单独补这一层：**QAction 不是 QWidget**，child_widgets() 只认 QWidget，
    所以菜单在树里永远是「0 个子节点」——用户看不到菜单里到底有哪些项，
    而「这一项为什么是灰的 / 文案是不是选错了 / 有没有快捷键」恰恰是排查菜单问题的
    第一手信息。实测（2026-10-20）：弹出的 QMenu 能进树、能标 visible，
    但 children 恒为空，等于只看到一个空壳。

    设计约束：
    · 只对 QMenu / QMenuBar 枚举。任意 QWidget 都可能有 actions()（右键菜单用），
      全都摊出来会让树凭空多出大量噪音；真有需要再单独开一个开关。
    · 只读。QAction 不是控件，改不了运行时外观，也定位不到源码行，
      所以节点带 isAction=True，宿主据此显示只读面板、不发 SET/SELECT。
    · 子菜单本身是 QMenu（QWidget），会作为独立窗口出现在窗口列表里；
      这里给 hasSubmenu 标记，避免用户以为子菜单项"点不开"。
    """
    out = []
    try:
        if not (_safe(lambda: w.inherits("QMenu"), False)
                or _safe(lambda: w.inherits("QMenuBar"), False)):
            return out
    except Exception:
        return out

    for act in _safe(lambda: w.actions(), []) or []:
        try:
            text = act.text() or ""
            checkable = bool(act.isCheckable())
            out.append({
                "id": f"a{id(act):x}",
                "cls": "QAction",
                "role": "Action",
                "objectName": act.objectName() or "",
                "name": text,
                # 刻意恒为 True：QAction.isVisible() 反映的是「菜单此刻弹着没有」，
                # 菜单一收起就全变 False。若照实上报，宿主的「不显示隐藏元素」默认开关
                # 会把整个菜单的项全过滤掉 —— 而菜单绝大多数时间都是收起状态，
                # 等于这个能力在默认视图里根本看不见。菜单本身的显示/隐藏看窗口节点。
                "visible": True,
                "hidden": False,
                "enabled": bool(act.isEnabled()),
                "checked": bool(act.isChecked()) if checkable else None,
                "checkable": checkable,
                "separator": bool(act.isSeparator()),
                "shortcut": _safe(lambda: act.shortcut().toString(), "") or "",
                "hasSubmenu": _safe(lambda: act.menu() is not None, False),
                "isWindow": False,
                "isAction": True,
                "x": 0, "y": 0, "w": 0, "h": 0,
            })
        except Exception:
            continue   # 单个动作取不到就跳过，不能让整棵树挂掉
    return out


def build_windows(source_records: dict, pixmap_paths_direct: dict | None = None,
                  pixmap_paths_from_icon: dict | None = None,
                  widget_pixmap_paths: dict | None = None,
                  icon_paths: dict | None = None,
                  widget_icon_paths: dict | None = None,
                  exclude_ids: set[int] | None = None) -> dict[str, Any]:
    """枚举所有顶层窗口，递归序列化整棵树。"""
    from PyQt6.QtWidgets import QApplication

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
            node = serialize(w, source_records, pixmap_paths_direct, pixmap_paths_from_icon, widget_pixmap_paths, icon_paths, widget_icon_paths)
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
        # 菜单项不是控件，只能单独补：否则菜单在树里永远是空壳
        kids.extend(menu_actions(w))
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
                # 无源码位置、无 objectName、无标题 —— 数据保留，标记为 internal。
                # 用户自定义类的实例（__module__ 非 PyQt6）即使三无也保留可见，
                # 避免用户自己创建的无名顶层窗口被误隐藏。
                no_id = not (n.get("srcPath") or n.get("objectName") or n.get("windowTitle"))
                try:
                    user_cls = not type(top).__module__.startswith("PyQt6")
                except Exception:
                    user_cls = False
                n["internal"] = no_id and not user_cls
                # 浮层类（菜单/提示）恒报"可见"并打 transient 标记。
                # 原因：菜单 99% 时间是收起的，QAction.isVisible() 也跟着变 False；
                # 若照实上报 visible=False，宿主默认的「不显示隐藏元素」会把整棵菜单
                # 连同菜单项一起过滤掉，用户永远看不到这个能力。
                # 真正"已关闭/已销毁"的浮层由 runtime 的快照补回（节点带 snapshot=True）。
                if n.get("windowKind") in ("menu", "tooltip"):
                    n["visible"] = True
                    n["hidden"] = False
                    n["transient"] = True
                windows.append(n)

    # 窗口排序：主窗口在前，其次对话框，其余按标题
    order = {"main": 0, "dialog": 1, "menu": 2, "window": 3, "tooltip": 4}
    windows.sort(key=lambda n: (order.get(n.get("windowKind", "window"), 9), n.get("windowTitle", "")))
    return {"windows": windows, "count": total}
