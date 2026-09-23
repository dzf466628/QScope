# -*- coding: utf-8 -*-
"""源码回写：把运行时改到的属性，映射回创建该控件的源码行。

策略（只做"定位已有语句、替换其字面量"，不新增语句、不动缩进）：
  - text：构造调用里的字符串字面量；否则找就近的 setText("...")
  - 几何：就近的 move(x,y) / resize(w,h) / setGeometry(x,y,w,h) 实参

注意：Python ast 的 col_offset/end_col_offset 是 UTF-8 字节偏移，
非 ASCII 行必须按字节切片。同一行多处替换先按列倒序合成到原始行上，
diff 里 old 永远是磁盘原始内容。写回前重新读盘校验 old 行未变。
"""
from __future__ import annotations

import ast
import os
from typing import Any


def _widget_path(target: ast.AST) -> str | None:
    """Assign 左值 -> 'self.btn' / 'btn'；无法识别返回 None。"""
    if isinstance(target, ast.Name):
        return target.id
    if isinstance(target, ast.Attribute):
        base = _widget_path(target.value)
        return f"{base}.{target.attr}" if base else None
    return None


def _read_lines(path: str) -> tuple[list[str], str]:
    with open(path, "rb") as f:
        raw = f.read().decode("utf-8")
    nl = "\r\n" if "\r\n" in raw else "\n"
    return raw.split(nl), nl


def _span_replace(line: str, col0: int, col1: int, repl: str) -> str:
    """按 UTF-8 字节偏移替换一行的 [col0, col1)。"""
    b = line.encode("utf-8")
    return (b[:col0] + repl.encode("utf-8") + b[col1:]).decode("utf-8")


def build_patch(widget, src_file: str, src_line: int, current: dict[str, Any]) -> dict[str, Any]:
    """根据运行时当前值，生成源码补丁。"""
    lines, nl = _read_lines(src_file)
    original = list(lines)
    tree = ast.parse(nl.join(lines), filename=src_file)

    # 1) 定位创建调用
    creation: ast.Call | None = None
    widget_path: str | None = None
    for node in ast.walk(tree):
        if isinstance(node, ast.Assign) and node.lineno == src_line:
            if isinstance(node.value, ast.Call):
                creation = node.value
                widget_path = _widget_path(node.targets[0])
                break
        if isinstance(node, ast.Expr) and node.lineno == src_line and isinstance(node.value, ast.Call):
            creation = node.value
            break

    # 收集 (lineno, col0, col1, 替换串, note)
    spans: list[tuple[int, int, int, str, str]] = []
    skipped: list[str] = []

    def patch_str(node: ast.Constant, note: str) -> bool:
        spans.append((node.lineno, node.col_offset, node.end_col_offset,
                      repr(current["text"]), note))
        return True

    def patch_ints(call: ast.Call, specs: list[tuple[int, int, str]]) -> bool:
        hit = False
        for idx, new_val, note in specs:
            try:
                node = call.args[idx]
            except IndexError:
                continue
            if not isinstance(node, ast.Constant) or not isinstance(node.value, (int, float)):
                continue
            spans.append((node.lineno, node.col_offset, node.end_col_offset,
                          str(int(new_val)), note))
            hit = True
        return hit

    def is_user_text_const(node: ast.AST) -> bool:
        return isinstance(node, ast.Constant) and isinstance(node.value, str) \
            and not node.value.startswith((":", "="))

    # 2) text
    text_done = False
    if creation is not None:
        for arg in creation.args:
            if is_user_text_const(arg):
                text_done = patch_str(arg, "文本")
                break
    if not text_done and widget_path:
        for node in ast.walk(tree):
            if isinstance(node, ast.Expr) and isinstance(node.value, ast.Call):
                c = node.value
                if isinstance(c.func, ast.Attribute) and c.func.attr == "setText" and c.args:
                    try:
                        if ast.unparse(c.func.value) == widget_path and is_user_text_const(c.args[0]):
                            text_done = patch_str(c.args[0], "文本")
                            break
                    except Exception:
                        continue
    if not text_done and "text" in current:
        skipped.append("文本：构造处与 setText 均未找到可替换的字符串字面量")

    # 3) 几何
    if not current.get("inLayout") and widget_path:
        found_geo = False
        for node in ast.walk(tree):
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
                patch_ints(c, [(0, current["x"], "位置 X"), (1, current["y"], "位置 Y")])
                found_geo = True
            elif attr == "resize":
                patch_ints(c, [(0, current["w"], "宽度"), (1, current["h"], "高度")])
                found_geo = True
            elif attr == "setGeometry":
                patch_ints(c, [(0, current["x"], "X"), (1, current["y"], "Y"),
                               (2, current["w"], "宽"), (3, current["h"], "高")])
                found_geo = True
        if not found_geo:
            skipped.append("几何：源码中无 move/resize/setGeometry 语句")
    elif current.get("inLayout"):
        skipped.append("几何：该控件受父布局管理，回写无意义")

    # 按行、按列倒序把 span 合成到原始行上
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
            "old": src_line_text.rstrip(),
            "new": new_text.rstrip(),
            "note": notes.get(lineno, ""),
        })
    edits.sort(key=lambda e: e["line"])

    return {
        "id": f"q{id(widget):x}",
        "file": os.path.abspath(src_file),
        "widget": widget_path or "<匿名>",
        "edits": edits,
        "skipped": skipped,
        "_lines": lines,
    }


def apply_patch(patch: dict[str, Any]) -> tuple[bool, str]:
    """写回文件。写前重新读盘，校验 old 行未被外部改动。"""
    path = patch["file"]
    try:
        lines, nl = _read_lines(path)
    except OSError as e:
        return False, f"读取源码失败：{e}"

    for ed in patch["edits"]:
        idx = ed["line"] - 1
        if idx < 0 or idx >= len(lines):
            return False, f"第 {ed['line']} 行已不存在"
        if lines[idx].rstrip() != ed["old"]:
            return False, f"第 {ed['line']} 行已被外部修改，放弃回写（请重新检查）"
        lines[idx] = ed["new"]

    tmp = path + ".qscope_tmp"
    with open(tmp, "wb") as f:
        f.write(nl.join(lines).encode("utf-8"))
    os.replace(tmp, path)
    return True, f"已写入 {len(patch['edits'])} 处改动 -> {path}"
