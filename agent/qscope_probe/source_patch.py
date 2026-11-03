# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""源码回写：把运行时改到的属性，映射回创建该控件的源码行。

能改什么（按属性）：
  - text：构造调用里的字符串字面量；否则找就近的 setText("...")。
          支持多行隐式拼接字符串（如自绘 Logo 的 HTML）整块替换成单行。
  - 几何（绝对定位控件）：就近 move(x,y) / resize(w,h) / setGeometry(...) 实参。
          受布局管理的控件几何由布局分配，跳过。
  - 颜色 / 字号 / 加粗：改已有 setStyleSheet 的 CSS；源码没有就新增一行
          widget.setStyleSheet("...")（首次会保留原始 QSS）。
  - 布局：通过源码里「布局变量.addWidget(控件, ...)」反推控件所属布局，
          改其 setContentsMargins / setSpacing / addWidget 的 stretch 参数；
          源码没写这些调用时，在 addWidget 行前补行。
  - objectName：改就近 `控件.setObjectName("旧名")` 里的字符串字面量。
          只改定义处，**不碰任何引用**——工程里其它引用了旧名字的位置由
          find_name_refs 列给用户看，改不改由他判断。

实现要点：
  - Python ast 的 col_offset/end_col_offset 是 UTF-8 字节偏移，非 ASCII 行按字节切片。
  - 同一行多处替换先按列倒序合成到原始行；diff 里 old 永远是磁盘原始内容。
  - 写回前重新读盘校验 old 行未变；同一文件的多处改动按行倒序落盘，
    插入/替换按优先级处理，避免行号错位。
  - 同一 (行, 起列, 止列) 区间只允许一条编辑：两条的话第二条会按旧列偏移切开
    已经变长的文本，产出语法错误的源码。各段落职责已互相错开，另有一层去重兜底。
  - 每段只处理「用户真正改过」的属性（userChanges）。反例：只改了颜色时，
    不得用运行时文本去覆盖源码里的 setText 字面量。

最后一道闸门（_syntax_ok）：
  落盘前用 ast.parse 校验回写结果。列偏移算错、多条编辑互相叠加这类问题在生成
  阶段很难穷举拦截，与其把用户的工程改成跑不起来的样子，不如拒绝写入并把
  具体行号报出来（宿主会显示「源码写入失败」并允许重试）。
"""
from __future__ import annotations

import ast
import hashlib
import os
import re
import shutil
import time
from typing import Any


def _widget_path(target: ast.AST) -> str | None:
    """Assign 左值 -> 'self.btn' / 'btn'；无法识别返回 None。"""
    if isinstance(target, ast.Name):
        return target.id
    if isinstance(target, ast.Attribute):
        base = _widget_path(target.value)
        return f"{base}.{target.attr}" if base else None
    return None


def _decode_source(raw: bytes) -> tuple[str, str]:
    """按 BOM -> utf-8 -> gb18030 -> latin-1 顺序解码，返回 (文本, 编码名)。

    只有文件真正带 UTF-8 BOM 时才报告 utf-8-sig（写回时由编码器补回 BOM）；
    无 BOM 的文件报告 utf-8，写回不会凭空加 BOM。gb18030 覆盖 GBK/GB2312/
    GB18030 的中文工程；latin-1 永不失败，保证异常文件也能走完流程。
    """
    if raw.startswith(b"\xef\xbb\xbf"):
        try:
            return raw.decode("utf-8-sig"), "utf-8-sig"
        except UnicodeDecodeError:
            pass
    for enc in ("utf-8", "gb18030"):
        try:
            return raw.decode(enc), enc
        except UnicodeDecodeError:
            continue
    return raw.decode("latin-1"), "latin-1"


def _read_lines(path: str) -> tuple[list[str], str]:
    with open(path, "rb") as f:
        raw = f.read()
    text, _enc = _decode_source(raw)
    nl = "\r\n" if "\r\n" in text else "\n"
    return text.split(nl), nl


def _read_lines_with_enc(path: str) -> tuple[list[str], str, str]:
    """同 _read_lines，同时返回检测到的编码（写回时必须保持一致）。"""
    with open(path, "rb") as f:
        raw = f.read()
    text, enc = _decode_source(raw)
    nl = "\r\n" if "\r\n" in text else "\n"
    return text.split(nl), nl, enc


def _read_lines_for(path: str, encoding: str | None) -> tuple[list[str], str]:
    """按已知编码读取；encoding 为 None 时自动检测。"""
    if not encoding:
        return _read_lines(path)
    with open(path, "rb") as f:
        raw = f.read()
    text = raw.decode(encoding)
    nl = "\r\n" if "\r\n" in text else "\n"
    return text.split(nl), nl


def _has_utf8_bom(path: str) -> bool:
    try:
        with open(path, "rb") as f:
            return f.read(3) == b"\xef\xbb\xbf"
    except OSError:
        return False


def _span_replace(line: str, col0: int, col1: int, repl: str) -> str:
    """按 UTF-8 字节偏移替换一行的 [col0, col1)。"""
    b = line.encode("utf-8")
    return (b[:col0] + repl.encode("utf-8") + b[col1:]).decode("utf-8")


# 扫引用时跳过的目录。依赖与构建产物里的字符串命中几乎全是噪音，
# 而 .venv 常有几万个文件，扫一遍能把 PATCH_ALL 卡住。
_REF_SKIP_DIRS = {
    ".git", "__pycache__", ".venv", "venv", "env", "node_modules",
    "dist", "build", "obj", "bin", ".idea", ".vs",
    ".pytest_cache", ".mypy_cache", ".ruff_cache",
}


def find_name_refs(root: str, old_name: str, skip_path: str | None = None,
                   skip_line: int | None = None, limit: int = 40) -> list[dict]:
    """列出工程里「还引用着 old_name 这个 objectName」的位置。

    **只报告，绝不自动改。** 这个名字可能被 `findChild(..., "x")`、QSS 的 `#x`、
    `getattr(self, "x")` 引用，而且引用常常跨文件。改不干净的结果是控件还在、
    样式没了——静默失效比直接报错难查得多，所以认定权交给用户。

    扫描范围刻意保守，只认语义明确的两类：
      · .py 里的字符串字面量 `"old"` / `'old'`（findChild / getattr / 内联 QSS 都在这）
      · .qss / .css 里的 `#old` 选择器（后面不能再跟标识符字符，避免 #btn 命中 #btn2）

    定义处那一行（skip_path + skip_line）不算引用——补丁落盘后它就变成新名字了。

    返回 [{"file": 绝对路径, "line": 行号, "text": 该行原文（截断）}]。
    """
    hits: list[dict] = []
    if not root or not old_name or not os.path.isdir(root):
        return hits

    quoted = re.compile(r"""(['"])%s\1""" % re.escape(old_name))
    selector = re.compile(r"#%s(?![\w-])" % re.escape(old_name))
    skip_abs = os.path.normcase(os.path.abspath(skip_path)) if skip_path else ""

    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = [d for d in dirnames if d.lower() not in _REF_SKIP_DIRS]
        for filename in filenames:
            lower = filename.lower()
            if lower.endswith(".py"):
                matcher = quoted
            elif lower.endswith((".qss", ".css")):
                matcher = selector
            else:
                continue
            path = os.path.abspath(os.path.join(dirpath, filename))
            is_def_file = bool(skip_abs) and os.path.normcase(path) == skip_abs
            try:
                with open(path, "rb") as f:
                    raw = f.read()
                text, _enc = _decode_source(raw)
            except (OSError, ValueError):
                continue
            for lineno, line in enumerate(text.splitlines(), start=1):
                if is_def_file and skip_line and lineno == skip_line:
                    continue
                if not matcher.search(line):
                    continue
                hits.append({"file": path, "line": lineno, "text": line.strip()[:160]})
                if len(hits) >= limit:
                    return hits
    return hits


def build_patch(widget, src_file: str, src_line: int, current: dict[str, Any]) -> dict[str, Any]:
    """根据运行时当前值，生成源码补丁。"""
    lines, nl, encoding = _read_lines_with_enc(src_file)
    original = list(lines)
    tree = ast.parse(nl.join(lines), filename=src_file)

    # 1) 定位创建调用。src_line 单独不能区分同一行的多个控件创建，遇到歧义时拒绝回写。
    #    赋值语句 `x = ...()` 视为构造；裸表达式只认**控件构造**（`QLabel("x")`）。
    #    同一行常见的后续语句 `btn = QPushButton(...); btn.setObjectName("ok")` 是带接收者的
    #    方法调用，而 `...; print("ok")` 是普通函数调用 —— 两者都不能算第二个构造，
    #    否则这类普通写法会被误判为歧义而拒绝回写。
    def is_ctor_expr(call: ast.Call) -> bool:
        return isinstance(call.func, ast.Name) and call.func.id[:1] == "Q"

    creation_candidates: list[tuple[ast.Call, ast.AST, str | None]] = []
    for node in ast.walk(tree):
        if isinstance(node, ast.Assign) and node.lineno == src_line and isinstance(node.value, ast.Call):
            target = _widget_path(node.targets[0]) if node.targets else None
            creation_candidates.append((node.value, node, target))
        elif isinstance(node, ast.Expr) and node.lineno == src_line and isinstance(node.value, ast.Call):
            if not is_ctor_expr(node.value):
                continue
            creation_candidates.append((node.value, node, None))

    if len(creation_candidates) != 1:
        return {
            "id": f"q{id(widget):x}", "file": os.path.abspath(src_file),
            "widget": "<歧义创建位置>", "edits": [],
            "skipped": ["创建语句无法安全区分（缺失或同一行有多个调用），未生成回写"],
            "file_copies": [], "_lines": lines, "_encoding": encoding,
            "_committed_changes": [],
        }

    creation, creation_stmt, widget_path = creation_candidates[0]

    scope_nodes: dict[int, tuple[int, ...]] = {}
    scope_types = (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef, ast.Lambda,
                   ast.ListComp, ast.SetComp, ast.DictComp, ast.GeneratorExp)

    def mark_scope(node: ast.AST, scope: tuple[int, ...]) -> None:
        scope_nodes[id(node)] = scope
        child_scope = scope + (id(node),) if isinstance(node, scope_types) else scope
        for child in ast.iter_child_nodes(node):
            mark_scope(child, child_scope)

    mark_scope(tree, ())
    creation_scope = scope_nodes[id(creation_stmt)]

    # 该控件变量名在全文件里被赋值过的作用域集合。
    # 只有「全文件只在一个作用域里绑定过这个名字」时，跨作用域找它的调用才是安全的
    # —— 例如 `__init__` 里创建、`apply_theme()` 里 setStyleSheet，属同一控件。
    # 反之若两个类各有 self.label，跨作用域匹配就会改到另一个类去，必须限制在创建作用域。
    def _bound_scopes(path: str | None) -> set[tuple[int, ...]]:
        if not path:
            return set()
        scopes: set[tuple[int, ...]] = set()
        for node in ast.walk(tree):
            targets: list[ast.AST] = []
            if isinstance(node, ast.Assign):
                targets = list(node.targets)
            elif isinstance(node, ast.AnnAssign) and node.target is not None:
                targets = [node.target]
            for target in targets:
                try:
                    if _widget_path(target) == path:
                        scopes.add(scope_nodes.get(id(node), ()))
                except Exception:
                    continue
        return scopes

    allow_cross_scope = len(_bound_scopes(widget_path)) <= 1

    def scoped_nodes():
        if allow_cross_scope:
            # 名字唯一绑定：全文件搜索不会撞到别的类/函数里的同名控件
            return iter(ast.walk(tree))
        return (node for node in ast.walk(tree)
                if scope_nodes.get(id(node)) == creation_scope)

    # 单行替换: (lineno, col0, col1, 替换串, note)
    spans: list[tuple[int, int, int, str, str]] = []
    # 多行整块替换: (start_line, start_col, end_line, end_col, 替换串, note)
    ml_spans: list[tuple[int, int, int, int, str, str]] = []
    # 插入新行（在某行之后 / 之前）
    inserts: list[tuple[int, str, str]] = []
    inserts_before: list[tuple[int, str, str]] = []
    skipped: list[str] = []
    # 文件复制（图片替换：目标路径保持原图片目录语义）
    file_copies: list[dict[str, str]] = []
    file_copy_conflicts: list[str] = []
    uncommitted_changes: set[str] = set()

    def add_file_copy(src: str, dst: str) -> bool:
        target_key = os.path.normcase(os.path.realpath(os.path.abspath(dst)))
        source_key = os.path.normcase(os.path.realpath(os.path.abspath(src)))
        if target_key == source_key:
            return True
        for existing in file_copies:
            if os.path.normcase(os.path.realpath(os.path.abspath(existing["to"]))) != target_key:
                continue
            existing_source = os.path.normcase(os.path.realpath(os.path.abspath(existing["from"])))
            if existing_source == source_key:
                return True
            file_copy_conflicts.append(f"图片目标冲突：多个新图片都要写入 {dst}")
            return False
        file_copies.append({"from": src, "to": dst})
        return True

    def replacement_path(old_literal: str, new_src: str, target_path: str) -> str:
        if os.path.isabs(old_literal):
            return target_path
        separator = "\\" if "\\" in old_literal and "/" not in old_literal else "/"
        directory = old_literal.rsplit(separator, 1)[0] if separator in old_literal else ""
        return f"{directory}{separator if directory else ''}{os.path.basename(new_src)}"

    def indent_of(line_no: int) -> str:
        txt = original[line_no - 1] if 0 < line_no <= len(original) else ""
        return txt[:len(txt) - len(txt.lstrip(" \t"))]

    # 用户实际改过的属性（提前取，后续各段只处理真正改动的属性，
    # 让 skipped 列表只报与用户改动相关的警告）
    uc = current.get("userChanges") or {}
    rich_segment_changed = any(str(p).startswith("richSegment:") for p in uc)

    widget_selector = "QWidget"
    if creation is not None and isinstance(creation.func, ast.Name):
        widget_selector = creation.func.id

    def patch_str(node: ast.Constant, note: str) -> tuple[bool, bool]:
        # 富文本控件：用运行时改字后的完整 HTML，保留字号/粗体等样式；
        # 普通控件用纯文本。
        new_text = current.get("richText") or current["text"]
        # 源码字符串与运行时文本一致 -> 没有改动，跳过（避免引号风格的无意义 diff）
        if isinstance(node.value, str) and node.value == new_text:
            return False, False
        repl = repr(new_text)
        if getattr(node, "end_lineno", node.lineno) != node.lineno:
            # 多行字符串：整块替换成单行新字符串
            ml_spans.append((node.lineno, node.col_offset,
                             node.end_lineno, node.end_col_offset, repl, note))
            return True, False
        spans.append((node.lineno, node.col_offset, node.end_col_offset, repl, note))
        return True, False

    def patch_ints(call: ast.Call, specs: list[tuple[int, int, str, str]]) -> set[str]:
        patched: set[str] = set()
        for idx, new_val, note, prop in specs:
            try:
                node = call.args[idx]
            except IndexError:
                continue
            if not isinstance(node, ast.Constant) or not isinstance(node.value, (int, float)):
                continue
            spans.append((node.lineno, node.col_offset, node.end_col_offset,
                          str(int(new_val)), note))
            patched.add(prop)
        return patched

    def is_user_text_const(node: ast.AST) -> bool:
        return isinstance(node, ast.Constant) and isinstance(node.value, str) \
            and not node.value.startswith((":", "="))

    # 2) text（文本/富文本内联样式/清除格式后的纯文本被改过）
    #    plainText（清除富文本格式）运行时已把控件改成纯文本，语义上等同文本改动，
    #    必须一并回写，否则"清除格式"的改动会静默丢失。
    text_done = False
    text_noted = False
    rich_style_changed = bool(current.get("richText")) and any(
        p in uc for p in ("fg", "fontSize", "bold", "italic", "underline", "strikeout", "fontFamily"))
    text_target = "text" in uc or "plainText" in uc or rich_style_changed or rich_segment_changed
    text_value = current.get("richText") or current.get("text", "")
    if text_target and creation is not None:
        for arg in creation.args:
            if is_user_text_const(arg):
                result = patch_str(arg, "文本")
                text_done = result[0] or arg.value == text_value
                text_noted = result[1]
                break
    if not text_done and not text_noted and widget_path and text_target:
        # 兜底：构造处没有字符串字面量时，只在控件创建所在词法作用域找 setText。
        for node in scoped_nodes():
            if isinstance(node, ast.Expr) and isinstance(node.value, ast.Call):
                c = node.value
                if isinstance(c.func, ast.Attribute) and c.func.attr == "setText" and c.args:
                    try:
                        if ast.unparse(c.func.value) == widget_path and is_user_text_const(c.args[0]):
                            result = patch_str(c.args[0], "文本")
                            text_done = result[0] or c.args[0].value == text_value
                            text_noted = result[1]
                            break
                    except Exception:
                        continue
    if not text_done and text_target:
        skipped.append("文本：构造处与 setText 均未找到可替换的字符串字面量")
        uncommitted_changes.update(
            p for p in uc if p in ("text", "plainText") or str(p).startswith("richSegment:")
            or (p in ("fg", "fontSize", "bold", "italic", "underline", "strikeout", "fontFamily")
                and rich_style_changed))

    # 2b) objectName（改名）：只改创建作用域里 setObjectName 的字符串字面量。
    #     找不到这个调用就不写——不凭空插一行 setObjectName，那会让「名字从哪来」
    #     变成两处定义，比不改更糟。引用一律不碰（见 find_name_refs 的说明）。
    #     这个变量要在分支外初始化：返回值无条件带它，写进分支里会让
    #     「没改名」的每一次回写都在 return 处抛 NameError（踩过一次）。
    rename_def_line: int | None = None
    if "objectName" in uc:
        new_name = str(uc["objectName"])
        rename_done = False
        if widget_path:
            for node in scoped_nodes():
                if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                    continue
                c = node.value
                if not (isinstance(c.func, ast.Attribute)
                        and c.func.attr == "setObjectName" and c.args):
                    continue
                try:
                    if ast.unparse(c.func.value) != widget_path:
                        continue
                    lit = c.args[0]
                    if not isinstance(lit, ast.Constant) or not isinstance(lit.value, str):
                        continue
                    rename_done = True
                    # 定义行号要带出去：引用扫描得跳过这一行，否则会把马上要被
                    # 改掉的旧名字当成"别处还在引用"报给用户。
                    rename_def_line = lit.lineno
                    if lit.value == new_name:
                        break      # 源码里已经是新名字，不需要改动
                    # 保留原有的引号风格：repr() 一律单引号，会把
                    # setObjectName("x") 变成 ('x')，diff 里整行都变了，
                    # 用户看不出其实只改了名字。
                    quote = '"'
                    try:
                        raw_line = lines[lit.lineno - 1].encode("utf-8")
                        head = raw_line[lit.col_offset:lit.col_offset + 1].decode("utf-8")
                        if head in ("'", '"'):
                            quote = head
                    except Exception:
                        pass
                    repl = f"{quote}{new_name}{quote}"
                    if getattr(lit, "end_lineno", lit.lineno) != lit.lineno:
                        ml_spans.append((lit.lineno, lit.col_offset, lit.end_lineno,
                                         lit.end_col_offset, repl, "objectName"))
                    else:
                        spans.append((lit.lineno, lit.col_offset, lit.end_col_offset,
                                      repl, "objectName"))
                    break
                except Exception:
                    continue
        if not rename_done:
            skipped.append("objectName：源码里没有可定位的 setObjectName(...) 调用，未回写")
            uncommitted_changes.add("objectName")

    # 3) 几何（只回写 userChanges 中明确修改的分量）
    geo_props = {p for p in ("x", "y", "w", "h") if p in uc}
    if geo_props and not current.get("inLayout") and widget_path:
        found_geo = False
        patched_geo: set[str] = set()
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c = node.value
            if not (isinstance(c.func, ast.Attribute) and isinstance(c.func.value, ast.AST)):
                continue
            try:
                if ast.unparse(c.func.value) != widget_path:
                    continue
            except Exception:
                continue
            attr = c.func.attr
            if attr == "move":
                specs = [(idx, current[prop], note, prop)
                         for idx, prop, note in ((0, "x", "位置 X"), (1, "y", "位置 Y"))
                         if prop in geo_props]
            elif attr == "resize":
                specs = [(idx, current[prop], note, prop)
                         for idx, prop, note in ((0, "w", "宽度"), (1, "h", "高度"))
                         if prop in geo_props]
            elif attr == "setGeometry":
                specs = [(idx, current[prop], note, prop)
                         for idx, prop, note in ((0, "x", "X"), (1, "y", "Y"),
                                                 (2, "w", "宽"), (3, "h", "高"))
                         if prop in geo_props]
            else:
                continue
            found_geo = True
            patched_geo.update(patch_ints(c, specs))
        missing_geo = geo_props - patched_geo
        if missing_geo:
            skipped.append("几何：有修改分量无法在对应源码参数中安全定位")
            uncommitted_changes.update(missing_geo)
        if not found_geo:
            skipped.append("几何：源码中无 move/resize/setGeometry 语句")
            uncommitted_changes.update(geo_props)
    elif geo_props and current.get("inLayout"):
        skipped.append("几何：该控件受父布局管理，位置由布局分配，无需回写")
        uncommitted_changes.update(geo_props)
    elif geo_props and not widget_path:
        uncommitted_changes.update(geo_props)

    # 4) 颜色/字号/字体样式（用户在属性面板改过的）
    style_props = {"fg", "bg", "fontSize", "bold", "italic", "underline", "strikeout", "fontFamily", "radius"}

    def build_css_extra() -> list[str]:
        ex: list[str] = []
        if "fg" in uc:
            ex.append(f"color: {uc['fg']};")
        if "bg" in uc:
            ex.append(f"background-color: {uc['bg']};")
        if "fontSize" in uc:
            ex.append(f"font-size: {uc['fontSize']}px;")
        if "bold" in uc:
            ex.append("font-weight: bold;" if uc["bold"] in ("1", "true", "True", "on")
                      else "font-weight: normal;")
        if "fontFamily" in uc:
            family = str(uc["fontFamily"]).strip().replace("\\", "\\\\").replace("'", "\\'")
            ex.append(f"font-family: '{family}';")
        if "radius" in uc:
            try:
                px = f"{float(uc['radius']):g}px"
            except (TypeError, ValueError):
                px = "0px"
            ex.append(f"border-radius: {px};")
        if "italic" in uc:
            ex.append("font-style: italic;" if uc["italic"] in ("1", "true", "True", "on")
                      else "font-style: normal;")
        # underline 和 strikeout 合并为 text-decoration
        td_parts = []
        if uc.get("underline") in ("1", "true", "True", "on"):
            td_parts.append("underline")
        if uc.get("strikeout") in ("1", "true", "True", "on"):
            td_parts.append("line-through")
        if "underline" in uc or "strikeout" in uc:
            ex.append(f"text-decoration: {' '.join(td_parts) if td_parts else 'none'};")
        return ex

    def css_decl_already_in(ss_text: str, item: str) -> bool:
        """setStyleSheet 原文本里是否已有同 key:value 的 CSS 声明。

        用于把「改成又改回原值」的样式项过滤掉，避免生成重复声明的噪声补丁。
        比较忽略大小写与空格；f-string 中的动态值（如 {s}px）无法静态比较，
        不命中时保守生成编辑。
        """
        import re as _re
        m = _re.match(r"\s*([A-Za-z-]+)\s*:\s*(.+?)\s*;?\s*$", item)
        if not m:
            return False
        key = m.group(1).lower()
        val = m.group(2).strip().lower()
        for part in ss_text.split(";"):
            if ":" not in part:
                continue
            k, v = part.split(":", 1)
            if k.strip().lower() == key and v.strip().lower() == val:
                return True
        return False

    def merge_css_decls(existing: str, items: list[str]) -> str:
        """把 items 并入一段「纯声明」CSS：同名属性就地替换值，未声明的追加。

        早期实现是一律追加，导致每次改颜色都往 setStyleSheet 里堆一份
        `color: A; color: B; color: C;`——后写的虽然生效，但源码越改越脏。
        这里改成同名属性就地替换，保持声明顺序与原属性名大小写。
        """
        import re as _re
        result: list[tuple[str, str]] = []
        for part in existing.split(";"):
            if ":" not in part:
                continue
            k, v = part.split(":", 1)
            if k.strip():
                result.append((k.strip(), v.strip()))
        for item in items:
            m = _re.match(r"\s*([A-Za-z-]+)\s*:\s*(.+?)\s*;?\s*$", item)
            if not m:
                continue
            prop, val = m.group(1), m.group(2).strip()
            for i, (k, _old) in enumerate(result):
                if k.lower() == prop.lower():
                    result[i] = (k, val)      # 保留源码里的属性名写法
                    break
            else:
                result.append((prop, val))
        return "; ".join(f"{k}: {v}" for k, v in result) + ";"

    if any(p in uc for p in style_props) and widget_path and "styleSheet" not in uc:
        # 注意：用户显式编辑过 QSS 时（styleSheet 在改动集里）必须整段跳过本节。
        # 本节会给已有 setStyleSheet 的字符串「追加」声明，而 5.10 节会「整体替换」
        # 同一个节点——两者落在同一个 (行, 起列, 止列) 区间上，逐个套用会让第二次
        # 替换按旧列偏移切开已经变长的文本，生成 `setStyleSheet('a;'b;')` 这种
        # 语法都不合法的源码。显式 QSS 是用户看到的最终状态，本就应当由 5.10 全权负责。
        found_ss = False
        last_ss_line = None  # 记录该控件最后一个 setStyleSheet 的行号（含无法直接修改的）
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c = node.value
            if not (isinstance(c.func, ast.Attribute) and c.func.attr == "setStyleSheet" and c.args):
                continue
            try:
                if ast.unparse(c.func.value) != widget_path:
                    continue
            except Exception:
                continue
            # 记录调用结束行（多行调用时插入新行要在结束行之后，不能插中间）
            last_ss_line = getattr(node, "end_lineno", node.lineno)
            arg = c.args[0]
            is_str = isinstance(arg, ast.Constant) and isinstance(arg.value, str)
            is_fstring = isinstance(arg, ast.JoinedStr)
            if not (is_str or is_fstring):
                # 变量等无法修改
                found_ss = True
                skipped.append("样式：源码 setStyleSheet 用了变量，暂不自动回写（可手动编辑）")
                uncommitted_changes.update(p for p in uc if p in style_props)
                continue
            if getattr(arg, "end_lineno", arg.lineno) != arg.lineno:
                skipped.append("样式：setStyleSheet 的字符串参数跨多行，暂不自动回写（可手动编辑）")
                found_ss = True
                uncommitted_changes.update(p for p in uc if p in style_props)
                continue
            if is_str:
                # 过滤掉与源码声明等值的项（改回原值时不产生重复声明噪声）
                css_items = [it for it in build_css_extra() if not css_decl_already_in(arg.value, it)]
                if not css_items:
                    found_ss = True
                    continue
                css_extra = " ".join(css_items)
                if "{" in arg.value:
                    new_css = arg.value.rstrip() + f"\n{widget_selector} {{ {css_extra} }}"
                else:
                    # 纯声明串：同名属性就地改值，避免堆出 color: A; color: B; …
                    new_css = merge_css_decls(arg.value, css_items)
                spans.append((arg.lineno, arg.col_offset, arg.end_col_offset,
                              repr(new_css), "颜色/字号"))
            else:
                # f-string：读取原始文本，在闭合引号前追加 CSS，保留变量引用。
                # 注意 col_offset/end_col_offset 是 UTF-8 字节偏移，必须按字节
                # 切片（与 _span_replace 一致）；直接按字符切片在含中文的行上
                # 会错位，导致写回损坏的代码。
                raw_line = original[arg.lineno - 1].encode("utf-8")
                old_text = raw_line[arg.col_offset:arg.end_col_offset].decode("utf-8")
                css_items = [it for it in build_css_extra() if not css_decl_already_in(old_text, it)]
                if not css_items:
                    found_ss = True
                    continue
                css_extra = " ".join(css_items)
                content = old_text[:-1]  # 去掉闭合引号
                sep = " " if content.rstrip().endswith(";") else "; "
                # ---- 新追加内容必须对 f-string 语法安全（只转义新内容，不动原文）----
                # 1) 反斜杠翻倍：保持 Python 字符串求值后逐字符等于目标 CSS 文本；
                # 2) 大括号成对转义（{{ -> {）：防止样式值被当作 f-string 表达式求值；
                # 3) 与定界引号相同的引号做反斜杠转义（字面量部分合法），
                #    防止样式值里的引号提前闭合整段字符串。
                delim = ""
                qpos = -1
                for ch in ('"', "'"):
                    p = old_text.find(ch)
                    if p >= 0 and (qpos < 0 or p < qpos):
                        qpos = p
                if qpos >= 0:
                    delim = old_text[qpos]
                triple = bool(delim) and old_text[qpos:qpos + 3] == delim * 3
                safe_extra = css_extra.replace("\\", "\\\\")
                safe_extra = safe_extra.replace("{", "{{").replace("}", "}}")
                if delim and not triple:
                    safe_extra = safe_extra.replace(delim, "\\" + delim)
                if "{" in old_text:
                    rule = f"{widget_selector} {{{{ {safe_extra} }}}}"
                    new_text = content + sep + rule + old_text[-1]
                else:
                    new_text = content + sep + safe_extra + old_text[-1]
                spans.append((arg.lineno, arg.col_offset, arg.end_col_offset,
                              new_text, "颜色/字号"))
            found_ss = True
        if not found_ss:
            # 没有可直接修改的 setStyleSheet：新增一行注入样式。
            # 关键：若源码已有 setStyleSheet（如 f-string），必须插在它之后，
            # 否则会被后面的 setStyleSheet 覆盖。
            css = " ".join(build_css_extra())
            anchor = last_ss_line or (getattr(creation_stmt, "end_lineno", None) or src_line)
            inserts.append((anchor, f'{widget_path}.setStyleSheet("{css}")',
                            "颜色/字号（新增样式表）"))
    elif any(p in uc for p in style_props) and "styleSheet" in uc:
        skipped.append("颜色/字号：已同时手工编辑 QSS，样式由「样式表」一项统一回写，此处不再追加")
        uncommitted_changes.update(p for p in uc if p in style_props)

    # 5) 布局边距/间距/拉伸
    # 思路：源码里「布局变量.addWidget(控件路径, ...)」一行同时暴露了布局变量
    # 和控件归属。先找到它反推出布局变量，再定位该变量的 setContentsMargins/
    # setSpacing 调用改值；源码没写就插在 addWidget 之前；stretch 直接改 addWidget。
    lay_props = {"marginL", "marginT", "marginR", "marginB", "spacing", "stretch"}
    lay_changed = [p for p in uc if p in lay_props]
    if lay_changed and widget_path:
        layout_var = None
        addwidget: ast.Call | None = None
        addwidget_stmt: ast.Expr | None = None
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c2 = node.value
            if not (isinstance(c2.func, ast.Attribute) and c2.func.attr == "addWidget" and c2.args):
                continue
            try:
                if ast.unparse(c2.args[0]) != widget_path:
                    continue
            except Exception:
                continue
            layout_var = ast.unparse(c2.func.value)
            addwidget = c2
            addwidget_stmt = node
            break

        if layout_var is not None and addwidget is not None:
            margins = current.get("layoutMargin")
            spacing = current.get("layoutSpacing")
            found_margin = False
            found_spacing = False
            for node in scoped_nodes():
                if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                    continue
                c2 = node.value
                if not isinstance(c2.func, ast.Attribute):
                    continue
                try:
                    if ast.unparse(c2.func.value) != layout_var:
                        continue
                except Exception:
                    continue
                if c2.func.attr == "setContentsMargins" and margins is not None:
                    for i, mv in enumerate(margins):
                        try:
                            an = c2.args[i]
                        except IndexError:
                            continue
                        if isinstance(an, ast.Constant) and isinstance(an.value, (int, float)):
                            spans.append((an.lineno, an.col_offset, an.end_col_offset,
                                         str(int(mv)), "布局边距"))
                    found_margin = True
                elif c2.func.attr == "setSpacing" and spacing is not None:
                    an = c2.args[0]
                    if isinstance(an, ast.Constant) and isinstance(an.value, (int, float)):
                        spans.append((an.lineno, an.col_offset, an.end_col_offset,
                                     str(int(spacing)), "布局间距"))
                    found_spacing = True

            # 缺失的边距/间距：仅当对应属性确实被改过才补，插在 addWidget 之前
            margin_changed = any(p in lay_changed for p in
                                 ("marginL", "marginT", "marginR", "marginB"))
            spacing_changed = "spacing" in lay_changed
            missing_lines: list[str] = []
            if not found_margin and margins is not None and margin_changed:
                missing_lines.append(
                    f"{layout_var}.setContentsMargins"
                    f"({int(margins[0])}, {int(margins[1])}, {int(margins[2])}, {int(margins[3])})"
                )
            if not found_spacing and spacing is not None and spacing_changed:
                missing_lines.append(f"{layout_var}.setSpacing({int(spacing)})")
            if missing_lines:
                inserts_before.append((addwidget_stmt.lineno, nl.join(missing_lines),
                                       "布局边距/间距（新增）"))

            # stretch：改 addWidget 的 stretch 参数。
            # 只有「盒式布局」的 addWidget 才接受 stretch（QBoxLayout 家族）。
            # QGridLayout.addWidget(w, row, col) / QStackedLayout.addWidget(w) 都不接受，
            # 硬加 `, stretch=N)` 会生成启动即 TypeError 的源码；宁可跳过并提示。
            if "stretch" in lay_changed:
                box_layouts = {"QHBoxLayout", "QVBoxLayout", "QBoxLayout"}
                layout_type = current.get("parentLayoutType")
                kw = next((k for k in addwidget.keywords if k.arg == "stretch"), None)
                # 布局类型未知（旧探针/单控件补丁）时退回结构判断：
                # 只有 addWidget(控件) 单实参形式才可能是盒式布局。
                box_ok = (layout_type in box_layouts) if layout_type \
                    else (len(addwidget.args) <= 1)
                if not box_ok:
                    skipped.append(
                        f"拉伸：{layout_type or '该布局'} 的 addWidget 不接受 stretch，需手动处理")
                    uncommitted_changes.add("stretch")
                else:
                    stretch_val = int(float(uc["stretch"]))
                    if kw is not None and isinstance(kw.value, ast.Constant):
                        spans.append((kw.value.lineno, kw.value.col_offset,
                                     kw.value.end_col_offset, str(stretch_val), "拉伸"))
                    else:
                        # 把右括号替换成 ", stretch=N)"，保留括号闭合
                        endp = addwidget.end_col_offset
                        spans.append((addwidget.end_lineno, endp - 1, endp,
                                     f", stretch={stretch_val})", "拉伸"))
        else:
            skipped.append(f"布局：未找到 {widget_path}.addWidget 归属，{', '.join(lay_changed)} 需手动修改")
            uncommitted_changes.update(lay_changed)
    elif lay_changed:
        skipped.append("布局：创建语句无可识别控件路径，未回写布局参数")
        uncommitted_changes.update(lay_changed)

    # 5.5) 文字对齐（setAlignment）
    if "alignment" in uc and widget_path:
        align_val = uc["alignment"]
        # 运行时 alignment 是整数，回写时包成 Qt.AlignmentFlag(N)
        align_repr = f"Qt.AlignmentFlag({align_val})"
        found_align = False
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c3 = node.value
            if not (isinstance(c3.func, ast.Attribute) and c3.func.attr == "setAlignment" and c3.args):
                continue
            try:
                if ast.unparse(c3.func.value) != widget_path:
                    continue
            except Exception:
                continue
            # 第一个参数可能是 Qt.AlignmentFlag 的位或，直接替换整个第一个参数
            arg0 = c3.args[0]
            spans.append((arg0.lineno, arg0.col_offset, arg0.end_col_offset,
                          align_repr, "文字对齐"))
            found_align = True
        if not found_align:
            # 没有 setAlignment：在构造函数后新增
            anchor = getattr(creation_stmt, "end_lineno", None) or src_line
            inserts.append((anchor, f'{widget_path}.setAlignment({align_repr})',
                            "文字对齐（新增）"))

    # 5.6) SVG 描边颜色/宽度回写
    if ("svgStroke" in uc or "svgStrokeWidth" in uc) and widget_path:
        import re as _re
        # 只使用该控件 setText(...) 或创建参数中的 SVG 字符串；不跨控件回退。
        svg_nodes: list[ast.Constant] = []
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c6 = node.value
            if not (isinstance(c6.func, ast.Attribute) and c6.func.attr == "setText" and c6.args):
                continue
            try:
                if ast.unparse(c6.func.value) != widget_path:
                    continue
            except Exception:
                continue
            for sub in ast.walk(c6):
                if isinstance(sub, ast.Constant) and isinstance(sub.value, str) and "<svg" in sub.value:
                    svg_nodes.append(sub)
        if not svg_nodes and creation is not None:
            for sub in ast.walk(creation):
                if isinstance(sub, ast.Constant) and isinstance(sub.value, str) and "<svg" in sub.value:
                    svg_nodes.append(sub)
        if svg_nodes:
            # 取第一个 SVG 字符串（通常是创建时传入的）
            sn = svg_nodes[0]
            new_val = sn.value
            if "svgStroke" in uc:
                new_val = _re.sub(r'stroke="[^"]*"', f'stroke="{uc["svgStroke"]}"', new_val, count=1)
            if "svgStrokeWidth" in uc:
                new_val = _re.sub(r'stroke-width="[^"]*"', f'stroke-width="{uc["svgStrokeWidth"]}"', new_val, count=1)
            if new_val != sn.value:
                spans.append((sn.lineno, sn.col_offset, sn.end_col_offset,
                              repr(new_val), "SVG 描边"))
        else:
            skipped.append("SVG 描边：未找到源码中的 SVG 字符串常量（可能是变量或 f-string，需手动修改）")
            uncommitted_changes.update(p for p in ("svgStroke", "svgStrokeWidth") if p in uc)

    # 5.7) 图片路径回写
    # 支持直接 QPixmap 路径及 setPixmap(icon.pixmap(...)) 的 QIcon 路径追溯。
    def path_constant(expr: ast.AST) -> ast.Constant | None:
        values = [n for n in ast.walk(expr)
                  if isinstance(n, ast.Constant) and isinstance(n.value, str)]
        if len(values) == 1:
            return values[0]
        pathish = [n for n in values if "/" in n.value or "\\" in n.value
                   or bool(os.path.splitext(n.value)[1])]
        return pathish[0] if len(pathish) == 1 else None

    def image_replacement(new_path: str, original_path: str | None,
                          old_literal: str) -> tuple[str | None, str]:
        """返回 (替换后的源码字面量, 说明)。返回 None 表示这次改动不能安全落盘。

        能确定原图位置、且新图确实存在时：把新图复制到原图所在目录，源码里改写为
        保留原相对目录的路径 —— 换台机器仍然可用。
        否则（不知道原图位置 / 新图文件不存在）：按用户明确选择的路径原样写入，
        此时**不会**复制图片文件，说明里必须讲清楚，避免用户以为图片也跟着走了。
        """
        if original_path and os.path.isfile(new_path):
            target_path = os.path.join(os.path.dirname(original_path), os.path.basename(new_path))
            if not add_file_copy(new_path, target_path):
                return None, "图片路径：该目标位置已被另一张新图占用，未回写"
            return repr(replacement_path(old_literal, new_path, target_path)), "图片文件（已复制到原目录）"
        return repr(new_path), "图片路径（未复制图片文件，按所选路径原样写入）"

    if "pixmapPath" in uc and widget_path:
        new_src_path = uc["pixmapPath"]
        orig_path = current.get("originalPixmapPath")
        found_pix = False
        icon_var = None
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c4 = node.value
            if not (isinstance(c4.func, ast.Attribute) and c4.func.attr == "setPixmap" and c4.args):
                continue
            try:
                if ast.unparse(c4.func.value) != widget_path:
                    continue
            except Exception:
                continue
            arg0 = c4.args[0]
            if isinstance(arg0, ast.Call) and isinstance(arg0.func, ast.Name) and arg0.func.id == "QPixmap":
                if arg0.args and isinstance(arg0.args[0], ast.Constant) and isinstance(arg0.args[0].value, str):
                    inner = arg0.args[0]
                    repl, note = image_replacement(new_src_path, orig_path, inner.value)
                    found_pix = True
                    if repl is not None:
                        spans.append((inner.lineno, inner.col_offset, inner.end_col_offset, repl, note))
                    else:
                        skipped.append(note)
                        uncommitted_changes.add("pixmapPath")
                    break
            if isinstance(arg0, ast.Call) and isinstance(arg0.func, ast.Attribute) and arg0.func.attr == "pixmap":
                try:
                    icon_var = ast.unparse(arg0.func.value)
                except Exception:
                    icon_var = None
        if not found_pix and icon_var:
            for node in scoped_nodes():
                if not isinstance(node, ast.Assign) or not node.targets:
                    continue
                try:
                    if ast.unparse(node.targets[0]) != icon_var:
                        continue
                except Exception:
                    continue
                if isinstance(node.value, ast.Call) and isinstance(node.value.func, ast.Name) \
                        and node.value.func.id == "QIcon" and node.value.args:
                    str_const = path_constant(node.value.args[0])
                    if str_const is not None:
                        repl, note = image_replacement(new_src_path, orig_path, str_const.value)
                        found_pix = True
                        if repl is not None:
                            spans.append((str_const.lineno, str_const.col_offset,
                                          str_const.end_col_offset, repl, note))
                        else:
                            skipped.append(note)
                            uncommitted_changes.add("pixmapPath")
                        break
                if isinstance(node.value, ast.Call) and isinstance(node.value.func, ast.Name) \
                        and node.value.func.id == "QIcon":
                    for n2 in scoped_nodes():
                        if not (isinstance(n2, ast.Expr) and isinstance(n2.value, ast.Call)):
                            continue
                        cc = n2.value
                        if not (isinstance(cc.func, ast.Attribute) and cc.func.attr == "addFile" and cc.args):
                            continue
                        try:
                            if ast.unparse(cc.func.value) != icon_var:
                                continue
                        except Exception:
                            continue
                        inner = path_constant(cc.args[0])
                        if inner is not None:
                            repl, note = image_replacement(new_src_path, orig_path, inner.value)
                            found_pix = True
                            if repl is not None:
                                spans.append((inner.lineno, inner.col_offset, inner.end_col_offset, repl, note))
                            else:
                                skipped.append(note)
                                uncommitted_changes.add("pixmapPath")
                            break
                    if found_pix:
                        break
        if not found_pix:
            skipped.append('图片路径：未找到可安全定位的 QPixmap/QIcon 路径，需手动修改')
            uncommitted_changes.add("pixmapPath")

    # 5.75) 按钮/工具按钮图标路径回写
    if "iconPath" in uc and widget_path:
        new_icon_path = uc["iconPath"]
        orig_icon_path = current.get("originalIconPath")
        found_icon = False
        icon_var = None
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            cicon = node.value
            if not (isinstance(cicon.func, ast.Attribute) and cicon.func.attr == "setIcon" and cicon.args):
                continue
            try:
                if ast.unparse(cicon.func.value) != widget_path:
                    continue
            except Exception:
                continue
            arg = cicon.args[0]
            if isinstance(arg, ast.Call) and isinstance(arg.func, ast.Name) \
                    and arg.func.id == "QIcon" and arg.args:
                str_const = path_constant(arg.args[0])
                if str_const is not None:
                    repl, note = image_replacement(new_icon_path, orig_icon_path, str_const.value)
                    found_icon = True
                    if repl is not None:
                        spans.append((str_const.lineno, str_const.col_offset,
                                      str_const.end_col_offset, repl, note))
                    else:
                        skipped.append(note)
                        uncommitted_changes.add("iconPath")
            elif isinstance(arg, ast.Name):
                icon_var = arg.id
            if found_icon:
                break
        if not found_icon and icon_var:
            for node in scoped_nodes():
                if not isinstance(node, ast.Assign) or not node.targets:
                    continue
                try:
                    if ast.unparse(node.targets[0]) != icon_var:
                        continue
                except Exception:
                    continue
                val = node.value
                if isinstance(val, ast.Call) and isinstance(val.func, ast.Name) \
                        and val.func.id == "QIcon" and val.args:
                    str_const = path_constant(val.args[0])
                    if str_const is not None:
                        repl, note = image_replacement(new_icon_path, orig_icon_path, str_const.value)
                        found_icon = True
                        if repl is not None:
                            spans.append((str_const.lineno, str_const.col_offset,
                                          str_const.end_col_offset, repl, note))
                        else:
                            skipped.append(note)
                            uncommitted_changes.add("iconPath")
                        break
        if not found_icon:
            skipped.append('图标路径：未找到可安全定位的 QIcon 路径，需手动修改')
            uncommitted_changes.add("iconPath")

    # 5.8) scaledContents（图片自适应）
    if "scaledContents" in uc and widget_path:
        sc_val = "True" if uc["scaledContents"] in ("1", "true", "True", "on") else "False"
        found_sc = False
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c5 = node.value
            if not (isinstance(c5.func, ast.Attribute) and c5.func.attr == "setScaledContents" and c5.args):
                continue
            try:
                if ast.unparse(c5.func.value) != widget_path:
                    continue
            except Exception:
                continue
            arg0 = c5.args[0]
            spans.append((arg0.lineno, arg0.col_offset, arg0.end_col_offset,
                          sc_val, "图片自适应"))
            found_sc = True
        if not found_sc:
            anchor = getattr(creation_stmt, "end_lineno", None) or src_line
            inserts.append((anchor, f'{widget_path}.setScaledContents({sc_val})',
                            "图片自适应（新增）"))

    # 5.85) 图片显示尺寸（pixmapWidth/pixmapHeight）
    # 主要处理 setPixmap(icon.pixmap(w, h)) 形式，修改 w/h 参数
    if ("pixmapWidth" in uc or "pixmapHeight" in uc) and widget_path:
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c6 = node.value
            if not (isinstance(c6.func, ast.Attribute) and c6.func.attr == "setPixmap" and c6.args):
                continue
            try:
                if ast.unparse(c6.func.value) != widget_path:
                    continue
            except Exception:
                continue
            arg0 = c6.args[0]
            # setPixmap(icon.pixmap(w, h)) —— 修改 w/h 参数
            if isinstance(arg0, ast.Call) and isinstance(arg0.func, ast.Attribute) and arg0.func.attr == "pixmap":
                if "pixmapWidth" in uc and len(arg0.args) >= 1 and isinstance(arg0.args[0], ast.Constant):
                    spans.append((arg0.args[0].lineno, arg0.args[0].col_offset,
                                  arg0.args[0].end_col_offset, str(int(float(uc["pixmapWidth"]))),
                                  "图片宽度"))
                if "pixmapHeight" in uc and len(arg0.args) >= 2 and isinstance(arg0.args[1], ast.Constant):
                    spans.append((arg0.args[1].lineno, arg0.args[1].col_offset,
                                  arg0.args[1].end_col_offset, str(int(float(uc["pixmapHeight"]))),
                                  "图片高度"))

    # 5.9) 通用属性回写（windowTitle/enabled/toolTip/placeholderText/checked/value/尺寸约束）
    simple_setters = {
        "windowTitle": ("setWindowTitle", "窗口标题", True),
        "enabled": ("setEnabled", "启用状态", False),
        "windowOpacity": ("setWindowOpacity", "窗口透明度", False),
        # visible 不在这里：下方有专属分支（处理 setVisible/setHidden 与语义翻转），加词条会插两遍
        "toolTip": ("setToolTip", "工具提示", True),
        "placeholderText": ("setPlaceholderText", "占位符文本", True),
        "checked": ("setChecked", "选中状态", False),
        "value": ("setValue", "数值", False),
    }
    for prop, (method, note, is_str) in simple_setters.items():
        if prop not in uc or not widget_path:
            continue
        val = uc[prop]
        if is_str:
            val_repr = repr(val)
        elif prop in ("enabled", "checked"):
            val_repr = "True" if val in ("1", "true", "True", "on") else "False"
        elif prop == "windowOpacity":
            # 透明度是小数（0.0~1.0），走 int() 会被截成 0/1
            val_repr = str(round(float(val), 2))
        else:
            val_repr = str(int(float(val)))
        found = False
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c6 = node.value
            if not (isinstance(c6.func, ast.Attribute) and c6.func.attr == method and c6.args):
                continue
            try:
                if ast.unparse(c6.func.value) != widget_path:
                    continue
            except Exception:
                continue
            arg0 = c6.args[0]
            spans.append((arg0.lineno, arg0.col_offset, arg0.end_col_offset,
                          val_repr, note))
            found = True
        if not found:
            anchor = getattr(creation_stmt, "end_lineno", None) or src_line
            inserts.append((anchor, f'{widget_path}.{method}({val_repr})',
                            f"{note}（新增）"))

    # 5.10) 最小/最大尺寸回写
    size_props = {
        "minimumWidth": ("setMinimumWidth", "最小宽度"),
        "minimumHeight": ("setMinimumHeight", "最小高度"),
        "maximumWidth": ("setMaximumWidth", "最大宽度"),
        "maximumHeight": ("setMaximumHeight", "最大高度"),
    }
    for prop, (method, note) in size_props.items():
        if prop not in uc or not widget_path:
            continue
        val = str(max(0, int(float(uc[prop]))))
        found = False
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c7 = node.value
            if not (isinstance(c7.func, ast.Attribute) and c7.func.attr == method and c7.args):
                continue
            try:
                if ast.unparse(c7.func.value) != widget_path:
                    continue
            except Exception:
                continue
            arg0 = c7.args[0]
            spans.append((arg0.lineno, arg0.col_offset, arg0.end_col_offset,
                          val, note))
            found = True
        if not found:
            anchor = getattr(creation_stmt, "end_lineno", None) or src_line
            inserts.append((anchor, f'{widget_path}.{method}({val})',
                            f"{note}（新增）"))

    # 5.10) styleSheet 直接编辑（替换整个 setStyleSheet 参数）
    if "styleSheet" in uc and widget_path:
        ss_val = uc["styleSheet"]
        found_ss = False
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c8 = node.value
            if not (isinstance(c8.func, ast.Attribute) and c8.func.attr == "setStyleSheet" and c8.args):
                continue
            try:
                if ast.unparse(c8.func.value) != widget_path:
                    continue
            except Exception:
                continue
            arg0 = c8.args[0]
            # f-string 或复杂表达式不直接替换，跳过
            if isinstance(arg0, ast.Constant) and isinstance(arg0.value, str):
                spans.append((arg0.lineno, arg0.col_offset, arg0.end_col_offset,
                              repr(ss_val), "样式表"))
                found_ss = True
            elif isinstance(arg0, ast.JoinedStr):
                skipped.append("样式表：setStyleSheet 使用了 f-string/变量，需手动修改")
                uncommitted_changes.add("styleSheet")
                found_ss = True
        if not found_ss:
            anchor = getattr(creation_stmt, "end_lineno", None) or src_line
            inserts.append((anchor, f'{widget_path}.setStyleSheet({repr(ss_val)})',
                            "样式表（新增）"))

    # 5.11) visible 可见性
    if "visible" in uc and widget_path:
        vis_val = "True" if uc["visible"] in ("1", "true", "True", "on") else "False"
        found_vis = False
        for node in scoped_nodes():
            if not (isinstance(node, ast.Expr) and isinstance(node.value, ast.Call)):
                continue
            c9 = node.value
            if not (isinstance(c9.func, ast.Attribute) and c9.func.attr in ("setVisible", "setHidden") and c9.args):
                continue
            try:
                if ast.unparse(c9.func.value) != widget_path:
                    continue
            except Exception:
                continue
            arg0 = c9.args[0]
            if isinstance(arg0, ast.Constant):
                # setHidden(True) 等价于 setVisible(False)
                if c9.func.attr == "setHidden":
                    real_val = "False" if vis_val == "True" else "True"
                else:
                    real_val = vis_val
                spans.append((arg0.lineno, arg0.col_offset, arg0.end_col_offset,
                              real_val, "可见性"))
                found_vis = True
        if not found_vis:
            anchor = getattr(creation_stmt, "end_lineno", None) or src_line
            inserts.append((anchor, f'{widget_path}.setVisible({vis_val})',
                            "可见性（新增）"))

    if not widget_path:
        path_dependent = {p for p in uc if p not in ("text", "plainText")
                          and not str(p).startswith("richSegment:")}
        if path_dependent:
            skipped.append("创建语句没有可识别的控件路径，相关属性未生成回写")
            uncommitted_changes.update(path_dependent)

    if file_copy_conflicts:
        skipped.extend(file_copy_conflicts)
        uncommitted_changes.update(p for p in ("pixmapPath", "iconPath") if p in uc)

    # 同区间去重（结构性兜底）：同一 (行, 起列, 止列) 上只允许一条编辑。
    # 一旦有两条，套用第二条时用的还是旧列偏移，会把已经变长/变短的文本切错，
    # 产出 `setStyleSheet('a;'b;')`、`setText('<svg/>')` 这类语法都不合法的源码。
    # 各段落职责本应互斥，这里做最后一道保险：保留先注册的那条并提示。
    deduped_spans: list[tuple[int, int, int, str, str]] = []
    seen_ranges: set[tuple[int, int, int]] = set()
    for span in spans:
        rng = (span[0], span[1], span[2])
        if rng in seen_ranges:
            skipped.append(f"{span[4]}：与同一位置的其它编辑重叠，已保留优先项（避免写坏源码）")
            uncommitted_changes.update(uc)
            continue
        seen_ranges.add(rng)
        deduped_spans.append(span)
    spans = deduped_spans

    # 按行、按列倒序把单行 span 合成到原始行上
    by_line: dict[int, list[tuple[int, int, str]]] = {}
    notes: dict[int, str] = {}
    for lineno, col0, col1, repl, note in spans:
        by_line.setdefault(lineno, []).append((col0, col1, repl))
        notes.setdefault(lineno, note)

    edits: list[dict[str, Any]] = []
    for lineno, cols in by_line.items():
        src_line_text = original[lineno - 1]
        new_text = src_line_text
        for col0, col1, repl in sorted(cols, key=lambda t: t[0], reverse=True):
            new_text = _span_replace(new_text, col0, col1, repl)
        if new_text == src_line_text:
            continue
        edits.append({
            "line": lineno,
            "old": src_line_text,
            "new": new_text,
            "note": notes.get(lineno, ""),
        })

    # 多行整块替换
    for sl, sc, el, ec, repl, note in ml_spans:
        # old: 从 start 行到 end 行的完整文本
        old_block = nl.join(original[sl - 1:el])
        # new: start 行保留 sc 之前 + repl + end 行保留 ec 之后
        before = original[sl - 1].encode("utf-8")[:sc].decode("utf-8")
        after = original[el - 1].encode("utf-8")[ec:].decode("utf-8")
        new_block = before + repl + after
        edits.append({
            "line": sl,
            "endLine": el,
            "old": old_block,
            "new": new_block,
            "note": note + "（多行合并为单行）",
        })

    # 插入新行（在锚点行之后）。
    # 注意 reversed()：apply_patch 对同一行按列表顺序逐个 lines[pos:pos] = ...，
    # 后插的会落在前面（每次都在同一位置插入），最终文件顺序与这里相反。
    # 反向生成，落盘后才是「先算出的语句在前」，与源码阅读顺序一致。
    for after_line, text, note in reversed(inserts):
        ind = indent_of(after_line)
        edits.append({
            "line": after_line,
            "insertAfter": True,
            "old": "",
            "new": ind + text,
            "note": note,
        })

    # 插入新行（在锚点行之前，缩进与锚点一致）；同样需要 reversed()，理由同上
    for before_line, text, note in reversed(inserts_before):
        ind = indent_of(before_line)
        body = nl.join(ind + t for t in text.split(nl))
        edits.append({
            "line": before_line,
            "insertBefore": True,
            "old": "",
            "new": body,
            "note": note,
        })

    edits.sort(key=lambda e: e["line"])

    return {
        "id": f"q{id(widget):x}",
        "file": os.path.abspath(src_file),
        "widget": widget_path or "<匿名>",
        "edits": edits,
        "skipped": skipped,
        "file_copies": file_copies,
        "conflicts": list(file_copy_conflicts),
        "_lines": lines,
        "_encoding": encoding,
        "_committed_changes": [p for p in uc if p not in uncommitted_changes],
        "_rename_def_line": rename_def_line,
    }


def _backup_root() -> str:
    """默认备份根目录（未指定工程数据目录时的兜底位置）。"""
    base = os.environ.get("APPDATA") or os.environ.get("XDG_DATA_HOME") or os.path.expanduser("~")
    return os.path.join(base, "QScope", "backup")


def prune_backups(root: str, keep: int = 50, protected: set[str] | None = None) -> int:
    """清理备份，返回删除的份数。

    ⚠ protected 是必须的：改动历史靠备份目录实现「回退到这次之前」，
    如果这里按数量一概清理，旧历史指向的备份就会凭空消失、回退按钮变成坏的。
    调用方（runtime）把历史里引用过的目录名传进来，这些一律保留。

    其余按修改时间保留最近 keep 份 —— 兜底防止长期使用无限堆积。
    """
    import shutil as _sh
    protected = protected or set()
    try:
        if not os.path.isdir(root):
            return 0
        items = [os.path.join(root, d) for d in os.listdir(root)]
        items = [p for p in items if os.path.isdir(p) and os.path.basename(p) not in protected]
        items.sort(key=lambda p: os.path.getmtime(p), reverse=True)
        removed = 0
        for p in items[keep:]:
            _sh.rmtree(p, ignore_errors=True)
            removed += 1
        return removed
    except Exception:
        return 0


def backup_before_write(path: str, root: str | None = None) -> str | None:
    """落盘前把即将被覆盖的源文件另存一份，返回备份目录；失败返回 None。

    为什么需要这道保险：回写只能保证「生成可解析的源码」，**不保证运行时语义等价**
    （有差异预览，但预览看不出的问题只有跑起来才知道）。用户工程若不在版本控制下，
    一次语义写错就没有退路。

    根目录由调用方给（按工程隔离：<工程数据目录>\\backup），给了兜底位置也照旧能用。
    备份放在 QScope 自己的目录，不往用户工程里塞 .bak —— 不污染别人的源码树，
    也不影响他们的 .gitignore 与打包。
    """
    try:
        if not os.path.isfile(path):
            return None
        root = root or _backup_root()
        stamp = time.strftime("%Y%m%d-%H%M%S") + f"-{int(time.time() * 1000) % 1000:03d}"
        # 目录名里带上原路径的短哈希：只靠「时间戳 + 文件基名」时，同一毫秒内备份
        # 两个同名文件（如 ui/main.py 与 tools/main.py）会互相覆盖，回退时把内容
        # 写到错误的位置。哈希只取 8 位，够区分，也不至于让目录名难认。
        tag = hashlib.sha1(
            os.path.abspath(path).encode("utf-8", "replace")).hexdigest()[:8]
        out = os.path.join(root, f"{stamp}-{tag}-{os.path.basename(path)}")
        os.makedirs(out, exist_ok=True)
        shutil.copy2(path, os.path.join(out, os.path.basename(path)))
        with open(os.path.join(out, "manifest.txt"), "w", encoding="utf-8") as f:
            f.write(f"备份文件\t{os.path.basename(path)}\n原路径\t{path}\n")
        return out
    except Exception:
        return None   # 备份失败不阻断回写，但会在结果消息里体现出来


def _sorted_edits_desc(edits: list[dict[str, Any]]) -> list[dict[str, Any]]:
    """倒序处理：行号从大到小；同一行按 insertAfter -> 替换 -> insertBefore。"""
    return sorted(
        edits,
        key=lambda e: (e["line"], 2 if e.get("insertAfter") else
                       (0 if e.get("insertBefore") else 1)),
        reverse=True,
    )


def _simulate(lines_in: list[str], edits: list[dict[str, Any]], nl: str,
              verify_old: bool = True) -> tuple[bool, str]:
    """在内存里把编辑套用到行数组上（不落盘）。

    返回 (是否成功, 失败原因)。成功时 lines_in 被就地改写为结果。
    写前校验与落盘共用同一段逻辑，避免两处实现漂移。
    """
    for ed in _sorted_edits_desc(edits):
        new_lines = ed["new"].split(nl)

        if ed.get("insertAfter"):
            pos = ed["line"]  # 插到第 line 行之后 = 0 号位 line
            if pos < 0 or pos > len(lines_in):
                return False, f"插入位置（第 {ed['line']} 行后）不存在"
            lines_in[pos:pos] = new_lines
            continue

        if ed.get("insertBefore"):
            pos = ed["line"] - 1  # 插到第 line 行之前 = 0 号位 line-1
            if pos < 0 or pos > len(lines_in):
                return False, f"插入位置（第 {ed['line']} 行前）不存在"
            lines_in[pos:pos] = new_lines
            continue

        idx = ed["line"] - 1
        end_line = ed.get("endLine", ed["line"])
        end_idx = end_line - 1
        if idx < 0 or end_idx >= len(lines_in):
            return False, f"第 {ed['line']} 行已不存在"
        if verify_old:
            old_check = (lines_in[idx] if end_line == ed["line"]
                         else nl.join(lines_in[idx:end_idx + 1]))
            if old_check != ed["old"]:
                return False, f"第 {ed['line']} 行已被外部修改，放弃回写（请重新检查）"
        lines_in[idx:end_idx + 1] = new_lines
    return True, ""


def _syntax_ok(text: str, path: str) -> tuple[bool, str]:
    """回写结果必须仍可解析。这是最后一道防线：宁可拒绝写入，
    也不能把用户的工程改成跑不起来的样子（列偏移算错、多处编辑互相叠加
    都会生成语法错误的源码，而这类问题在生成阶段很难穷举拦截）。"""
    try:
        ast.parse(text, filename=path)
    except SyntaxError as e:
        return False, (f"回写结果存在语法错误（第 {e.lineno} 行），已放弃写入以免破坏源码：{e.msg}")
    except Exception as e:  # 极端情况：解析器自身异常也不写
        return False, f"回写结果无法校验，已放弃写入：{e!r}"
    return True, ""


def validate_patch(patch: dict[str, Any]) -> tuple[bool, str]:
    """只在内存中校验补丁，供多文件事务写入前做全量检查。"""
    path = patch["file"]
    try:
        lines, nl = _read_lines_for(path, patch.get("_encoding"))
    except OSError as e:
        return False, f"读取源码失败：{e}"
    work = list(lines)
    ok, msg = _simulate(work, patch.get("edits", []), nl)
    if not ok:
        return False, msg
    return _syntax_ok(nl.join(work), path)


def apply_patch(patch: dict[str, Any], perform_copies: bool = True,
                backup_root: str | None = None) -> tuple[bool, str]:
    """写回文件。写前重新读盘，校验 old 行未被外部改动；编码与原文件保持一致。"""
    if patch.get("conflicts"):
        return False, "补丁存在图片目标冲突，已放弃写入"
    copy_targets: dict[str, str] = {}
    for copy in patch.get("file_copies", []):
        target = os.path.normcase(os.path.realpath(os.path.abspath(copy["to"])))
        source = os.path.normcase(os.path.realpath(os.path.abspath(copy["from"])))
        previous = copy_targets.setdefault(target, source)
        if previous != source:
            return False, f"图片目标冲突，已放弃写入：{copy['to']}"
    path = patch["file"]
    encoding = patch.get("_encoding")
    try:
        lines, nl = _read_lines_for(path, encoding)
    except OSError as e:
        return False, f"读取源码失败：{e}"

    ok, msg = _simulate(lines, patch["edits"], nl)
    if not ok:
        return False, msg
    ok, msg = _syntax_ok(nl.join(lines), path)
    if not ok:
        return False, msg

    # 先备份原件，再复制图片、写源码。顺序很重要：
    # 备份必须在任何写动作之前完成，否则备份到的就是改过的内容。
    backup_dir = backup_before_write(path, backup_root)
    # 交给调用方（runtime）写进改动历史，回退时按这个目录找回原件。
    # 清理备份的活也交给调用方做——只有它知道哪些备份还被历史引用着。
    patch["_backup_dir"] = backup_dir

    # 先复制图片（图片替换：新图复制到原目录），再写源码——
    # 复制失败时源码保持原样，避免出现「源码已改、图片没到位」的中间状态。
    copied = 0
    if perform_copies:
        for fc in patch.get("file_copies", []):
            try:
                src_file = fc["from"]
                dst_file = fc["to"]
                if not os.path.isfile(src_file):
                    return False, f"图片不存在，源码未写入：{src_file}"
                os.makedirs(os.path.dirname(dst_file), exist_ok=True)
                shutil.copy2(src_file, dst_file)
                copied += 1
            except Exception as e:
                return False, f"复制图片失败（源码未写入）：{e}"

    # 写回时保持原文件编码：utf-8-sig 的 BOM 由编码器自动补回；
    # 未知编码（旧补丁）按 utf-8 并保留原有 BOM，行为与历史版本一致。
    tmp = path + ".qscope_tmp"
    enc = encoding or "utf-8"
    if enc == "utf-8-sig":
        encoded = nl.join(lines).encode("utf-8-sig")
    else:
        encoded = nl.join(lines).encode(enc, errors="replace")
        if enc == "utf-8" and _has_utf8_bom(path):
            encoded = b"\xef\xbb\xbf" + encoded
    with open(tmp, "wb") as f:
        f.write(encoded)
    os.replace(tmp, path)

    msg = f"已写入 {len(patch['edits'])} 处改动 -> {path}"
    if copied:
        msg += f"，已复制 {copied} 张图片到工程目录"
    msg += f"；原文件已备份到 {backup_dir}" if backup_dir else "；⚠ 备份失败（可手动留存原件后再改）"
    return True, msg
