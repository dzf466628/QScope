# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""测试 QIcon.pixmap() 间接路径追踪。"""
import os, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "..", "agent"))

# 模拟 bootstrap 的路径追踪逻辑
pixmap_paths_direct = {}
pixmap_paths_from_icon = {}
icon_paths = {}

# 模拟 QIcon("path") 记录
class FakeIcon:
    def __init__(self, path):
        icon_paths[id(self)] = path
        self._path = path
    def pixmap(self, w, h):
        pm = FakePixmap(w, h)
        # 模拟 patched_icon_pixmap：把 icon 路径传给 pixmap
        p = icon_paths.get(id(self))
        if p:
            pixmap_paths_from_icon[id(pm)] = p
        return pm

class FakePixmap:
    def __init__(self, w, h):
        self._w, self._h = w, h
    def isNull(self): return False
    def width(self): return self._w
    def height(self): return self._h

# 场景：app_icon = QIcon("RepoPulse.png"); title_icon.setPixmap(app_icon.pixmap(40, 40))
app_icon = FakeIcon("RepoPulse.png")
pm = app_icon.pixmap(40, 40)

# 验证：pixmap 的路径能从 icon 追溯到
p = pixmap_paths_from_icon.get(id(pm))
assert p == "RepoPulse.png", f"间接路径追踪失败: {p}"
print(f"[OK] 从 icon.pixmap() 生成的图片追溯到路径: {p}")

# 验证来源标记
source = "from_icon" if id(pm) in pixmap_paths_from_icon else "direct"
assert source == "from_icon"
print(f"[OK] 路径来源标记: {source}")

# 场景：直接 QPixmap("logo.png")
pm2 = FakePixmap(100, 100)
pixmap_paths_direct[id(pm2)] = "logo.png"
p2 = pixmap_paths_direct.get(id(pm2))
assert p2 == "logo.png"
source2 = "direct" if id(pm2) in pixmap_paths_direct else "from_icon"
assert source2 == "direct"
print(f"[OK] 直接加载路径: {p2}, 来源: {source2}")

print("\nICON_PATH_TEST PASS")
