# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""能力覆盖矩阵：把「面板可改的属性 ↔ SET ↔ 回显 ↔ 撤销」四点闭环钉成静态断言。

背景：Qt 悬浮色、WPF 窗口透明度这类问题都是“SET 能生效、但回显/撤销漏了”，
靠手测一轮才发现一个。这个测试把三套探针的能力清单从**源码里解析出来**，
与下面的 GOLDEN 清单逐项比对——以后给探针加属性/加能力位时，
漏了回显或撤销会在这里直接红，而不是等用户来报“改了没反应/弹回”。
"""
from __future__ import annotations

import re
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent.parent   # tests/unit/ -> 仓库根
checks: dict[str, bool] = {}


def check(name: str, ok: bool, detail: str = "") -> None:
    checks[name] = ok
    if not ok:
        print(f"  [FAIL] {name}" + (f"：{detail}" if detail else ""))


# ---------------- Qt（agent/qscope_probe） ----------------
_rt = (ROOT / "agent/qscope_probe/runtime.py").read_text(encoding="utf-8")
_ser = (ROOT / "agent/qscope_probe/serializer.py").read_text(encoding="utf-8")

# GOLDEN：Qt 探针 apply_set 支持的全部属性（svgStroke 只读不回显，另列）
QT_SET = {
    "text", "plainText", "fg", "bg", "fontSize", "fontFamily", "bold", "italic",
    "underline", "strikeout", "alignment", "toolTip", "checked", "value",
    "enabled", "visible", "windowTitle", "windowOpacity",
    "minimumWidth", "minimumHeight", "maximumWidth", "maximumHeight",
    "x", "y", "w", "h",
    "hoverBg", "hoverFg",
    "scrollbarWidth", "scrollbarHandle", "scrollbarGroove",
    "radius", "spacing", "stretch", "marginL", "marginT", "marginR", "marginB",
    "iconPath", "pixmapPath", "pixmapWidth", "pixmapHeight",
    "placeholderText", "scaledContents", "styleSheet",
}
# 只读（不出现在 apply_set）：serializer 输出的辅助字段
QT_READONLY = {"svgStroke", "svgStrokeWidth", "pixmapSize", "pixmapSource"}

qt_found = set()
for m in re.finditer(r'prop in \(([^)]+)\)', _rt):
    for p in m.group(1).split(","):
        p = p.strip().strip("\"'")
        if p:
            qt_found.add(p)
for m in re.finditer(r'prop == "([^"]+)"', _rt):
    qt_found.add(m.group(1))
qt_found -= QT_READONLY

check("Qt：apply_set 属性清单与 GOLDEN 一致",
      qt_found == QT_SET,
      f"代码多出 {sorted(qt_found - QT_SET)}，缺少 {sorted(QT_SET - qt_found)}")

# 撤销支持：_read_prop 段落里必须出现（prop == / prop in / 映射表）
_read_seg = _rt[_rt.index("def _read_prop"):_rt.index("def _apply_history_value")]
_undo_text = _read_seg + _rt[_rt.index("_QSS_KEY_OF_PROP = {"):_rt.index("def _read_prop")]
for p in sorted(QT_SET):
    ok = (f'prop == "{p}"' in _undo_text
          or f'"{p}"' in _undo_text)
    check(f"Qt：{p} 已接入撤销栈", ok)

# 回显支持：serializer 必须输出（直接键 / 结构体字段 / get）
_echo_text = _ser
_ECHO_KEY = {
    "x": "x", "y": "y", "w": "w", "h": "h",
    "minimumWidth": "minimumSize", "minimumHeight": "minimumSize",
    "maximumWidth": "maximumSize", "maximumHeight": "maximumSize",
    "pixmapWidth": "pixmapSize", "pixmapHeight": "pixmapSize",
    "plainText": "text",
}
for p in sorted(QT_SET):
    key = _ECHO_KEY.get(p, p)
    ok = (f'"{key}"' in _echo_text
          or p.startswith(("margin", "scrollbar")))  # 边距进 layout 结构、滚动条进 styleSheet :hover
    check(f"Qt：{p} 有树回显通道", ok)

# ---------------- WPF（plugins/QScope.Arch.Wpf） ----------------
_ins = (ROOT / "plugins/QScope.Arch.Wpf/Probe/Installer.cs").read_text(encoding="utf-8")
_sess = (ROOT / "plugins/QScope.Arch.Wpf/WpfProbeSession.cs").read_text(encoding="utf-8")

i_apply = _ins.index("private static string Apply(")
i_read = _ins.index("private static string? ReadProp")
i_node = _ins.index("public sealed class Node")
wpf_apply = set(re.findall(r'case "([^"]+)"', _ins[i_apply:i_read]))
wpf_read = set(re.findall(r'case "([^"]+)"', _ins[i_read:i_node]))

check("WPF：Apply 与 ReadProp case 全配对",
      wpf_apply == wpf_read,
      f"Apply 多出 {sorted(wpf_apply - wpf_read)}，Read 多出 {sorted(wpf_read - wpf_apply)}")

wpf_keys = set(re.findall(r'"([A-Za-z]+)"', _sess))
node_fields = set(re.findall(r'public [A-Za-z?]+ ([A-Za-z]+) \{ get', _ins[i_node:]))
node_fields -= {"Children", "Depth"}   # 结构字段，不需要回显
for f in sorted(node_fields):
    check(f"WPF：Node.{f} 已映射进会话",
          f in wpf_keys or f.capitalize() in wpf_keys)

# ---------------- 网页（plugins/QScope.Arch.Html） ----------------
_js = (ROOT / "plugins/QScope.Arch.Html/inject/probe.js").read_text(encoding="utf-8")
_wn = (ROOT / "plugins/QScope.Arch.Html/WebNode.cs").read_text(encoding="utf-8")
_wc = (ROOT / "plugins/QScope.Arch.Html/WebModeController.cs").read_text(encoding="utf-8")

SETTABLE = set(re.search(r"var SETTABLE = \[([^\]]+)\]", _js)
               .group(1).replace('"', "").replace(" ", "").replace("\n", "").split(","))
# width/height 回显走元素 Rect、text-decoration 面板行未暴露——从键集合里单列
SETTABLE_KEYS = SETTABLE - {"width", "height", "text-decoration"}
# GOLDEN：网页可改样式（与 probe.js SETTABLE 同步；属性名 → WebNode.Style 字段）
WEB_ECHO = {
    "color": "Color", "background-color": "Background", "background-image": "BackgroundImage",
    "font-size": "FontSize", "font-family": "FontFamily", "font-weight": "Bold",
    "font-style": "Italic", "text-align": "TextAlign",
    "opacity": "Opacity",
    "border-radius": "BorderRadius", "border-width": "BorderWidth",
    "border-style": "BorderStyle", "border-color": "BorderColor",
    "margin-top": "MarginTop", "margin-bottom": "MarginBottom",
    "margin-left": "MarginLeft", "margin-right": "MarginRight",
    "padding-top": "PaddingTop", "padding-bottom": "PaddingBottom",
    "padding-left": "PaddingLeft", "padding-right": "PaddingRight",
    "cursor": "Cursor", "z-index": "ZIndex",
}
# width/height 的回显走元素 Rect（实际尺寸），text-decoration 面板暂未暴露编辑行——
# 两者都不在 WebNode.Style 里，单独断言下发通道存在即可。
check("Web：SETTABLE 与 GOLDEN 键一致", SETTABLE_KEYS == set(WEB_ECHO),
      f"代码多出 {sorted(SETTABLE_KEYS - set(WEB_ECHO))}，缺少 {sorted(set(WEB_ECHO) - SETTABLE_KEYS)}")
_wc = (ROOT / "plugins/QScope.Arch.Html/WebModeController.cs").read_text(encoding="utf-8")
wn_all = _wn
for css, field in sorted(WEB_ECHO.items()):
    check(f"Web：{css} 有 WebNode.Style.{field} 回显字段",
          f"public {field} " in wn_all or f"{field} " in wn_all)
for css in ("width", "height"):
    check(f"Web：{css} 有回显通道（元素 Rect）", f'"{css}"' in _wc)
check("Web：text-decoration 有下发通道（probe SETTABLE）", '"text-decoration"' in _js)

# ---------------- 汇总 ----------------
bad = [k for k, v in checks.items() if not v]
for k, v in checks.items():
    if v:
        pass  # PASS 项不逐条打印，避免刷屏
print(f"CAPABILITY_MATRIX {'PASS' if not bad else 'FAIL'}（{len(checks) - len(bad)}/{len(checks)} 项）")
if bad:
    print("失败项：" + " / ".join(bad))
raise SystemExit(0 if not bad else 1)
