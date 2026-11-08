# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""测试新增属性：斜体/下划线/删除线/对齐 的回写。"""
import os, sys, tempfile
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "..", "agent"))
from qscope_probe import source_patch as sp

sample = '''from PyQt6.QtWidgets import QLabel
title = QLabel("Hello")
title.setStyleSheet("color: red;")
title.setAlignment(2)
'''

with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False, encoding="utf-8") as f:
    f.write(sample)
    path = f.name

try:
    current = {
        "text": "Hello",
        "x": 0, "y": 0, "w": 100, "h": 50,
        "inLayout": False,
        "userChanges": {
            "italic": "1",
            "underline": "1",
            "strikeout": "1",
            "alignment": "4",  # HCenter
        },
    }
    patch = sp.build_patch(object(), path, 2, current)
    print("=== edits ===")
    for e in patch["edits"]:
        print(f"  line {e['line']}: {e['note']}")
        print(f"    old: {e['old'][:80]}")
        print(f"    new: {e['new'][:80]}")

    # 验证：样式里包含 italic/underline/line-through
    css_edit = [e for e in patch["edits"] if "颜色" in e["note"]]
    assert css_edit, "没有样式改动"
    assert "font-style: italic" in css_edit[0]["new"], "缺少斜体"
    assert "text-decoration: underline line-through" in css_edit[0]["new"], "缺少下划线+删除线合并"
    print("[OK] 斜体/下划线/删除线 合并正确")

    # 验证：对齐被修改
    align_edit = [e for e in patch["edits"] if "对齐" in e["note"]]
    assert align_edit, "没有对齐改动"
    assert "setAlignment(Qt.AlignmentFlag(4))" in align_edit[0]["new"], f"对齐值不对: {align_edit[0]['new']}"
    print("[OK] 对齐回写正确")

    # 落盘验证
    ok, msg = sp.apply_patch({"file": path, "edits": patch["edits"]})
    assert ok, f"落盘失败: {msg}"
    result = open(path, encoding="utf-8").read()
    print("\n=== 落盘后 ===")
    print(result)
    assert "font-style: italic" in result
    assert "text-decoration: underline line-through" in result
    assert "setAlignment(Qt.AlignmentFlag(4))" in result
    import py_compile
    py_compile.compile(path, doraise=True)
    print("[OK] 落盘后语法正确")
    print("\nNEW_PROPS_TEST PASS")
finally:
    os.unlink(path)
