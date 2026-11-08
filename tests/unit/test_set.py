# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
import os, sys
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
_AGENT = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), "agent")
sys.path.insert(0, _AGENT)
from PyQt6.QtWidgets import QApplication, QLabel
from qscope_probe.runtime import ProbeRuntime

app = QApplication([])
rt = ProbeRuntime(app, {}, [])
lab = QLabel("hello")
lab.show()
app.processEvents()

hexid = f"{id(lab):x}"
for prop, val in [("x", "50"), ("y", "60"), ("w", "220"), ("h", "44"),
                  ("text", "改了文字"), ("fontSize", "21"),
                  ("fg", "#FF3296"), ("bg", "#222222")]:
    rt.handle_set(f"{hexid}:{prop}:{val}")

g = lab.geometry()
ss = lab.styleSheet()
checks = {
    "x": g.x() == 50, "y": g.y() == 60, "w": g.width() == 220, "h": g.height() == 44,
    "text": lab.text() == "改了文字",
    "fontSize": "font-size: 21px" in ss,
    "fg": "color: #FF3296" in ss,
    "bg": "background-color: #222222" in ss,
}
for k, v in checks.items():
    print(f"  {k}: {'OK' if v else 'FAIL'}")
_ok = all(checks.values())
print("SET_TEST", "PASS" if _ok else "FAIL")
# 必须给退出码：run_all.py 只看 returncode，只打印 FAIL 等于"红了也算过"
raise SystemExit(0 if _ok else 1)
print("  stylesheet:", repr(ss))
