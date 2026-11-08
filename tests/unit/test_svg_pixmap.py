# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""测试 SVG 描边和图片路径回写。"""
import os, sys, tempfile
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "..", "agent"))
from qscope_probe import source_patch as sp

# 场景 1：SVG 文本控件
sample_svg = '''from PyQt6.QtWidgets import QLabel
icon = QLabel('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" stroke="#00FF00" stroke-width="2.5"><path d="M12 2L2 22h20L12 2z"/></svg>')
'''

with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False, encoding="utf-8") as f:
    f.write(sample_svg)
    path = f.name

try:
    current = {
        "text": "svg",
        "x": 0, "y": 0, "w": 100, "h": 50,
        "inLayout": False,
        "userChanges": {"svgStroke": "#FF3296", "svgStrokeWidth": "4"},
    }
    patch = sp.build_patch(object(), path, 2, current)
    print("=== SVG edits ===")
    for e in patch["edits"]:
        print(f"  line {e['line']}: {e['note']}")
        print(f"    new: {e['new'][:100]}")
    svg_edit = [e for e in patch["edits"] if "SVG" in e["note"]]
    assert svg_edit, "没有 SVG 改动"
    assert 'stroke="#FF3296"' in svg_edit[0]["new"], "描边颜色没改"
    assert 'stroke-width="4"' in svg_edit[0]["new"], "描边宽度没改"
    print("[OK] SVG 描边颜色+宽度回写正确")

    ok, msg = sp.apply_patch({"file": path, "edits": patch["edits"]})
    assert ok
    result = open(path, encoding="utf-8").read()
    assert 'stroke="#FF3296"' in result
    assert 'stroke-width="4"' in result
    import py_compile; py_compile.compile(path, doraise=True)
    print("[OK] SVG 落盘后语法正确")
finally:
    os.unlink(path)

# 场景 2：图片路径
sample_pix = '''from PyQt6.QtWidgets import QLabel
from PyQt6.QtGui import QPixmap
logo = QLabel()
logo.setPixmap(QPixmap("old_logo.png"))
'''

with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False, encoding="utf-8") as f:
    f.write(sample_pix)
    path2 = f.name

try:
    current2 = {
        "text": "",
        "x": 0, "y": 0, "w": 100, "h": 50,
        "inLayout": False,
        "userChanges": {"pixmapPath": "new_logo.png"},
    }
    patch2 = sp.build_patch(object(), path2, 3, current2)
    print("\n=== Pixmap edits ===")
    for e in patch2["edits"]:
        print(f"  line {e['line']}: {e['note']}")
        print(f"    new: {e['new'][:80]}")
    pix_edit = [e for e in patch2["edits"] if "图片" in e["note"]]
    assert pix_edit, "没有图片路径改动"
    assert "'new_logo.png'" in pix_edit[0]["new"], "图片路径没改"
    print("[OK] 图片路径回写正确")

    ok, msg = sp.apply_patch({"file": path2, "edits": patch2["edits"]})
    assert ok
    result2 = open(path2, encoding="utf-8").read()
    assert '"new_logo.png"' in result2 or "'new_logo.png'" in result2
    import py_compile; py_compile.compile(path2, doraise=True)
    print("[OK] 图片路径落盘后语法正确")
finally:
    os.unlink(path2)

print("\nSVG_PIXMAP_TEST PASS")
