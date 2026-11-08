# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
import sys, os, tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path.insert(0, os.path.join(ROOT, "agent"))
from qscope_probe.source_patch import build_patch, apply_patch

src = '''from PyQt6.QtGui import QIcon, QPixmap
from pathlib import Path

class MainWindow:
    def __init__(self):
        self.app_icon = QIcon(str(Path(__file__).resolve().parents[3] / "RepoPulse.png"))
        title_icon = QLabel()
        title_icon.setPixmap(self.app_icon.pixmap(40, 40))
'''
tmp = os.path.join(tempfile.gettempdir(), "test_pix.py")
with open(tmp, "w", encoding="utf-8") as f:
    f.write(src)

current = {
    "userChanges": {"pixmapPath": "C:/new_icon.png"},
    "inLayout": False,
    "className": "QLabel",
}
patch = build_patch(None, tmp, 7, current)
print("=== EDITS ===")
for e in patch.get("edits", []):
    print(e)
print("=== SKIPPED ===")
print(patch.get("skipped", []))

ok, msg = apply_patch(patch)
print("=== apply result ===")
print(ok, msg)

with open(tmp, "r", encoding="utf-8") as f:
    new_src = f.read()
print("=== NEW SRC ===")
print(new_src)
assert "C:/new_icon.png" in new_src, "图片路径未替换！"
print("PASS: 图片路径回写成功")
os.remove(tmp)
