# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""回写对抗性测试：不只看语法，而是执行回写后的源码，验证「用户看到的改动」真的落地。

为什么需要这个：现有回归只断言「edit 生成成功 / 落盘后能 py_compile」，但能编译不等于
语义正确——比如 setStyleSheet 被覆盖、样式加到错误的对象、生成不该有的关键字参数
（运行时 TypeError）。这里用桩控件执行回写结果，直接检查最终生效状态。

用法：python tests/test_writeback_adversarial.py
"""
from __future__ import annotations

import ast
import os
import sys
import tempfile
import traceback

sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "..", "agent"))
from qscope_probe import source_patch as sp  # noqa: E402

PASS = []
FAIL = []


def check(name: str, ok: bool, detail: str = "") -> None:
    (PASS if ok else FAIL).append(name)
    print(f"  [{'OK' if ok else 'FAIL'}] {name}" + ("" if ok else f"：{detail}"))


# ---------------- 桩控件：执行回写后的源码并记录最终状态 ----------------

class _StubMeta(type):
    def __init__(cls, name, bases, ns):
        super().__init__(name, bases, ns)
        cls.instances = []


class Stub(metaclass=_StubMeta):
    def __init__(self, *a, **k):
        type(self).instances.append(self)
        self.text = ""
        self.style = ""
        self.props = {}
        self.geo = (0, 0, 0, 0)
        self.parent = k.get("parent")
        self.children = []
        for key, val in k.items():
            self.props[key] = val
        if a and isinstance(a[0], str):
            self.text = a[0]
        if a and hasattr(a[0], "addWidget"):        # 传入的是布局
            a[0].addWidget(self)

    # 通用记录
    def _set(self, key, val):
        self.props[key] = val

    def setText(self, v): self.text = v
    def setStyleSheet(self, v): self.style = v
    def setWindowTitle(self, v): self._set("windowTitle", v)
    def setEnabled(self, v): self._set("enabled", v)
    def setToolTip(self, v): self._set("toolTip", v)
    def setPlaceholderText(self, v): self._set("placeholderText", v)
    def setChecked(self, v): self._set("checked", v)
    def setValue(self, v): self._set("value", v)
    def setMinimumWidth(self, v): self._set("minimumWidth", v)
    def setMinimumHeight(self, v): self._set("minimumHeight", v)
    def setMaximumWidth(self, v): self._set("maximumWidth", v)
    def setMaximumHeight(self, v): self._set("maximumHeight", v)
    def setAlignment(self, v): self._set("alignment", v)
    def setScaledContents(self, v): self._set("scaledContents", v)
    def setVisible(self, v): self._set("visible", v)
    def setHidden(self, v): self._set("hidden", v)
    def setPixmap(self, v): self._set("pixmap", v)
    def setIcon(self, v): self._set("icon", v)
    def move(self, x, y): self.geo = (x, y, self.geo[2], self.geo[3])
    def resize(self, w, h): self.geo = (self.geo[0], self.geo[1], w, h)
    def setGeometry(self, x, y=None, w=None, h=None):
        if w is None:
            self.geo = (x.x(), x.y(), x.width(), x.height())
        else:
            self.geo = (x, y, w, h)

    # 容器/布局相关
    def addWidget(self, *a, **k): pass
    def setContentsMargins(self, *a): self._set("margins", a)
    def setSpacing(self, v): self._set("spacing", v)
    def stretch(self, i): return self._stretch or 0
    def contentsMargins(self): return Margins()
    def layout(self): return None
    def setLayout(self, l): pass
    def show(self): pass
    def setFixedSize(self, *a): self._set("fixedSize", a)


class Margins:
    def left(self): return 0
    def top(self): return 0
    def right(self): return 0
    def bottom(self): return 0


class Layout(Stub):
    def __init__(self, *a, **k):
        type(self).instances.append(self)
        self.text = ""; self.style = ""; self.props = {}
        self.geo = (0, 0, 0, 0); self.parent = None; self.children = []
        self.margins = None; self.spacing = None; self._stretch = 0
    def addWidget(self, w, *a, **k):
        self.children.append(w)
        if "stretch" in k:
            self._stretch = k["stretch"]
        # 记录额外参数，便于检查是否生成了非法关键字
        if a:
            self._extra_args = a
    def addStretch(self, *a): pass
    def setSpacing(self, v): self.spacing = v
    def setContentsMargins(self, l, t, r, b): self.margins = (l, t, r, b)


class QLabel(Stub): pass
class QPushButton(Stub): pass
class QWidget(Stub): pass
class QLineEdit(Stub): pass
class MainWin(Stub):
    def __init__(self, *a, **k):
        Stub.__init__(self, *a, **k)
        self.central = None
        self._vlay = None
    def setCentralWidget(self, w): self.central = w
    def setMenuBar(self, m): pass


class VBoxLayout(Layout): pass
class HBoxLayout(Layout): pass
class GridLayout(Layout): pass


class QIcon:
    def __init__(self, *a): self.path = a[0] if a else None


class QPixmap:
    def __init__(self, *a): self.path = a[0] if a else None
    def isNull(self): return False
    def scaled(self, *a, **k): return self


class Qt:
    class AlignmentFlag:
        def __init__(self, v): self.v = v
    class Orientation:
        Horizontal = "H"


def _install_stub_pyqt() -> None:
    """把 PyQt6 替换成桩模块。

    被测源码里有 `from PyQt6.QtWidgets import QLabel`，如果不拦截就会 import 真的
    PyQt6 —— 在没有 QApplication 的情况下构造 QWidget 会触发 Qt 的 qFatal 直接
    终止进程（表现为「无输出 + 异常退出码」，非常难排查）。这里在 exec 之前把
    PyQt6 系列模块塞进 sys.modules，让被测源码拿到桩控件。
    """
    import types

    if "PyQt6" in sys.modules and getattr(sys.modules["PyQt6"], "_qscope_stub", False):
        return

    qt_widgets = types.ModuleType("PyQt6.QtWidgets")
    qt_gui = types.ModuleType("PyQt6.QtGui")
    qt_core = types.ModuleType("PyQt6.QtCore")

    for name in ("QLabel", "QPushButton", "QWidget", "QLineEdit", "QMainWindow",
                 "QVBoxLayout", "QHBoxLayout", "QGridLayout", "QApplication"):
        setattr(qt_widgets, name, {
            "QMainWindow": MainWin,
            "QVBoxLayout": VBoxLayout,
            "QHBoxLayout": HBoxLayout,
            "QGridLayout": GridLayout,
        }.get(name, globals().get(name, Stub)))
    for name in ("QIcon", "QPixmap"):
        setattr(qt_gui, name, globals()[name])
    qt_core.Qt = Qt

    pkg = types.ModuleType("PyQt6")
    pkg._qscope_stub = True          # type: ignore[attr-defined]
    pkg.QtWidgets = qt_widgets       # type: ignore[attr-defined]
    pkg.QtGui = qt_gui               # type: ignore[attr-defined]
    pkg.QtCore = qt_core             # type: ignore[attr-defined]
    sys.modules["PyQt6"] = pkg
    sys.modules["PyQt6.QtWidgets"] = qt_widgets
    sys.modules["PyQt6.QtGui"] = qt_gui
    sys.modules["PyQt6.QtCore"] = qt_core


def exec_source(src: str, fname: str = "<wb>") -> dict:
    """执行源码，返回命名空间（含桩控件的最终状态）。"""
    _install_stub_pyqt()
    for cls in (QLabel, QPushButton, QWidget, QLineEdit, MainWin):
        cls.instances = []
    ns: dict = {}
    exec(compile(src, fname, "exec"), ns)
    return ns


def write_tmp(src: str, encoding: str = "utf-8") -> str:
    fd, path = tempfile.mkstemp(suffix=".py")
    os.close(fd)
    with open(path, "wb") as f:
        f.write(src.encode(encoding))
    return path


def apply_and_read(path: str, patch: dict) -> str:
    ok, msg = sp.apply_patch(patch)
    if not ok:
        raise AssertionError("落盘失败：" + msg)
    with open(path, "rb") as f:
        raw = f.read()
    if raw.startswith(b"\xef\xbb\xbf"):
        raw = raw[3:]
    for enc in ("utf-8", "gb18030"):
        try:
            return raw.decode(enc)
        except UnicodeDecodeError:
            continue
    return raw.decode("latin-1")


def cur(**kw) -> dict:
    """构造 current 字典（默认值 + 覆盖）。"""
    base = {"text": "", "x": 0, "y": 0, "w": 100, "h": 30, "inLayout": False,
            "userChanges": {}}
    uc = kw.pop("userChanges", {})
    base.update(kw)
    base["userChanges"] = uc
    return base


# ==================== 场景 ====================

def s01_single_line_text():
    print("\n--- S01 单行创建 + 改文本（语义校验）---")
    src = 'from PyQt6.QtWidgets import QLabel\ntitle = QLabel("旧标题")\n'
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 2, cur(text="新标题", userChanges={"text": "新标题"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        ns = exec_source(out)
        check("单行文本回写后语法正确", True)
        check("单行文本回写后取值正确", ns["title"].text == "新标题",
              f"实际 {ns['title'].text!r}")
        check("源码保留原变量名", "title" in ns)
    finally:
        os.unlink(p)


def s02_multiline_text():
    print("\n--- S02 多行创建 + 改文本 ---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'title = QLabel(\n'
           '    "旧标题"\n'
           ')\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 2, cur(text="新标题", userChanges={"text": "新标题"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        ns = exec_source(out)
        check("多行创建改文本后取值正确", ns["title"].text == "新标题",
              f"实际 {ns['title'].text!r}")
    finally:
        os.unlink(p)


def s03_settext_line():
    print("\n--- S03 setText 单独一行 ---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'title = QLabel()\n'
           'title.setText("旧")\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 2, cur(text="新", userChanges={"text": "新"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        ns = exec_source(out)
        check("setText 行回写后取值正确", ns["title"].text == "新",
              f"实际 {ns['title'].text!r}")
    finally:
        os.unlink(p)


def s04_new_stylesheet_indent():
    print("\n--- S04 无 setStyleSheet 时新增样式行（类方法内缩进）---")
    src = ('from PyQt6.QtWidgets import QLabel, QWidget\n'
           '\n'
           '\n'
           'class Panel(QWidget):\n'
           '    def __init__(self, parent=None):\n'
           '        super().__init__(parent)\n'
           '        self.tag = QLabel("T", self)\n'
           '\n'
           '    def other(self):\n'
           '        return 1\n')
    p = write_tmp(src)
    try:
        current = cur(text="T", userChanges={"fg": "#FF0000"})
        # 创建行是第 7 行
        patch = sp.build_patch(object(), p, 7, current)
        out = apply_and_read(p, patch)
        ast.parse(out)
        check("新增样式行后语法正确（缩进落到方法体内）", True)
        # 新增行必须在 __init__ 里、缩进为 8 空格
        inserted = [ln for ln in out.split("\n") if "setStyleSheet" in ln]
        check("新增 setStyleSheet 缩进与创建行一致",
              bool(inserted) and inserted[0].startswith("        self.tag.setStyleSheet"),
              f"实际 {inserted!r}")
        check("新样式值包含目标颜色", bool(inserted) and "#FF0000" in inserted[0],
              f"实际 {inserted!r}")
    finally:
        os.unlink(p)


def s05_append_to_existing_qss():
    print("\n--- S05 已有 setStyleSheet 追加 CSS（两个属性都要生效）---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'tag = QLabel("T")\n'
           'tag.setStyleSheet("color: #111111;")\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 2, cur(text="T", userChanges={"fg": "#FF3296"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        ns = exec_source(out)
        css = ns["tag"].style
        check("追加后样式语法正确", True)
        check("新颜色写入样式", "color: #FF3296" in css or "color:#FF3296" in css,
              f"实际 {css!r}")
        check("未产生重复的 color 声明", css.lower().count("color:") == 1,
              f"实际 {css!r}")
    finally:
        os.unlink(p)


def s06_fg_and_stylesheet_same_widget():
    print("\n--- S06 同一控件既改文字颜色又手改 QSS（重叠风险）---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'tag = QLabel("T")\n'
           'tag.setStyleSheet("color: #111111;")\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 2, cur(
            text="T", userChanges={"fg": "#FF3296", "styleSheet": "color: #00FF00;"}))
        edits = patch["edits"]
        overlap = False
        for i in range(len(edits)):
            for j in range(i + 1, len(edits)):
                a, b = edits[i], edits[j]
                if a.get("insertAfter") or a.get("insertBefore") or \
                   b.get("insertAfter") or b.get("insertBefore"):
                    continue
                ae = a.get("endLine", a["line"]); be = b.get("endLine", b["line"])
                if not (ae < b["line"] or a["line"] > be):
                    overlap = True
        check("同控件重叠编辑已被消除（不会静默双替换）", not overlap,
              f"edits={[(e['note'], e['line']) for e in edits]}")
        out = apply_and_read(p, patch)
        ast.parse(out)
        check("合并后语法正确", True)
        ns = exec_source(out)
        check("最终样式为用户手改值（未被派生 CSS 追加污染）",
              ns["tag"].style == "color: #00FF00;", f"实际 {ns['tag'].style!r}")
        check("给出了「样式由样式表统一回写」的提示",
              any("样式表" in s for s in patch["skipped"]),
              f"skipped={patch['skipped']}")
    finally:
        os.unlink(p)


def s07_two_widgets_same_line():
    print("\n--- S07 同一行两个控件都改文本（跨控件同行）---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'a = QLabel("A"); b = QLabel("B")\n')
    p = write_tmp(src)
    try:
        pa = sp.build_patch(object(), p, 2, cur(text="AA", userChanges={"text": "AA"}))
        pb = sp.build_patch(object(), p, 2, cur(text="BB", userChanges={"text": "BB"}))
        edits = pa["edits"] + pb["edits"]
        check("同行创建无法安全区分时不生成编辑并明确 skipped",
              not edits and pa["skipped"] and pb["skipped"],
              f"edits={edits!r}; skipped={pa['skipped']!r}/{pb['skipped']!r}")
    finally:
        os.unlink(p)


def s08_stretch_on_grid_layout():
    print("\n--- S08 布局类型与 stretch 参数（网格布局必须拒绝）---")
    # A) QGridLayout：addWidget 不接受 stretch，必须跳过而不是生成非法关键字
    src = ('from PyQt6.QtWidgets import QGridLayout, QLabel, QWidget\n'
           'w = QWidget()\n'
           'grid = QGridLayout(w)\n'
           'cell = QLabel("c", w)\n'
           'grid.addWidget(cell, 0, 0)\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 4, cur(
            text="c", inLayout=True, parentLayoutType="QGridLayout",
            layoutSpacing=12, layoutMargin=[4, 4, 4, 4],
            userChanges={"stretch": "3", "spacing": "12"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        add_line = [ln for ln in out.split("\n") if "addWidget" in ln]
        check("QGridLayout 未生成非法 stretch 关键字", not any("stretch=" in ln for ln in add_line),
              f"生成了 {add_line!r}")
        check("QGridLayout 给出了跳过提示",
              any("拉伸" in s for s in patch["skipped"]), f"skipped={patch['skipped']}")
        ns = exec_source(out)
        check("生成代码可被 GridLayout 接受", ns["grid"].spacing == 12,
              f"spacing={ns['grid'].spacing}")
    finally:
        os.unlink(p)

    # B) 布局类型未知 + 多实参 addWidget（该形态只可能是网格/堆叠）→ 同样拒绝
    src2 = ('from PyQt6.QtWidgets import QLabel, QWidget\n'
            'w = QWidget()\n'
            'cell = QLabel("c", w)\n'
            'grid.addWidget(cell, 0, 0)\n')
    p2 = write_tmp(src2)
    try:
        patch2 = sp.build_patch(object(), p2, 3, cur(
            text="c", inLayout=True, userChanges={"stretch": "2"}))
        out2 = apply_and_read(p2, patch2)
        check("类型未知但 addWidget 多实参时也拒绝 stretch",
              not any("stretch=" in ln for ln in out2.split("\n")),
              f"实际 {out2!r}")
    finally:
        os.unlink(p2)

    # C) QHBoxLayout：stretch 是合法参数，必须照常写入
    src3 = ('from PyQt6.QtWidgets import QHBoxLayout, QLabel, QWidget\n'
            'w = QWidget()\n'
            'row = QHBoxLayout(w)\n'
            'cell = QLabel("c", w)\n'
            'row.addWidget(cell)\n')
    p3 = write_tmp(src3)
    try:
        patch3 = sp.build_patch(object(), p3, 4, cur(
            text="c", inLayout=True, parentLayoutType="QHBoxLayout",
            userChanges={"stretch": "3"}))
        out3 = apply_and_read(p3, patch3)
        ast.parse(out3)
        add3 = [ln for ln in out3.split("\n") if "addWidget" in ln]
        check("QHBoxLayout 的 stretch 正常写入", any("stretch=3" in ln for ln in add3),
              f"实际 {add3!r}")
        ns3 = exec_source(out3)
        check("盒式布局 stretch 生效", ns3["row"]._stretch == 3,
              f"实际 {ns3['row']._stretch}")
    finally:
        os.unlink(p3)


def s09_widget_in_loop():
    print("\n--- S09 循环内创建的控件 ---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'for i in range(3):\n'
           '    item = QLabel("item")\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 3, cur(text="changed", userChanges={"text": "changed"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        check("循环内创建也能生成单点改动", len(patch["edits"]) >= 1,
              f"edits={patch['edits']}")
        check("循环体缩进保持", "\n    item = QLabel('changed')" in out
              or '\n    item = QLabel("changed")' in out, f"实际 {out!r}")
    finally:
        os.unlink(p)


def s10_factory_created():
    print("\n--- S10 工厂函数创建（无 widget_path，应进 skipped 而非乱写）---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'def make():\n'
           '    return QLabel("x")\n'
           'btn = make()\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 4, cur(
            text="y", userChanges={"text": "y", "fg": "#123456"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        check("工厂创建：源码未被写坏", "btn = make()" in out, f"实际 {out!r}")
        check("工厂创建：给出了 skipped 提示", len(patch["skipped"]) > 0,
              f"skipped={patch['skipped']}")
    finally:
        os.unlink(p)


def s11_gb18030_encoding():
    print("\n--- S11 GB18030 编码文件回写 ---")
    src = 'from PyQt6.QtWidgets import QLabel\ntitle = QLabel("旧标题")\n'
    p = write_tmp(src, encoding="gb18030")
    try:
        patch = sp.build_patch(object(), p, 2, cur(text="新标题", userChanges={"text": "新标题"}))
        out = apply_and_read(p, patch)
        with open(p, "rb") as f:
            raw = f.read()
        decodable_gb = True
        try:
            raw.decode("gb18030")
        except UnicodeDecodeError:
            decodable_gb = False
        check("GB18030 文件仍可用 GB18030 解码（编码未被改成 UTF-8）", decodable_gb)
        check("GB18030 中文正确回写", "新标题" in out, f"实际 {out!r}")
        check("GB18030 未写坏语法", (ast.parse(out) is not None))
    finally:
        os.unlink(p)


def s12_utf8_bom():
    print("\n--- S12 UTF-8 BOM 文件回写 ---")
    src = 'from PyQt6.QtWidgets import QLabel\ntitle = QLabel("旧")\n'
    p = write_tmp(src, encoding="utf-8-sig")
    try:
        patch = sp.build_patch(object(), p, 2, cur(text="新", userChanges={"text": "新"}))
        sp.apply_patch(patch)
        with open(p, "rb") as f:
            raw = f.read()
        check("BOM 被保留", raw.startswith(b"\xef\xbb\xbf"), f"前 4 字节 {raw[:4]!r}")
        check("BOM 文件内容正确", "新" in raw.decode("utf-8-sig"))
    finally:
        os.unlink(p)


def s13_unicode_beyond_encoding():
    print("\n--- S13 编码回退到 latin-1 时写入中文（静默替换风险）---")
    # 既不是 UTF-8 也不是 GB18030 的字节序列才会落到 latin-1 兜底
    raw = b'from PyQt6.QtWidgets import QLabel\ntitle = QLabel("\xe4\xb8\xad")\n'
    # 上面是合法 UTF-8，这里构造一个 latin-1 兜底文件：0xFF 单独出现
    raw = b'# \xff\xfe legacy\nfrom PyQt6.QtWidgets import QLabel\ntitle = QLabel("old")\n'
    fd, p = tempfile.mkstemp(suffix=".py")
    os.close(fd)
    with open(p, "wb") as f:
        f.write(raw)
    try:
        patch = sp.build_patch(object(), p, 3, cur(text="新标题", userChanges={"text": "新标题"}))
        ok, msg = sp.apply_patch(patch)
        check("latin-1 兜底文件仍能落盘", ok, msg)
        if ok:
            with open(p, "rb") as f:
                out_bytes = f.read()
            try:
                out = out_bytes.decode("latin-1")
            except UnicodeDecodeError:
                out = ""
            lost = "新标题" not in out
            # 这是已知边界：非 UTF-8/GB18030 的文件无法表达中文。
            # 关键是有没有「静默」——当前实现会写进去但字符变成 ?，且不提示。
            print(f"       中文是否存活：{'否（被替换为 ?）' if lost else '是'}")
            print(f"       是否给出提示：{'否 —— 静默降级' if lost else '不适用'}")
            check("（已知边界）latin-1 文件的非 ASCII 改动会静默降级为 ?", lost,
                  "中文居然存活了，说明编码判定与预期不同")
    finally:
        os.unlink(p)


def s14_insert_order():
    print("\n--- S14 多处新增行的最终顺序 ---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'tag = QLabel("T")\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 2, cur(
            text="T"[:1],
            userChanges={"fg": "#FF0000", "toolTip": "tip", "minimumWidth": "50",
                         "visible": "1", "alignment": "132", "scaledContents": "1"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        body = out.split("\n")[2:]
        order = [ln.strip().split("(")[0] for ln in body if ln.strip()]
        check("多处新增行语法正确", True)
        print(f"       生成顺序：{order}")
        # setStyleSheet 必须在使用前定义？这些互不依赖；但样式表出现两次会互相覆盖
        ss = [ln for ln in body if "setStyleSheet" in ln]
        check("未生成两条互相覆盖的 setStyleSheet", len(ss) <= 1, f"{ss!r}")
    finally:
        os.unlink(p)


def s15_absolute_geometry():
    print("\n--- S15 绝对定位控件 move/resize 回写 ---")
    src = ('from PyQt6.QtWidgets import QWidget, QLabel\n'
           'panel = QWidget()\n'
           'tag = QLabel("T", panel)\n'
           'tag.move(10, 20)\n'
           'tag.resize(80, 24)\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 3, cur(
            text="T", x=50, y=60, w=120, h=40, inLayout=False,
            userChanges={"x": "50", "y": "60", "w": "120", "h": "40"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        ns = exec_source(out)
        check("move/resize 回写后几何值正确", ns["tag"].geo == (50, 60, 120, 40),
              f"实际 {ns['tag'].geo}")
    finally:
        os.unlink(p)


def s16_nested_attr_path():
    print("\n--- S16 嵌套属性名 self.panel.btn ---")
    src = ('from PyQt6.QtWidgets import QLabel, QWidget\n'
           'class P(QWidget):\n'
           '    def __init__(self):\n'
           '        super().__init__()\n'
           '        self.panel = self\n'
           '        self.btn = QLabel("x")\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 6, cur(
            text="y", userChanges={"text": "y", "fg": "#00AA00"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        check("嵌套属性名：只改到目标控件", "QLabel('y')" in out or 'QLabel("y")' in out,
              f"实际 {out!r}")
        check("嵌套属性名：样式行用 self.btn", "self.btn.setStyleSheet" in out,
              f"实际 {out!r}")
    finally:
        os.unlink(p)


def s17_apply_twice():
    print("\n--- S17 同一补丁二次落盘（写前校验）---")
    src = 'from PyQt6.QtWidgets import QLabel\ntitle = QLabel("旧")\n'
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 2, cur(text="新", userChanges={"text": "新"}))
        ok1, _ = sp.apply_patch(patch)
        ok2, msg2 = sp.apply_patch(patch)
        check("首次落盘成功", ok1)
        check("二次落盘被拒绝", not ok2, f"msg={msg2}")
        with open(p, "rb") as f:
            out = f.read().decode("utf-8")
        check("二次拒绝后文件保持首次结果", out.count("新") == 1, f"实际 {out!r}")
    finally:
        os.unlink(p)


def s18_svg_only_change_must_not_touch_text():
    print("\n--- S18 只改 SVG 描边：不得顺带改写 setText 文本（同区间重叠）---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'a = QLabel("x")\n'
           "a.setText('<svg stroke=\"#111111\" stroke-width=\"1\"><rect/></svg>')\n"
           'b = QLabel("y")\n'
           "b.setText('<svg stroke=\"#222222\" stroke-width=\"2\"><rect/></svg>')\n")
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 4, cur(
            text="y", userChanges={"svgStroke": "#FF0000"}))
        notes = [e["note"] for e in patch["edits"]]
        check("只改 svgStroke 时只生成 SVG 相关编辑（不再混入文本编辑）",
              len(patch["edits"]) == 1 and "SVG" in notes[0], f"notes={notes}")
        out = apply_and_read(p, patch)
        ast.parse(out)
        check("回写结果语法正确", True)
        check("目标控件描边已改", 'stroke="#FF0000"' in out, f"实际 {out!r}")
        check("同文件其它控件的 SVG 未被误改",
              'stroke="#111111"' in out and 'stroke="#222222"' not in out, f"实际 {out!r}")
    finally:
        os.unlink(p)


def s19_color_only_must_not_rewrite_text():
    print("\n--- S19 只改颜色：不得把运行时文本覆盖回源码 ---")
    # 源码字面量与运行时文本不同（典型：状态标签被程序改过字）
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'status = QLabel("就绪")\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 2, cur(
            text="已就绪", userChanges={"fg": "#00AA00"}))
        out = apply_and_read(p, patch)
        ast.parse(out)
        check("只改颜色时源码文本字面量保持不变", '"就绪"' in out or "'就绪'" in out,
              f"实际 {out!r}")
        check("只改颜色时确实写入了颜色", "#00AA00" in out, f"实际 {out!r}")
    finally:
        os.unlink(p)


def s20_safety_net_never_writes_broken_source():
    print("\n--- S20 兜底闸门：构造出会写坏源码的编辑时必须拒绝落盘 ---")
    src = 'from PyQt6.QtWidgets import QLabel\ntag = QLabel("T")\n'
    p = write_tmp(src)
    try:
        # 人为构造一条会把源码写坏的编辑（等价于列偏移算错的情形）
        bad = {"file": p, "edits": [{
            "line": 2, "old": 'tag = QLabel("T")',
            "new": 'tag = QLabel("T"', "note": "人为破坏",
        }], "_encoding": "utf-8"}
        ok, msg = sp.apply_patch(bad)
        check("语法错误的回写结果被拒绝", not ok, f"msg={msg}")
        check("拒绝时给出明确原因", "语法错误" in msg, f"msg={msg}")
        with open(p, encoding="utf-8") as f:
            after = f.read()
        check("被拒绝后原文件未被修改", after == src, f"实际 {after!r}")
    finally:
        os.unlink(p)


def s21_backup_before_write():
    print("\n--- S21 落盘前备份：改错了能拿回原件 ---")
    import glob
    import shutil as _sh

    root = sp._backup_root()
    before = set(glob.glob(os.path.join(root, "*"))) if os.path.isdir(root) else set()

    orig = 'from PyQt6.QtWidgets import QLabel\ntitle = QLabel("旧")\n'
    p = write_tmp(orig)
    made: list[str] = []
    try:
        patch = sp.build_patch(object(), p, 2, cur(text="新", userChanges={"text": "新"}))
        ok, msg = sp.apply_patch(patch)
        check("落盘成功", ok, msg)

        after = set(glob.glob(os.path.join(root, "*")))
        new_dirs = sorted(after - before)
        made = list(new_dirs)
        check("产生了备份目录", bool(new_dirs), f"backup root={root}")

        if new_dirs:
            d = new_dirs[-1]
            bak = os.path.join(d, os.path.basename(p))
            check("备份目录里有原文件", os.path.isfile(bak), f"{os.listdir(d)}")
            if os.path.isfile(bak):
                with open(bak, "rb") as f:
                    content = f.read().decode("utf-8")
                with open(p, "rb") as f:
                    now = f.read().decode("utf-8")
                check("备份内容 = 改动前的原件", content == orig, f"{content!r}")
                check("备份内容 ≠ 改动后的文件（不是事后快照）", content != now,
                      f"backup={content!r} now={now!r}")
            check("备份里带 manifest（能还原原路径）",
                  os.path.isfile(os.path.join(d, "manifest.txt")))
        check("落盘消息里告知了备份位置", "备份到" in msg, msg)
    finally:
        for d in made:
            _sh.rmtree(d, ignore_errors=True)
        os.unlink(p)


def s22_backup_not_created_when_rejected():
    print("\n--- S22 被拒绝的落盘不该产生备份（避免垃圾目录）---")
    import glob

    root = sp._backup_root()
    before = set(glob.glob(os.path.join(root, "*"))) if os.path.isdir(root) else set()

    src = 'from PyQt6.QtWidgets import QLabel\ntag = QLabel("T")\n'
    p = write_tmp(src)
    try:
        bad = {"file": p, "edits": [{
            "line": 2, "old": 'tag = QLabel("T")', "new": 'tag = QLabel("T"', "note": "破坏",
        }], "_encoding": "utf-8"}
        ok, _msg = sp.apply_patch(bad)
        check("语法不合法的补丁被拒绝", not ok)
        after = set(glob.glob(os.path.join(root, "*"))) if os.path.isdir(root) else set()
        check("拒绝时没有产生备份目录", after == before,
              f"多出 {sorted(after - before)}")
    finally:
        os.unlink(p)


def s23_prune_never_deletes_referenced_backups():
    print("\n--- S23 清理备份时不能删掉还被历史引用的（二期核心修复）---")
    import shutil as _sh

    root = os.path.join(tempfile.gettempdir(), f"qs_prune_{os.getpid()}")
    _sh.rmtree(root, ignore_errors=True)
    os.makedirs(root, exist_ok=True)
    try:
        # 造 60 份备份，目录名递增（mtime 也递增）
        names = []
        for i in range(60):
            d = os.path.join(root, f"20260101-0000{i:02d}-f.py")
            os.makedirs(d, exist_ok=True)
            with open(os.path.join(d, "f.py"), "w", encoding="utf-8") as f:
                f.write(f"# {i}\n")
            os.utime(d, (1_700_000_000 + i, 1_700_000_000 + i))
            names.append(os.path.basename(d))

        # 历史引用了最老的那一份（正常情况下必被清理）
        protected = {names[0]}
        removed = sp.prune_backups(root, keep=10, protected=protected)
        left = set(os.listdir(root))

        check("清理确实发生了", removed == 49, f"removed={removed} left={len(left)}")
        check("被历史引用的那份被保留", names[0] in left, f"保留清单={sorted(left)[:3]}")
        check("保留数量 = keep + 被引用份数（10 + 1）", len(left) == 11, f"实际 {len(left)}")
        check("最新的一份仍在", names[-1] in left)

        # 不传 protected 时应当按数量一律清理（确认保护是"额外"行为而非默认关掉清理）
        removed2 = sp.prune_backups(root, keep=3, protected=set())
        left2 = set(os.listdir(root))
        check("不传保护集时按数量清理生效", removed2 == 8 and len(left2) == 3,
              f"removed={removed2} left={len(left2)}")
    finally:
        _sh.rmtree(root, ignore_errors=True)


def s24_backup_goes_to_project_data_dir():
    print("\n--- S24 备份落在指定工程数据目录（不写进用户工程）---")
    import shutil as _sh

    base = os.path.join(tempfile.gettempdir(), f"qs_data_{os.getpid()}")
    data_dir = os.path.join(base, "qscope-data")
    # 「用户工程目录」必须是独立目录：不能直接拿 %TEMP% 当工程目录，
    # 那里本来就堆着别的测试留下的文件，断言会失去意义。
    proj_dir = os.path.join(base, "myproject")
    _sh.rmtree(base, ignore_errors=True)
    os.makedirs(proj_dir, exist_ok=True)
    src = 'from PyQt6.QtWidgets import QLabel\ntitle = QLabel("旧")\n'
    p = os.path.join(proj_dir, "main.py")
    with open(p, "w", encoding="utf-8") as f:
        f.write(src)
    try:
        patch = sp.build_patch(object(), p, 2, cur(text="新", userChanges={"text": "新"}))
        ok, msg = sp.apply_patch(patch, backup_root=os.path.join(data_dir, "backup"))
        check("落盘成功", ok, msg)
        backup_root = os.path.join(data_dir, "backup")
        dirs = os.listdir(backup_root) if os.path.isdir(backup_root) else []
        check("备份落在指定数据目录下", len(dirs) == 1, f"{backup_root} -> {dirs}")
        check("补丁里带上了备份目录（供写历史用）",
              os.path.basename(str(patch.get("_backup_dir") or "")) in dirs,
              f"_backup_dir={patch.get('_backup_dir')}")
        # 关键承诺：用户工程目录里一个 QScope 产物都不能有
        strays = [f for f in os.listdir(proj_dir) if "qscope" in f.lower()]
        check("用户工程目录里没有 QScope 残留", not strays, f"{proj_dir} -> {strays}")
        check("工程目录里只有源码本身", sorted(os.listdir(proj_dir)) == ["main.py"],
              f"{sorted(os.listdir(proj_dir))}")
        with open(p, encoding="utf-8") as f:
            check("源码确实被改了", "新" in f.read())
    finally:
        _sh.rmtree(base, ignore_errors=True)


def s25_calls_are_limited_to_creation_scope():
    print("\n--- S25 同名 self.foo/local calls 必须限定到创建语句词法作用域 ---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'class A:\n'
           '    def left(self):\n'
           '        self.foo = QLabel()\n'
           '        self.foo.setText("left")\n'
           '    def right(self):\n'
           '        self.foo = QLabel()\n'
           '        self.foo.setText("right")\n'
           'class B:\n'
           '    def left(self):\n'
           '        self.foo = QLabel()\n'
           '        self.foo.setText("other class")\n'
           'def make_left():\n'
           '    btn = QLabel()\n'
           '    btn.setText("local left")\n'
           'def make_right():\n'
           '    btn = QLabel()\n'
           '    btn.setText("local right")\n')
    p = write_tmp(src)
    try:
        lines = src.splitlines()
        self_line = lines.index('        self.foo = QLabel()') + 1
        patch = sp.build_patch(object(), p, self_line, cur(
            text="changed", userChanges={"text": "changed"}))
        check("self.foo 只改创建所在方法的 setText", len(patch["edits"]) == 1
              and 'setText("left")' in patch["edits"][0]["old"]
              and 'setText("right")' not in patch["edits"][0]["new"]
              and "other class" not in patch["edits"][0]["new"],
              f"edits={patch['edits']!r}")

        local_line = lines.index('    btn = QLabel()') + 1
        local_patch = sp.build_patch(object(), p, local_line, cur(
            text="changed local", userChanges={"text": "changed local"}))
        check("同名局部变量只改创建所在函数的调用", len(local_patch["edits"]) == 1
              and 'setText("local left")' in local_patch["edits"][0]["old"]
              and "local right" not in local_patch["edits"][0]["new"],
              f"edits={local_patch['edits']!r}")
    finally:
        os.unlink(p)


def s26_geometry_only_changes_requested_components():
    print("\n--- S26 几何回写只改明确变更的分量 ---")
    src = ('from PyQt6.QtWidgets import QLabel\n'
           'btn = QLabel("t")\n'
           'btn.move(10, 20)\n'
           'btn.resize(80, 24)\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 2, cur(
            text="t", x=50, y=60, w=120, h=40, userChanges={"x": "50"}))
        check("只改 x 时源码 y/宽高保持原值", len(patch["edits"]) == 1
              and "move(50, 20)" in patch["edits"][0]["new"]
              and "resize" not in patch["edits"][0]["new"],
              f"edits={patch['edits']!r}")
    finally:
        os.unlink(p)

    src2 = ('from PyQt6.QtWidgets import QLabel\n'
            'btn = QLabel("t")\n'
            'btn.setGeometry(1, 2, 3, 4)\n')
    p2 = write_tmp(src2)
    try:
        patch2 = sp.build_patch(object(), p2, 2, cur(
            text="t", x=10, y=20, w=30, h=40, userChanges={"h": "40"}))
        check("只改 h 时 setGeometry 其它实参原样保留", len(patch2["edits"]) == 1
              and "setGeometry(1, 2, 3, 40)" in patch2["edits"][0]["new"],
              f"edits={patch2['edits']!r}")
    finally:
        os.unlink(p2)


def s27_image_paths_keep_relative_semantics_and_detect_conflicts():
    print("\n--- S27 图片/icon 相对路径语义与同目标冲突 ---")
    with tempfile.TemporaryDirectory(prefix="qscope_img_") as root:
        project = os.path.join(root, "project")
        image_dir = os.path.join(project, "assets", "icons")
        source_dir = os.path.join(root, "selected")
        os.makedirs(image_dir)
        os.makedirs(source_dir)
        image_src = os.path.join(source_dir, "new.png")
        icon_src = os.path.join(source_dir, "new.ico")
        for path in (image_src, icon_src):
            with open(path, "wb") as f:
                f.write(b"test image")
        src = ('from PyQt6.QtWidgets import QPushButton\n'
               'btn = QPushButton()\n'
               'btn.setPixmap(QPixmap("assets/icons/old.png"))\n'
               'btn.setIcon(QIcon("assets/icons/old.ico"))\n')
        p = os.path.join(project, "main.py")
        os.makedirs(project, exist_ok=True)
        with open(p, "w", encoding="utf-8") as f:
            f.write(src)
        patch = sp.build_patch(object(), p, 2, cur(
            text="", userChanges={"pixmapPath": image_src, "iconPath": icon_src},
            originalPixmapPath=os.path.join(image_dir, "old.png"),
            originalIconPath=os.path.join(image_dir, "old.ico")))
        edited = "\n".join(e["new"] for e in patch["edits"])
        check("图片路径保留 assets/icons 相对目录", 'assets/icons/new.png' in edited,
              edited)
        check("icon 路径保留 assets/icons 相对目录", 'assets/icons/new.ico' in edited,
              edited)
        targets = {os.path.basename(fc["to"]): fc["to"] for fc in patch["file_copies"]}
        check("新图复制到原相对目录对应位置",
              targets.get("new.png") == os.path.join(image_dir, "new.png")
              and targets.get("new.ico") == os.path.join(image_dir, "new.ico"),
              repr(patch["file_copies"]))

        # 同 basename 的不同来源若写入同一原目录，必须拒绝整份补丁。
        first = os.path.join(root, "first", "replacement.png")
        second = os.path.join(root, "second", "replacement.png")
        os.makedirs(os.path.dirname(first)); os.makedirs(os.path.dirname(second))
        with open(first, "wb") as f: f.write(b"first")
        with open(second, "wb") as f: f.write(b"second")
        conflict_src = ('from PyQt6.QtWidgets import QWidget\n'
                        'w = QWidget()\n'
                        'w.setPixmap(QPixmap("assets/old.png"))\n'
                        'w.setIcon(QIcon("assets/old.ico"))\n')
        conflict_file = os.path.join(project, "conflict.py")
        with open(conflict_file, "w", encoding="utf-8") as f:
            f.write(conflict_src)
        conflict = sp.build_patch(object(), conflict_file, 2, cur(
            userChanges={"pixmapPath": first, "iconPath": second},
            originalPixmapPath=os.path.join(image_dir, "old.png"),
            originalIconPath=os.path.join(image_dir, "old.ico")))
        ok, msg = sp.apply_patch(conflict, backup_root=os.path.join(root, "backup"))
        check("同一目标的不同图片来源被检测并拒绝", not ok
              and conflict.get("conflicts") and "冲突" in msg,
              f"conflicts={conflict.get('conflicts')!r}; msg={msg}")
        with open(conflict_file, encoding="utf-8") as f:
            check("冲突拒绝后源码保持不变", f.read() == conflict_src)


def s28_unique_name_may_be_configured_in_another_scope():
    print("\n--- S28 名字全文件唯一时，允许在另一个方法里配置（创建/配置不同作用域）---")
    src = ('from PyQt6.QtWidgets import QWidget, QLabel\n'
           'class Panel(QWidget):\n'
           '    def __init__(self):\n'
           '        super().__init__()\n'
           '        self.title = QLabel("T")\n'
           '    def apply_theme(self):\n'
           '        self.title.setStyleSheet("color: #111111;")\n')
    p = write_tmp(src)
    try:
        patch = sp.build_patch(object(), p, 5, cur(
            text="T", userChanges={"fg": "#FF3296"}))
        notes = [e["note"] for e in patch["edits"]]
        check("跨方法配置的控件仍能回写样式（名字唯一，无歧义）",
              any("样式" in n or "颜色" in n for n in notes), f"notes={notes}")
        out = apply_and_read(p, patch)
        ast.parse(out)
        check("跨方法回写后颜色已改", "#FF3296" in out, f"实际 {out!r}")
        check("未破坏另一个方法的结构", "def apply_theme" in out, f"实际 {out!r}")
    finally:
        os.unlink(p)


def s29_image_fallback_is_explicit_about_not_copying():
    print("\n--- S29 无法复制图片时必须写明「未复制」，且不破坏既有回写行为 ---")
    with tempfile.TemporaryDirectory(prefix="qscope_img_noorig_") as root:
        src = ('from PyQt6.QtWidgets import QLabel\n'
               'lab = QLabel()\n'
               'lab.setPixmap(QPixmap("assets/old.png"))\n')
        p = os.path.join(root, "main.py")
        with open(p, "w", encoding="utf-8") as f:
            f.write(src)
        picked = os.path.join(root, "picked_new.png")
        with open(picked, "wb") as f:
            f.write(b"png")

        # 缺少 originalPixmapPath：无从复制，按用户选的路径原样写入，但必须注明未复制。
        patch = sp.build_patch(object(), p, 2, cur(
            text="", userChanges={"pixmapPath": picked}))
        notes = [e["note"] for e in patch["edits"]]
        check("缺少原图位置时仍按所选路径回写（保留既有行为）",
              len(patch["edits"]) == 1 and "picked_new.png" in patch["edits"][0]["new"],
              f"edits={patch['edits']!r}")
        check("说明里明确写出「未复制」", any("未复制" in n for n in notes),
              f"notes={notes}")
        check("这种情形不复制任何文件", patch["file_copies"] == [],
              f"file_copies={patch['file_copies']!r}")

        # 新图不存在时同理：写路径 + 注明未复制
        patch2 = sp.build_patch(object(), p, 2, cur(
            text="", userChanges={"pixmapPath": os.path.join(root, "missing.png")},
            originalPixmapPath=os.path.join(root, "assets", "old.png")))
        check("新图不存在时也注明未复制",
              any("未复制" in e["note"] for e in patch2["edits"]),
              f"edits={patch2['edits']!r}")

        # 目标被另一张新图占用时仍然拒绝（不能写错图）
        first = os.path.join(root, "a", "same.png")
        second = os.path.join(root, "b", "same.png")
        os.makedirs(os.path.dirname(first)); os.makedirs(os.path.dirname(second))
        with open(first, "wb") as f: f.write(b"a")
        with open(second, "wb") as f: f.write(b"b")
        patch3 = sp.build_patch(object(), p, 2, cur(
            text="", userChanges={"pixmapPath": first},
            originalPixmapPath=os.path.join(root, "assets", "old.png")))
        check("同一原目录目标可正常回写（无冲突时）",
              patch3["edits"] and not patch3.get("conflicts"),
              f"edits={patch3['edits']!r} conflicts={patch3.get('conflicts')!r}")


def main() -> int:
    for fn in (s01_single_line_text, s02_multiline_text, s03_settext_line,
               s04_new_stylesheet_indent, s05_append_to_existing_qss,
               s06_fg_and_stylesheet_same_widget, s07_two_widgets_same_line,
               s08_stretch_on_grid_layout, s09_widget_in_loop, s10_factory_created,
               s11_gb18030_encoding, s12_utf8_bom, s13_unicode_beyond_encoding,
               s14_insert_order, s15_absolute_geometry, s16_nested_attr_path,
               s17_apply_twice, s18_svg_only_change_must_not_touch_text,
               s19_color_only_must_not_rewrite_text,
               s20_safety_net_never_writes_broken_source,
               s21_backup_before_write,
               s22_backup_not_created_when_rejected,
               s23_prune_never_deletes_referenced_backups,
               s24_backup_goes_to_project_data_dir,
               s25_calls_are_limited_to_creation_scope,
               s26_geometry_only_changes_requested_components,
               s27_image_paths_keep_relative_semantics_and_detect_conflicts,
               s28_unique_name_may_be_configured_in_another_scope,
               s29_image_fallback_is_explicit_about_not_copying):
        try:
            fn()
        except Exception:
            FAIL.append(fn.__name__)
            print(f"  [FAIL] {fn.__name__} 抛出异常")
            traceback.print_exc()

    print(f"\n=== 通过 {len(PASS)} 项，失败 {len(FAIL)} 项 ===")
    if FAIL:
        print("失败：")
        for f in FAIL:
            print("  -", f)
        print("\nWRITEBACK_ADVERSARIAL FAIL")
        return 1
    print("WRITEBACK_ADVERSARIAL PASS")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
