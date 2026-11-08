# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""测试图片替换流程：新图复制到原目录，文件名用新图自己的名字，源码改文件名。"""
import os, sys, tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path.insert(0, os.path.join(ROOT, "agent"))
from qscope_probe.source_patch import build_patch, apply_patch

# 创建临时工程目录
proj_dir = tempfile.mkdtemp()
orig_img = os.path.join(proj_dir, "RepoPulse.png")
with open(orig_img, "wb") as f:
    f.write(b"\x89PNG\r\n\x1a\n original")

# 创建临时新图片
new_img = os.path.join(tempfile.gettempdir(), "new_logo.png")
with open(new_img, "wb") as f:
    f.write(b"\x89PNG\r\n\x1a\n new_image_content")

# 源码
src = '''from PyQt6.QtGui import QIcon
class MainWindow:
    def __init__(self):
        self.app_icon = QIcon("RepoPulse.png")
        title_icon = QLabel()
        title_icon.setPixmap(self.app_icon.pixmap(40, 40))
'''
src_file = os.path.join(proj_dir, "main.py")
with open(src_file, "w", encoding="utf-8") as f:
    f.write(src)

current = {
    "userChanges": {"pixmapPath": new_img},
    "originalPixmapPath": orig_img,
    "inLayout": False,
    "className": "QLabel",
}
patch = build_patch(None, src_file, 5, current)

print("=== EDITS ===")
for e in patch["edits"]:
    print(e)
print("=== FILE COPIES ===")
for fc in patch["file_copies"]:
    print(fc)

# 验证：edits 里替换的是文件名，不是绝对路径
assert patch["edits"], "没有 edits"
assert "new_logo.png" in patch["edits"][0]["new"], f"应该替换成文件名，实际: {patch['edits'][0]['new']}"
assert new_img not in patch["edits"][0]["new"], "不应该写绝对路径"
print("[OK] 源码里只改文件名，不写绝对路径")

# 验证：file_copies 目标路径是原目录/新文件名
assert patch["file_copies"], "没有 file_copies"
assert patch["file_copies"][0]["from"] == new_img
assert patch["file_copies"][0]["to"] == os.path.join(proj_dir, "new_logo.png")
print("[OK] 文件复制目标正确：原目录/新文件名")

# 应用补丁
ok, msg = apply_patch(patch)
print("=== apply ===")
print(ok, msg)
assert ok, msg

# 验证源码
with open(src_file, "r", encoding="utf-8") as f:
    new_src = f.read()
assert "new_logo.png" in new_src, f"源码没改文件名: {new_src}"
print("[OK] 源码里路径已改成 new_logo.png")

# 验证图片已复制
copied_img = os.path.join(proj_dir, "new_logo.png")
assert os.path.isfile(copied_img), "新图片没复制到工程目录"
with open(copied_img, "rb") as f:
    content = f.read()
assert b"new_image_content" in content, "复制的图片内容不对"
print("[OK] 新图片已复制到工程目录，内容正确")

# 验证原图片还在（没被覆盖）
assert os.path.isfile(orig_img), "原图片被删除了！"
with open(orig_img, "rb") as f:
    orig_content = f.read()
assert b"original" in orig_content, "原图片被覆盖了！"
print("[OK] 原图片 RepoPulse.png 保留不动")

# 清理
import shutil
shutil.rmtree(proj_dir)
os.remove(new_img)

print("\nPIXMAP_REPLACE_TEST PASS")
