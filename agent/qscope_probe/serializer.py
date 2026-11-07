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
#
# 这张表**不是全集**：查不到时 role_of() 会沿 MRO 往上找（见下方），
# 所以自定义子类（class MyButton(QPushButton)）与没收录的派生类都能落到已有角色。
# 表里放的是"精确到具体类才有意义"的那些，以及抽象基类（给 MRO 兜底用）。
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

    # ---- 日期时间 / 日历 ----
    # 这三个以前全是 Unknown（表头、日历、日期框在属性面板里被当"容器布局"处理）
    "QDateTimeEdit": "DateTime", "QDateEdit": "DateTime", "QTimeEdit": "DateTime",
    "QCalendarWidget": "Calendar", "QKeySequenceEdit": "Input",

    # ---- 容器 / 布局类 ----
    "QToolBox": "ToolBox",            # 折叠面板：以前误判成"输入表单"
    "QDialogButtonBox": "Group",
    "QMdiArea": "Mdi", "QMdiSubWindow": "MdiSub",

    # ---- 视图 / 表头 ----
    "QHeaderView": "Header",           # 表头段：以前 Unknown，表头文字拿不到
    "QColumnView": "Tree", "QUndoView": "List",
    "QGraphicsView": "Canvas", "QOpenGLWidget": "Canvas",
    "QWebEngineView": "Canvas", "QQuickWidget": "Canvas",
    "QPdfView": "Canvas", "QPrintPreviewWidget": "Canvas",
    "QVideoWidget": "Media",

    # ---- 对话框族（继承自 QDialog，走 MRO 也能命中，这里精确列出便于日志阅读）----
    "QProgressDialog": "Dialog", "QColorDialog": "Dialog", "QFontDialog": "Dialog",
    "QErrorMessage": "Dialog", "QWizardPage": "WizardPage", "QSplashScreen": "Window",

    # ---- 抽象基类：给 MRO 兜底（自定义子类的父类常是这些）----
    "QAbstractButton": "Button", "QAbstractSpinBox": "SpinBox",
    "QAbstractSlider": "Slider", "QAbstractItemView": "List",
    "QAbstractScrollArea": "Panel", "QSplitterHandle": "Splitter",
    "QSizeGrip": "Panel", "QRubberBand": "Panel", "QFocusFrame": "Panel",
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


def _qss_color(css: str, prop: str, object_name: str = "", type_name: str = "") -> str | None:
    """从控件 QSS 里取"常态"颜色声明（只认 #hex，取不到返回 None）。

    面板改颜色走的是 QSS（`_style_override`），但以前 `fg`/`bg` 只从调色板读——
    两边不是同一个来源，于是"改完文字颜色，下一帧面板又跳回原色"。

    解析规则（宁缺勿错，只认两类位置）：
    - 无选择器的顶层声明串（override 在控件没有样式表时的形态）；
    - 选择器含 `#objectName`（无 objectName 时为类型名）且**不含 :hover** 的规则块
      ——正是 `_apply_overrides` 生成的形态。
    刻意不认：用户自己写的其他规则块（override 在其后才生效，块里是旧值）、
    `:hover` / 滚动条子控件块（那是状态色，读成常态色会把面板搞错）。
    同一位置多条取最后一个（CSS 后者覆盖前者）。
    只认 #hex 也是刻意的：命名色/rgb() 解析不可靠，宁可不认也别显示错。
    """
    if not css:
        return None
    try:
        pattern = (r"(?<![-\w])color\s*:\s*(#[0-9a-fA-F]{6})"
                   if prop == "color"
                   else r"background-color\s*:\s*(#[0-9a-fA-F]{6})")
        safe = re.sub(r"[^A-Za-z0-9_-]", "_", object_name or "")
        own_selector = (("#" + safe) if safe else type_name or "")
        best: str | None = None
        # 按 } 分段：段内有 { 则前半是选择器、后半是声明体；无 { 则整段是顶层声明
        for chunk in css.split("}"):
            if "{" in chunk:
                selector, body = chunk.split("{", 1)
                if ":hover" in selector:
                    continue
                if own_selector and own_selector not in selector:
                    continue
            else:
                body = chunk
            for m in re.finditer(pattern, body):
                best = m.group(1).upper()
        return best
    except Exception:
        return None


def _safe(call, default=None):
    try:
        return call()
    except Exception:
        return default


def role_of(target) -> str:
    """控件（或类名）→ 归一化角色。

    两种入参：

    · 字符串类名：只做精确查表（保持历史行为，日志与测试里都在用）；
    · 控件实例：先精确查表，查不到就**沿 MRO 往上找**父类。

    为什么必须支持 MRO：以前只按精确类名匹配，导致两类控件全变 `Unknown`——
    用户自定义子类（`class MyButton(QPushButton)`）和没收录的标准派生类
    （`QDateTimeEdit` / `QHeaderView` / `QCalendarWidget` / `QToolBox` …）。
    Unknown 会连带把属性面板的段落、树的类别徽标一起带偏（`QToolBox` 被当成
    "输入表单"、`QCalendarWidget` 被当成"容器布局"），根因是这里只认全等。
    """
    if isinstance(target, str):
        return _ROLE_MAP.get(target, "Unknown")
    try:
        for base in type(target).__mro__:
            role = _ROLE_MAP.get(base.__name__)
            if role:
                return role
    except Exception:
        pass
    return "Unknown"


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


# 树标题只需要一小段：文本编辑器的内容可能有几十万字，全塞进 JSON
# 会让每次 dump 都变慢（1~2 秒一次），而树上 70 字就被截了。
_MAX_TEXT_LEN = 200


def _clip(t: str, limit: int = _MAX_TEXT_LEN) -> str:
    t = (t or "").strip()
    if len(t) <= limit:
        return t
    return t[:limit].rstrip() + "…"


def control_text(w) -> str:
    """按控件类型取"能代表它"的那段文字。

    以前这里只有 `hasattr(w, "text")`，于是取不到文字的全是一类：
    下拉框（值在 currentText）、文本域（内容在文档里）、分组框 / 菜单 / 向导页
    （标题在 title）、选项卡（页签在 tabText）、状态栏（在 currentMessage）、
    进度对话框（在 labelText）。它们在树里统统显示为空标题，用户没法区分
    "哪一个是哪个"，更没法核对"这个下拉选的是哪一项"。
    """
    # 下拉框：当前选中项
    ct = _safe(lambda: w.currentText(), "")
    if isinstance(ct, str) and ct.strip():
        return ct.strip()
    # 文本域：内容在文档里，text() 不存在
    tp = _safe(lambda: w.toPlainText(), "")
    if isinstance(tp, str) and tp.strip():
        return tp
    # 分组框 / 菜单 / 向导页：标题在 title()
    ti = _safe(lambda: w.title(), "")
    if isinstance(ti, str) and ti.strip():
        return ti.strip()
    # 选项卡 / 页签栏：当前页签文字
    cur = _safe(lambda: w.currentIndex(), None)
    if isinstance(cur, int) and cur >= 0:
        tt = _safe(lambda: w.tabText(cur), "")
        if isinstance(tt, str) and tt.strip():
            return tt.strip()
        # 折叠面板（QToolBox）的页名不叫 tabText，叫 itemText
        it = _safe(lambda: w.itemText(cur), "")
        if isinstance(it, str) and it.strip():
            return it.strip()
    # 状态栏：当前提示
    cm = _safe(lambda: w.currentMessage(), "")
    if isinstance(cm, str) and cm.strip():
        return cm.strip()
    # 进度对话框：正文（比窗口标题更贴近"它正在干嘛"）
    lt = _safe(lambda: w.labelText(), "")
    if isinstance(lt, str) and lt.strip():
        return lt.strip()
    # 菜单栏自己没有文字，价值在"它挂了哪几个菜单"
    acts = _safe(lambda: w.actions(), None)
    if acts:
        names = []
        for act in acts[:6]:
            t = _safe(lambda a=act: a.text(), "") or ""
            if t.strip():
                names.append(t.strip())
        if names:
            return "菜单栏：" + " / ".join(names)
    # 数值型显示（LCD / 滑块 / 旋钮 / 滚动条）：名字就是它现在的值
    val = _safe(lambda: w.value(), None)
    if isinstance(val, (int, float)) and not isinstance(val, bool):
        return f"{val:g}"
    # 数据类控件：本体给「一共多少」，具体内容在子节点里
    rows, cols = _safe(lambda: w.rowCount(), None), _safe(lambda: w.columnCount(), None)
    if isinstance(rows, int) and isinstance(cols, int) and rows >= 0 and cols >= 0:
        return f"{rows} 行 × {cols} 列"
    tops = _safe(lambda: w.topLevelItemCount(), None)
    if isinstance(tops, int):
        return f"共 {tops} 个顶层项"
    cnt = _safe(lambda: w.count(), None)
    if isinstance(cnt, int):
        # 表头段数（QHeaderView 有 orientation；"共 N 项"对它不准确）
        if _safe(lambda: w.orientation(), None) is not None:
            return f"共 {cnt} 段"
        if cnt > 0:
            return f"共 {cnt} 项"
    return ""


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
        text = control_text(w)
    if not text:
        text = custom_painted_text(w)
    if not text and _safe(lambda: w.isWindow()):
        text = _safe(lambda: w.windowTitle(), "") or ""
    if not text:
        text = _safe(lambda: w.objectName(), "") or ""
    # 富文本（如 HTML 拼出的艺术字 Logo）转纯文本，避免树里显示一堆 <span>
    return _clip(_plain_text(text))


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
        # 传实例而不是类名：自定义子类与未收录的派生类靠 MRO 兜底（见 role_of）
        "role": role_of(w),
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

    # 屏幕坐标：必须用控件自身的局部原点 (0,0) 去映射。
    # 以前传的是 geometry().topLeft()（**父坐标系**里的位置），而 mapToGlobal 期望的是
    # "控件内坐标"——于是同一个偏移被叠加了两次：只要控件不在父容器 (0,0)，
    # 报出来的屏幕位置就整体偏出去一个 (x, y)。
    # 影响面：面板「屏幕位置」一行一直显示错的；按坐标取景的功能（截图/拾取）会取偏。
    if g:
        try:
            from PyQt6.QtCore import QPoint
            tl = w.mapToGlobal(QPoint(0, 0))
            node["screenX"] = tl.x()
            node["screenY"] = tl.y()
        except Exception:
            pass

    # 顶层窗口附加信息
    if node["isWindow"]:
        node["windowKind"] = window_kind(w)
        node["windowTitle"] = _safe(lambda: w.windowTitle(), "") or ""
        # 窗口透明度回显（面板 0-100% 显示；非窗口不给这个键）
        op = _safe(lambda: w.windowOpacity())
        if op is not None:
            node["windowOpacity"] = round(op, 2)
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

    # 能不能改（宿主据此区分编辑器与只读行）
    #
    # 不是所有"有文字"的控件都能 setText：下拉框的当前项是 currentText、
    # 分组框是 setTitle、页签是 setTabText(i)、状态栏是 showMessage——
    # 这些改成编辑器就是"看着能改、一改就报错"的假入口。
    # 同理 QLCDNumber 有 value() 却没有 setValue。
    node["textEditable"] = callable(_safe(lambda: w.setText))
    node["valueEditable"] = callable(_safe(lambda: w.setValue))

    # 条数 / 当前页：数据类控件光有外壳不够，还要能回答"一共几条、现在停在第几个"
    cnt = _safe(lambda: w.count())
    if isinstance(cnt, int):
        node["itemCount"] = cnt
    ci = _safe(lambda: w.currentIndex())
    if isinstance(ci, int):
        node["currentIndex"] = ci
    rows = _safe(lambda: w.rowCount())
    if isinstance(rows, int):
        node["rowCount"] = rows
    cols = _safe(lambda: w.columnCount())
    if isinstance(cols, int):
        node["columnCount"] = cols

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
    css_now = _safe(lambda: w.styleSheet(), "") or ""
    if pal is not None:
        # QSS 优先（面板改颜色写的就是 QSS），否则回落调色板 —— 读写同源。
        # 传 objectName/类型名：只认我们自己 override 块里的声明，用户别的块和
        # :hover 块一律不认（见 _qss_color 文档）
        _oname = _safe(lambda: w.objectName(), "") or ""
        _tname = type(w).__name__
        node["fg"] = (_qss_color(css_now, "color", _oname, _tname)
                      or _hex(_safe(lambda: pal.color(QPalette.ColorRole.WindowText))))
        node["bg"] = (_qss_color(css_now, "background-color", _oname, _tname)
                      or _hex(_safe(lambda: pal.color(QPalette.ColorRole.Window))))
    node["styleSheet"] = css_now
    # 圆角当前值：从控件 QSS 里解析 border-radius（面板回显用；没有就留空）
    node["radius"] = _safe(
        lambda: re.search(r"border-radius\s*:\s*(\d+(?:\.\d+)?)px",
                          node["styleSheet"]).group(1), "") or ""
    # 悬浮态回显：从 QSS 的 :hover 规则块里提取 color / background-color
    def _parse_hover():
        m = re.search(r":hover\s*\{([^}]*)\}", node["styleSheet"])
        if not m:
            return "", ""
        body = m.group(1)
        c = re.search(r"(?<![-\w])color\s*:\s*([^;]+)", body)
        b = re.search(r"background-color\s*:\s*([^;]+)", body)
        return (c.group(1).strip() if c else "", b.group(1).strip() if b else "")
    hover_fg, hover_bg = _safe(lambda: _parse_hover(), ("", "")) or ("", "")
    node["hoverFg"] = hover_fg
    node["hoverBg"] = hover_bg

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
        # 不能在这里 import re：函数内任何位置的 import 都会把 re 变成局部名，
        # 上面的 :hover 解析（嵌套函数引用 re）就会变成“未绑定的自由变量”，
        # 静默失败 —— 表现为“悬浮色改了但面板回显一直是空”。模块顶部已有 import re。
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


# ---------------- 数据项（行 / 单元格 / 选项 / 页签 / 表头段） ----------------
#
# 与 menu_actions() 是同一类补丁：这些对象都**不是 QWidget**，child_widgets()
# 只认 QWidget，所以列表 / 表格 / 树 / 下拉 / 选项卡在树里只有一个外壳——
# 用户看不到"第三行那格写的是什么""这个下拉当前选的是哪一项""这个页签叫什么"，
# 而这几个问题恰恰是查数据类界面的第一手信息。
#
# 三条硬约束：
# · **只读**：数据项的写入在业务代码里（addItem / setItem / setText），不是控件
#   属性，现有 AST 回写链路（定位控件创建语句）对不上。节点带 isItem=True，
#   宿主据此给只读面板，不做"看着能改、保存不了"的假入口。
# · **限量**：表格每个单元格都是节点，1000×20 会把树和 JSON 一起撑爆。只取前
#   若干行/列/条，并把总量写进 itemNote，界面明确告知"只显示了一部分"。
# · **id 是拼的**：数据项不是 QObject，没有稳定对象地址（表格单元格尤其），
#   id 用「控件 id + 位置」保证树内唯一、跨 dump 稳定；因此不发 SELECT。
_DATA_LIMITS = {
    "list": 50, "combo": 50, "tree": 50, "tree_depth": 3,
    "table_rows": 20, "table_cols": 12, "table_inline_cols": 8,
    "tabs": 40, "header": 40, "cell_chars": 120,
}


def _item_node(w, key: str, cls: str, name: str, *,
               checked=None, selected=None, note: str = "") -> dict[str, Any]:
    node: dict[str, Any] = {
        "id": f"d{id(w):x}:{key}",
        "cls": cls,
        "role": "Item",
        "objectName": "",
        "name": _clip(str(name or "")),
        "x": 0, "y": 0, "w": 0, "h": 0,
        "visible": True, "hidden": False, "enabled": True,
        "isWindow": False,
        "isItem": True,
        "children": [],
        "childCount": 0,
    }
    if checked is not None:
        node["checked"] = bool(checked)
    if selected is not None:
        node["selected"] = bool(selected)
    if note:
        node["itemNote"] = note
    return node


def _item_checked(it) -> bool | None:
    """数据项的勾选态；不可勾选的项返回 None（不要凭空造一个 false）。"""
    if it is None:
        return None
    try:
        state = it.checkState()
        return getattr(state, "value", state) != 0
    except Exception:
        return None


def _list_item_node(w, it, key: str) -> dict[str, Any]:
    text = _safe(lambda: it.text(), "") or ""
    return _item_node(w, key, "QListWidgetItem", text or "（空）",
                      checked=_item_checked(it),
                      selected=bool(_safe(lambda: it.isSelected(), False)))


def _tree_item_node(w, it, key: str, depth: int) -> dict[str, Any]:
    text = _safe(lambda: it.text(0), "") or ""
    node = _item_node(w, key, "QTreeWidgetItem", text or "（空）",
                      checked=_item_checked(it),
                      selected=bool(_safe(lambda: it.isSelected(), False)))
    kids: list[dict[str, Any]] = []
    if depth < _DATA_LIMITS["tree_depth"]:
        count = _safe(lambda: it.childCount(), 0) or 0
        for i in range(min(count, _DATA_LIMITS["tree"])):
            child = _safe(lambda i=i: it.child(i))
            if child is not None:
                kids.append(_tree_item_node(w, child, f"{key}.{i}", depth + 1))
        if count > _DATA_LIMITS["tree"]:
            kids.append(_item_node(w, f"{key}.more", "QTreeWidgetItem",
                                   f"…共 {count} 个子项，仅显示前 {_DATA_LIMITS['tree']} 项",
                                   note="truncated"))
    node["children"] = kids
    node["childCount"] = len(kids)
    return node


def data_items(w) -> list[dict[str, Any]]:
    """枚举不是 QWidget 的数据项；不适用时返回空列表。"""
    from PyQt6.QtWidgets import (QComboBox, QHeaderView, QListWidget, QTableWidget,
                                 QTabBar, QTabWidget, QTreeWidget)

    out: list[dict[str, Any]] = []
    try:
        # 选项卡内部的 QTabBar 不再单列：页签由 QTabWidget 统一上报，
        # 否则同一组页签会在树里出现两遍（QTabBar 是它的内部子控件）。
        if isinstance(w, QTabBar):
            if isinstance(_safe(lambda: w.parentWidget()), QTabWidget):
                return out
    except Exception:
        return out

    try:
        if isinstance(w, QComboBox):
            count = _safe(lambda: w.count(), 0) or 0
            cur = _safe(lambda: w.currentIndex(), -1)
            for i in range(min(count, _DATA_LIMITS["combo"])):
                text = _safe(lambda i=i: w.itemText(i), "") or ""
                is_cur = i == cur
                out.append(_item_node(
                    w, f"c{i}", "QComboBoxItem",
                    f"{text}（当前）" if is_cur else text,
                    selected=is_cur))
            if count > _DATA_LIMITS["combo"]:
                out.append(_item_node(w, "c.more", "QComboBoxItem",
                                      f"…共 {count} 项，仅显示前 {_DATA_LIMITS['combo']} 项",
                                      note="truncated"))

        elif isinstance(w, QTabWidget):
            count = _safe(lambda: w.count(), 0) or 0
            cur = _safe(lambda: w.currentIndex(), -1)
            for i in range(min(count, _DATA_LIMITS["tabs"])):
                text = _safe(lambda i=i: w.tabText(i), "") or ""
                is_cur = i == cur
                out.append(_item_node(w, f"t{i}", "QTabText",
                                      f"{text}（当前页）" if is_cur else text,
                                      selected=is_cur))
            if count > _DATA_LIMITS["tabs"]:
                out.append(_item_node(w, "t.more", "QTabText",
                                      f"…共 {count} 个页签，仅显示前 {_DATA_LIMITS['tabs']} 个",
                                      note="truncated"))

        elif isinstance(w, QListWidget):
            count = _safe(lambda: w.count(), 0) or 0
            for i in range(min(count, _DATA_LIMITS["list"])):
                it = _safe(lambda i=i: w.item(i))
                if it is not None:
                    out.append(_list_item_node(w, it, f"l{i}"))
            if count > _DATA_LIMITS["list"]:
                out.append(_item_node(w, "l.more", "QListWidgetItem",
                                      f"…共 {count} 项，仅显示前 {_DATA_LIMITS['list']} 项",
                                      note="truncated"))

        elif isinstance(w, QTreeWidget):
            count = _safe(lambda: w.topLevelItemCount(), 0) or 0
            for i in range(min(count, _DATA_LIMITS["tree"])):
                it = _safe(lambda i=i: w.topLevelItem(i))
                if it is not None:
                    out.append(_tree_item_node(w, it, f"n{i}", 0))
            if count > _DATA_LIMITS["tree"]:
                out.append(_item_node(w, "n.more", "QTreeWidgetItem",
                                      f"…共 {count} 个顶层项，仅显示前 {_DATA_LIMITS['tree']} 个",
                                      note="truncated"))

        elif isinstance(w, QTableWidget):
            rows = _safe(lambda: w.rowCount(), 0) or 0
            cols = _safe(lambda: w.columnCount(), 0) or 0
            show_rows = min(rows, _DATA_LIMITS["table_rows"])
            show_cols = min(cols, _DATA_LIMITS["table_cols"])
            for r in range(show_rows):
                cells: list[str] = []
                for c in range(show_cols):
                    it = _safe(lambda r=r, c=c: w.item(r, c))
                    text = (_safe(lambda it=it: it.text(), "") or "").strip() if it else ""
                    if text:
                        cells.append(text)
                # 行标题就是"这一行写的是什么"——比逐格展开更好扫
                joined = " | ".join(cells)[:_DATA_LIMITS["cell_chars"]]
                row_node = _item_node(w, f"r{r}", "QTableRow",
                                      f"第 {r + 1} 行：" + (joined or "（空行）"))
                # 列不多时再展开单元格（否则节点数按行×列爆炸）
                if cols <= _DATA_LIMITS["table_inline_cols"]:
                    kids: list[dict[str, Any]] = []
                    for c in range(cols):
                        it = _safe(lambda r=r, c=c: w.item(r, c))
                        text = (_safe(lambda it=it: it.text(), "") or "").strip() if it else ""
                        if text:
                            kids.append(_item_node(w, f"r{r}c{c}", "QTableCell",
                                                   f"[{c + 1}] {text}"))
                    row_node["children"] = kids
                    row_node["childCount"] = len(kids)
                out.append(row_node)
            if rows > show_rows or cols > show_cols:
                out.append(_item_node(
                    w, "r.more", "QTableRow",
                    f"…共 {rows} 行 × {cols} 列，仅显示前 {show_rows} 行 × {show_cols} 列",
                    note="truncated"))

        elif isinstance(w, QHeaderView):
            model = _safe(lambda: w.model())
            orientation = _safe(lambda: w.orientation())
            count = _safe(lambda: w.count(), 0) or 0
            if model is not None and orientation is not None:
                for i in range(min(count, _DATA_LIMITS["header"])):
                    # role 0 == Qt.ItemDataRole.DisplayRole（省一次枚举导入）
                    text = _safe(lambda i=i: model.headerData(i, orientation, 0), "")
                    out.append(_item_node(w, f"h{i}", "QHeaderSection",
                                          str(text or "") or f"（第 {i + 1} 段无标题）"))
                if count > _DATA_LIMITS["header"]:
                    out.append(_item_node(w, "h.more", "QHeaderSection",
                                          f"…共 {count} 段，仅显示前 {_DATA_LIMITS['header']} 段",
                                          note="truncated"))
    except Exception:
        # 单个控件取不到就返回已有的，不能让整棵树挂掉
        return out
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


# Qt 自己创建的内部件（滚动区容器、分隔条手柄、焦点框…）：没有源码位置，
# objectName 是 Qt 自动命名的 `qt_` 前缀。它们以前会挤在树里——实测一个普通
# 表格会多出三个 `qt_scrollarea_*` 节点，对"不懂代码"的用户是纯噪声，
# 还会把真正的表头/滚动条埋掉。
#
# 判定刻意保守：必须**同时**满足"没有源码位置"和"确实是内部命名/内部类"。
# 只看"没有源码位置"会把 Designer 生成的 ui_*.py 整片误标成内部件（那类控件的
# 创建栈不在工程源码里），那比噪声更糟。
_INTERNAL_SUBCLASSES = {"QSplitterHandle", "QFocusFrame", "QRubberBand", "QSizeGrip",
                        "QScrollBar"}


def _mark_internal(node: dict[str, Any]) -> None:
    if node.get("internal") or node.get("srcPath"):
        return
    if node.get("isItem") or node.get("isAction"):
        return
    oname = node.get("objectName") or ""
    if oname.startswith("qt_") or node.get("cls") in _INTERNAL_SUBCLASSES:
        node["internal"] = True


def build_windows(source_records: dict, pixmap_paths_direct: dict | None = None,
                  pixmap_paths_from_icon: dict | None = None,
                  widget_pixmap_paths: dict | None = None,
                  icon_paths: dict | None = None,
                  widget_icon_paths: dict | None = None,
                  exclude_ids: set[int] | None = None,
                  thin_sink: list | None = None) -> dict[str, Any]:
    """枚举所有顶层窗口，递归序列化整棵树。

    thin_sink：传入一个 list 时，遍历过程中顺手把"薄元素"（宽或高 <=3px 的分隔线/
    边框）塞进去，供拾取时在 6px 邻域内优先命中。以前这一步是 dump 之后再跑一遍
    `findChildren` 全树扫描 —— 等于每帧序列化两趟；既然已经在遍历，一次收齐。
    """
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
        if thin_sink is not None:
            try:
                nw = node.get("w") or 0
                nh = node.get("h") or 0
                if node.get("visible") and nw > 0 and nh > 0 and (nw <= 3 or nh <= 3):
                    thin_sink.append(w)
            except Exception:
                pass
        kids: list[dict[str, Any]] = []
        for c in child_widgets(w):
            cn = walk(c, depth + 1)
            if cn is not None:
                _mark_internal(cn)
                kids.append(cn)
        # 菜单项（QAction）与数据项（列表行 / 表格单元格 / 下拉选项 / 页签 / 表头段）
        # 都不是 QWidget，只能单独补：否则这些控件在树里永远是空壳。
        kids.extend(menu_actions(w))
        kids.extend(data_items(w))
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
