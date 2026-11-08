# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""PyQt 探针撤销：UNSET 逐步回退，且改动记录同步（PATCH 不会写回已撤销的改动）。

覆盖三件容易做错的事：
1. 原本没有覆盖的属性，撤销要**移除覆盖**（而不是把当前值再写一遍）——
   否则控件样式表里会残留一条本不存在的声明。
2. 同一属性改多次要能**逐步**回退（不是一步跳回最初）。
3. 撤销要同步 `_user_changes`：否则"保存回写"会把已经撤销掉的改动写进源码。
"""
import os, sys
os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
_AGENT = os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), "agent")
sys.path.insert(0, _AGENT)
from PyQt6.QtWidgets import QApplication, QLabel  # noqa: E402
from qscope_probe.runtime import ProbeRuntime  # noqa: E402

app = QApplication([])
rt = ProbeRuntime(app, {}, [])
lab = QLabel("hello")
lab.setStyleSheet("QLabel { margin: 3px; }")   # 原本就有样式表：验证移除覆盖后原样式表还在
lab.show()
app.processEvents()

hexid = f"{id(lab):x}"
base_ss = lab.styleSheet()
checks = {}

# 1) 原本无覆盖 → 撤销必须移除覆盖（回到原始样式表）
rt.handle_set(f"{hexid}:fg:#FF3296")
checks["fg 设置确实写入覆盖"] = "color: #FF3296" in lab.styleSheet()
rt.handle_unset(f"{hexid}:fg")
checks["fg 撤销后回到原始样式表（无残留）"] = lab.styleSheet() == base_ss

# 2) 同属性改多次 → 逐步回退
rt.handle_set(f"{hexid}:fg:#111111")
rt.handle_set(f"{hexid}:fg:#222222")
rt.handle_unset(f"{hexid}:fg")
checks["fg 第一步撤销回到上一值"] = "color: #111111" in lab.styleSheet()
rt.handle_unset(f"{hexid}:fg")
checks["fg 第二步撤销回到原始（无覆盖）"] = lab.styleSheet() == base_ss

# 3) 字号：QFont 与 QSS 覆盖都要回退
#    注意：设置后 QSS 的 font-size 会参与 Qt 的字体解析，w.font().pointSize()
#    未必等于传入的点值，所以"生效"按覆盖声明断言。
orig_size = lab.font().pointSize()
rt.handle_set(f"{hexid}:fontSize:30")
checks["fontSize 设置生效（写入 font-size 覆盖）"] = "font-size: 30px" in lab.styleSheet()
rt.handle_unset(f"{hexid}:fontSize")
checks["fontSize 撤销回到原字号"] = lab.font().pointSize() == orig_size
checks["fontSize 撤销后无 font-size 覆盖"] = "font-size" not in lab.styleSheet()

# 4) 粗体（QSS font-weight + QFont）
was_bold = lab.font().bold()
rt.handle_set(f"{hexid}:bold:1")
rt.handle_unset(f"{hexid}:bold")
checks["bold 撤销回到原状态"] = lab.font().bold() == was_bold
checks["bold 撤销后无 font-weight 覆盖"] = "font-weight" not in lab.styleSheet()

# 5) 文本与几何
rt.handle_set(f"{hexid}:text:改过了")
rt.handle_unset(f"{hexid}:text")
checks["text 撤销回到原文本"] = lab.text() == "hello"

x0 = lab.geometry().x()
rt.handle_set(f"{hexid}:x:123")
rt.handle_unset(f"{hexid}:x")
checks["x 撤销回到原位置"] = lab.geometry().x() == x0

# 6) 改动记录同步：全部撤销后不该再残留该控件的改动
checks["全部撤销后改动记录已清空"] = len(rt._user_changes) == 0

# 7) 没有可撤销的改动：如实返回 False，不误改
checks["无可撤销时不误改"] = rt.apply_unset(lab, "fg") is False

# 8) 读不到原值的属性不进撤销历史（否则会出现"撤销了但没还原"的假象）
# 7b) fontFamily / radius：首次改动也要能撤销（这两个此前漏了撤销栈）
rt.handle_set(f"{hexid}:fontFamily:Arial")
checks["fontFamily 生效（font-family 覆盖）"] = "font-family" in lab.styleSheet()
rt.handle_unset(f"{hexid}:fontFamily")
checks["fontFamily 撤销无覆盖残留"] = "font-family" not in lab.styleSheet()

rt.handle_set(f"{hexid}:radius:12")
checks["radius 生效（border-radius 覆盖）"] = "border-radius: 12px" in lab.styleSheet()
rt.handle_unset(f"{hexid}:radius")
checks["radius 首改撤销回到原样式"] = lab.styleSheet() == base_ss

# 7c) visible：隐藏/恢复（此前撤销栈漏了可见性）
rt.handle_set(f"{hexid}:visible:0")
checks["visible 隐藏生效"] = not lab.isVisible()
rt.handle_unset(f"{hexid}:visible")
checks["visible 撤销恢复显示"] = lab.isVisible()

# 8) 不支持的属性不进撤销历史（svgStroke 只在 SVG 文本时可用，常态读不到原值）
rt.handle_set(f"{hexid}:svgStroke:#FF0000")
checks["不支持撤销的属性不进历史"] = "svgStroke" not in (rt._undo_history.get(lab) or {})

# 8b) pixmapPath 支持撤销：旧值 None 入栈，撤销到“从未设置” = 清空图片
rt.handle_set(f"{hexid}:pixmapPath:不存在的图片.png")   # 加载失败：改动不生效
checks["pixmapPath 撤销栈已记录旧值"] = "pixmapPath" in (rt._undo_history.get(lab) or {})
checks["pixmapPath 加载失败不入改动记录"] = "pixmapPath" not in (rt._user_changes.get(lab) or {})
rt.handle_unset(f"{hexid}:pixmapPath")
_pm = lab.pixmap()
checks["pixmapPath 撤销后无图片"] = (_pm is None or _pm.isNull())

# 9) 源码回写成功后：该属性的撤销历史与改动记录都作废
#    （否则 Ctrl+Z 会把控件改回旧值、而源码里已是新值，两边对不上）
rt.handle_set(f"{hexid}:fg:#444444")
checks["回写前该属性有撤销历史"] = "fg" in (rt._undo_history.get(lab) or {})
rt._clear_committed_changes({"_change_refs": [(lab, ["fg"])]})
checks["回写后撤销历史作废"] = "fg" not in (rt._undo_history.get(lab) or {})
checks["回写后改动记录也清空"] = len(rt._user_changes) == 0

for k, v in checks.items():
    print(f"  {k}: {'OK' if v else 'FAIL'}")
_ok = all(checks.values())
print("UNDO_TEST", "PASS" if _ok else "FAIL")
# 必须给退出码：run_all.py 只看 returncode，只打印 FAIL 等于"红了也算过"
raise SystemExit(0 if _ok else 1)
