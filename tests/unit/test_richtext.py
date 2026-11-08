# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
import os, sys
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
# agent 目录位于本文件上三级（tests/unit/ -> tests/ -> 仓库根 -> agent/）
_AGENT = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), "agent")
sys.path.insert(0, _AGENT)
from PyQt6.QtWidgets import QApplication, QLabel
from qscope_probe import serializer

app = QApplication([])

# 复刻 RepoPulse Logo 的富文本艺术字
html = ("<span style='font-size:39px; font-weight:700;'>R</span>"
        "<span style='font-size:30px; font-weight:700;'>epo</span>"
        "<span style='font-size:39px; font-weight:700;'>P</span>"
        "<span style='font-size:30px; font-weight:700;'>ulse</span>")
logo = QLabel()
logo.setText(html)
node = serializer.serialize(logo, {})
print("富文本 name =", repr(node.get("name")))
print("富文本 richText 存在 =", "richText" in node)
print("richText 前 40 =", repr(node.get("richText", "")[:40]))

# 普通文本 label 不应被误判
normal = QLabel("确定")
nnode = serializer.serialize(normal, {})
print("普通 label name =", repr(nnode.get("name")), " 误判富文本 =", "richText" in nnode)

ok = node.get("name") == "RepoPulse" and "richText" in node and nnode.get("name") == "确定" and "richText" not in nnode
print("RICHTEXT_TEST", "PASS" if ok else "FAIL")
# 必须给退出码：run_all.py 只看 returncode
raise SystemExit(0 if ok else 1)
