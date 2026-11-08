# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""测试 scaledContents 回写。"""
import os, sys, tempfile
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "..", "agent"))
from qscope_probe import source_patch as sp

sample = '''from PyQt6.QtWidgets import QLabel
logo = QLabel()
logo.setPixmap(QPixmap("logo.png"))
logo.setScaledContents(False)
'''

with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False, encoding="utf-8") as f:
    f.write(sample)
    path = f.name

try:
    current = {
        "text": "", "x": 0, "y": 0, "w": 100, "h": 50, "inLayout": False,
        "userChanges": {"scaledContents": "1"},
    }
    patch = sp.build_patch(object(), path, 2, current)
    print("=== edits ===")
    for e in patch["edits"]:
        print(f"  line {e['line']}: {e['note']} -> {e['new'][:60]}")
    sc_edit = [e for e in patch["edits"] if "自适应" in e["note"]]
    assert sc_edit, "没有 scaledContents 改动"
    assert "True" in sc_edit[0]["new"], "值应为 True"
    print("[OK] scaledContents 回写正确")

    ok, msg = sp.apply_patch({"file": path, "edits": patch["edits"]})
    assert ok
    result = open(path, encoding="utf-8").read()
    assert "setScaledContents(True)" in result
    import py_compile; py_compile.compile(path, doraise=True)
    print("[OK] 落盘后语法正确")
    print("\nSCALED_TEST PASS")
finally:
    os.unlink(path)
