# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""测试可见性 / 窗口透明度回写（OPT-028 PyQt 侧补齐）。

两条路都要验证：
- 目标行**没有**现成调用 → 创建语句后插入一行 setVisible(...)；
- 目标行**已有**调用（setWindowOpacity(1.0)）→ 只替换参数，不叠加行。
透明度必须保住小数——走通用 int() 分支会被截成 0/1。
"""
import os
import sys
import tempfile

sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "..", "agent"))
from qscope_probe import source_patch as sp

sample = '''from PyQt6.QtWidgets import QDialog, QLabel
dlg = QDialog()
dlg.setWindowTitle("Demo")
lbl = QLabel("hi")
dlg.setWindowOpacity(1.0)
'''

with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False, encoding="utf-8") as f:
    f.write(sample)
    path = f.name

try:
    # 隐藏 + 改透明度：setVisible 无现成调用（插入），setWindowOpacity 已有（替换）
    current = {
        "text": "", "x": 0, "y": 0, "w": 300, "h": 200, "inLayout": False,
        "userChanges": {"visible": "0", "windowOpacity": "0.85"},
    }
    patch = sp.build_patch(object(), path, 2, current)
    notes = [e["note"] for e in patch["edits"]]
    assert any("可见性" in n for n in notes), f"缺少可见性: {notes}"
    assert any("窗口透明度" in n for n in notes), f"缺少窗口透明度: {notes}"
    ok, msg = sp.apply_patch({"file": path, "edits": patch["edits"]})
    assert ok, f"落盘失败: {msg}"
    result = open(path, encoding="utf-8").read()
    assert "setVisible(False)" in result, result
    assert "setWindowOpacity(0.85)" in result, result
    assert "setWindowOpacity(1.0)" not in result, "旧参数应被替换"
    print("[OK] 隐藏 + 透明度：插入 setVisible(False)，替换 setWindowOpacity 参数（保住小数）")

    # 反向：重新显示。已有 setVisible(False) → 替换参数为 True，不能再插一行
    current2 = {
        "text": "", "x": 0, "y": 0, "w": 300, "h": 200, "inLayout": False,
        "userChanges": {"visible": "1"},
    }
    patch2 = sp.build_patch(object(), path, 2, current2)
    ok2, msg2 = sp.apply_patch({"file": path, "edits": patch2["edits"]})
    assert ok2, msg2
    result2 = open(path, encoding="utf-8").read()
    assert "setVisible(True)" in result2, result2
    assert result2.count("setVisible(") == 1, f"不应叠加第二行 setVisible:\n{result2}"
    print("[OK] 重新显示：替换既有 setVisible 参数，不叠加行")
finally:
    os.unlink(path)
