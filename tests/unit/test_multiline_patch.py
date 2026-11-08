# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""测试多行字符串整块替换（不创建 Qt widget，直接测 AST 逻辑）。"""
import os, sys, tempfile, ast
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "..", "agent"))

sample = '''from PyQt6.QtWidgets import QLabel
logo = QLabel()
logo.setText(
    "<span style=\\"color:#2DD4BF;\\">"
    "<span>RepoPulse</span>"
    "</span>"
)
logo.show()
'''

with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False, encoding="utf-8") as f:
    f.write(sample)
    path = f.name

try:
    new_text = '<span style="color:#2DD4BF;"><span>RepoPulse666</span></span>'
    current = {"text": new_text, "x": 0, "y": 0, "w": 100, "h": 50, "inLayout": True}

    # 用 mock widget 避免 Qt 依赖
    class MockWidget:
        _class_name = "QLabel"
        def __init__(self):
            self._meta = type("M", (), {"className": lambda s: "QLabel"})()
    # build_patch 内部只用 ast 解析源码，widget 只用于取 class name
    # 直接调用内部逻辑
    import qscope_probe.source_patch as sp

    # 手动执行 build_patch 的文本部分
    tree = ast.parse(sample)
    # 找到 setText 调用
    settext_node = None
    ctor_node = None
    for node in ast.walk(tree):
        if isinstance(node, ast.Call) and isinstance(node.func, ast.Attribute):
            if node.func.attr == "setText":
                settext_node = node
        if isinstance(node, ast.Call) and isinstance(node.func, ast.Name):
            if node.func.id == "QLabel":
                ctor_node = node

    assert settext_node is not None
    assert ctor_node is not None

    # 模拟 patch_str
    spans = []
    ml_spans = []
    skipped = []

    def patch_str(node, note):
        repl = repr(current["text"])
        if getattr(node, "end_lineno", node.lineno) != node.lineno:
            ml_spans.append((node.lineno, node.col_offset,
                             node.end_lineno, node.end_col_offset, repl, note))
            return True, False
        spans.append((node.lineno, node.col_offset, node.end_col_offset, repl, note))
        return True, False

    for a in settext_node.args:
        if isinstance(a, ast.Constant) and isinstance(a.value, str):
            patch_str(a, "文本：setText")

    print(f"ml_spans: {len(ml_spans)}")
    assert len(ml_spans) == 1

    # 合成多行 edit
    lines, nl = sp._read_lines(path)
    sl, sc, el, ec, repl, note = ml_spans[0]
    old_block = nl.join(lines[sl - 1:el])
    before = lines[sl - 1].encode("utf-8")[:sc].decode("utf-8")
    after = lines[el - 1].encode("utf-8")[ec:].decode("utf-8")
    new_block = before + repl + after

    print(f"old block:\n{old_block}")
    print(f"new block:\n{new_block}")
    assert "RepoPulse666" in new_block

    # 模拟 apply
    edit = {"line": sl, "endLine": el, "old": old_block.rstrip(),
            "new": new_block.rstrip(), "note": note}
    patch = {"file": path, "edits": [edit]}
    ok, msg = sp.apply_patch(patch)
    print(f"apply: {ok} {msg}")
    assert ok

    with open(path, encoding="utf-8") as f:
        result = f.read()
    assert "RepoPulse666" in result
    print("\n写入后文件:")
    print(result)
    print("MULTILINE_PATCH PASS")
finally:
    os.unlink(path)
