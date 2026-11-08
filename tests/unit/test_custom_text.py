# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""自绘控件文本适配器测试：HeadRestTailAdapter 的读取、回写、版本保留与不匹配兜底。"""
import os
import sys

# agent 目录位于本文件上三级（tests/unit/ -> tests/ -> 仓库根 -> agent/）
_AGENT = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), "agent")
sys.path.insert(0, _AGENT)

from qscope_probe.serializer import custom_painted_text, set_custom_text


class FakeFM:
    def horizontalAdvance(self, s):
        return len(s) * 10


class FakeHeadRestTail:
    """模拟 AppNameLabel：_head/_rest/_tail/_version 分段自绘并缓存固定宽度。"""

    def __init__(self):
        self._head = "Repo"
        self._rest = "Pulse App"
        self._tail = ""
        self._version = "v1.2"
        self._fm_head = FakeFM()
        self._fm_base = FakeFM()
        self._fm_version = FakeFM()
        self.VERSION_GAP = 8
        self._width = 0
        self.fixed_size = None
        self.geom_updates = 0
        self.repaints = 0

    def height(self):
        return 40

    def setFixedSize(self, w, h):
        self.fixed_size = (w, h)

    def updateGeometry(self):
        self.geom_updates += 1

    def update(self):
        self.repaints += 1


class PlainWidget:
    pass


w = FakeHeadRestTail()

# 1) 读取
read = custom_painted_text(w)
print("读取文本 =", repr(read))

# 2) 回写带新版本号：应识别并替换版本段
ok_set = set_custom_text(w, "RepoPulse Pro v2.0")
after = custom_painted_text(w)
version_after = w._version  # 立即快照，避免被后续回写覆盖
print("回写后 =", repr(after), " version =", repr(version_after))

# 3) 回写无版本号文本：版本段应清空
set_custom_text(w, "Hello World App")
no_ver = custom_painted_text(w)
print("无版本回写 =", repr(no_ver), " version =", repr(w._version))

# 4) 宽度缓存应被重算，并触发布局/重绘
width_ok = w._width > 0 and w.fixed_size is not None and w.geom_updates >= 1 and w.repaints >= 1
print("宽度重算 =", w._width, " fixed =", w.fixed_size)

# 5) 不匹配的控件：读空串、写返回 False
plain = PlainWidget()
plain_read = custom_painted_text(plain)
plain_set = set_custom_text(plain, "x")

checks = {
    "read": read == "RepoPulse App v1.2",
    "set_with_version": ok_set and after == "RepoPulse Pro v2.0" and version_after == "v2.0",
    "set_no_version": no_ver == "Hello World App" and w._version == "",
    "width_recalc": width_ok,
    "plain_ignored": plain_read == "" and plain_set is False,
}
for k, v in checks.items():
    print(f"  {k}: {'OK' if v else 'FAIL'}")
_ok = all(checks.values())
print("CUSTOM_TEXT_TEST", "PASS" if _ok else "FAIL")
# 必须给退出码：run_all.py 只看 returncode，只打印 FAIL 等于"红了也算过"
raise SystemExit(0 if _ok else 1)
