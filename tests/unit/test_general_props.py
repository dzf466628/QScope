# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""测试通用属性回写：windowTitle/enabled/toolTip/placeholderText/checked/value/尺寸约束。"""
import os, sys, tempfile
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "..", "agent"))
from qscope_probe import source_patch as sp

sample = '''from PyQt6.QtWidgets import QLabel, QLineEdit
title = QLabel("Hello")
title.setWindowTitle("Old Title")
title.setEnabled(True)
title.setToolTip("old tip")
edit = QLineEdit()
edit.setPlaceholderText("old placeholder")
edit.setMinimumWidth(100)
edit.setMaximumWidth(500)
'''

with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False, encoding="utf-8") as f:
    f.write(sample)
    path = f.name

try:
    # 测试 title 控件
    current = {
        "text": "Hello", "x": 0, "y": 0, "w": 100, "h": 50, "inLayout": False,
        "userChanges": {"windowTitle": "New Title", "enabled": "0", "toolTip": "new tip"},
    }
    patch = sp.build_patch(object(), path, 2, current)
    print("=== title edits ===")
    for e in patch["edits"]:
        print(f"  {e['note']}: {e['new'][:60]}")
    notes = [e["note"] for e in patch["edits"]]
    assert any("窗口标题" in n for n in notes), "缺少窗口标题"
    assert any("启用" in n for n in notes), "缺少启用状态"
    assert any("工具提示" in n for n in notes), "缺少工具提示"
    print("[OK] 窗口标题/启用/工具提示 回写正确")

    # 测试 edit 控件
    current2 = {
        "text": "", "x": 0, "y": 0, "w": 100, "h": 50, "inLayout": False,
        "userChanges": {"placeholderText": "new ph", "minimumWidth": "200", "maximumWidth": "800"},
    }
    patch2 = sp.build_patch(object(), path, 6, current2)
    print("\n=== edit edits ===")
    for e in patch2["edits"]:
        print(f"  {e['note']}: {e['new'][:60]}")
    notes2 = [e["note"] for e in patch2["edits"]]
    assert any("占位符" in n for n in notes2), "缺少占位符"
    assert any("最小宽度" in n for n in notes2), "缺少最小宽度"
    assert any("最大宽度" in n for n in notes2), "缺少最大宽度"
    print("[OK] 占位符/最小宽度/最大宽度 回写正确")

    # 落盘验证
    all_edits = patch["edits"] + patch2["edits"]
    ok, msg = sp.apply_patch({"file": path, "edits": all_edits})
    assert ok, f"落盘失败: {msg}"
    result = open(path, encoding="utf-8").read()
    assert "'New Title'" in result or '"New Title"' in result
    assert "setEnabled(False)" in result
    assert "'new tip'" in result or '"new tip"' in result
    assert "'new ph'" in result or '"new ph"' in result
    assert "setMinimumWidth(200)" in result
    assert "setMaximumWidth(800)" in result
    import py_compile; py_compile.compile(path, doraise=True)
    print("[OK] 全部落盘后语法正确")
    print("\nGENERAL_PROPS_TEST PASS")
finally:
    os.unlink(path)
