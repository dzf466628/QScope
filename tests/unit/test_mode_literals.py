# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""模式字面量一致性：`_mode` 只允许 "pyqt" / "web" / "android"。

为什么要有这条测试：曾有一批判断写成 `_mode == "qt"`（`_mode` 从来没有这个值），
那几处永远为假，导致「复制样式 / 粘贴样式」与 MCP 的 `screenshot` / `set_property`
整段失效——其中两处完全静默，既不报错也不写日志，跑起来像是「点了没反应」。
`PatchPreview.cs` 用的是正确的 "pyqt"，说明这是拆分 partial 时漏改，不是设计意图。

光把这几处改对没用，下次新增判断还会写错；所以这里把「`_mode` 只能和这两个值比」
变成断言。合法值改动时同步改 `LEGAL_MODES`——那也正好是一次提醒。
"""
import os
import re

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
HOST = os.path.join(ROOT, "host", "QScope.Host")

LEGAL_MODES = {"pyqt", "web", "android", "wpf"}

# 历史事故里出现过、且永远不会合法的值。单独列出来是为了让失败信息能说明后果，
# 而不是只丢一句「不在允许集合里」。
KNOWN_BAD = {
    "qt": "`_mode` 从不为 \"qt\"；这种判断永远为假（曾导致复制样式与两个 MCP 工具静默失效）",
}

_ok = 0
_bad = 0


def check(name: str, cond: bool, extra: str = "") -> None:
    global _ok, _bad
    if cond:
        _ok += 1
        print(f"[OK] {name}")
    else:
        _bad += 1
        print(f"[FAIL] {name}" + (f" —— {extra}" if extra else ""))


def source_files():
    """所有参与编译的 .cs（跳过 bin/obj，那是产物）。"""
    for dirpath, dirnames, filenames in os.walk(HOST):
        dirnames[:] = [d for d in dirnames if d not in ("bin", "obj")]
        for name in filenames:
            if name.endswith(".cs"):
                yield os.path.join(dirpath, name)


CMP = re.compile(r'_mode\s*(?:==|!=)\s*"([^"]*)"')
ASSIGN = re.compile(r'\b_mode\s*=\s*"([^"]*)"')
SETMODE = re.compile(r'\bSetMode\(\s*[^,)]*"[^"]*"')   # 仅用于统计调用点是否被扫到

comparisons = []   # (相对路径, 行号, 值)
assignments = []
setmode_args = []
setmode_call = re.compile(r'\bSetMode\(\s*"([^"]*)"')

for path in source_files():
    rel = os.path.relpath(path, ROOT).replace("\\", "/")
    with open(path, encoding="utf-8-sig") as f:
        lines = f.readlines()
    for lineno, line in enumerate(lines, 1):
        # 跳过整行注释：`// 注意 ... _mode == "qt" ...` 是在解释历史事故，不是代码
        stripped = line.lstrip()
        is_comment = stripped.startswith("//") or stripped.startswith("///") or stripped.startswith("*")
        if is_comment:
            continue
        for m in CMP.finditer(line):
            comparisons.append((rel, lineno, m.group(1)))
        for m in ASSIGN.finditer(line):
            assignments.append((rel, lineno, m.group(1)))
        for m in setmode_call.finditer(line):
            setmode_args.append((rel, lineno, m.group(1)))

# ---- 0) 扫到了东西（正则失效时不能静默通过）----
check("扫描到了 `_mode` 的比较判断", len(comparisons) >= 5, f"只找到 {len(comparisons)} 处")
check("扫描到了 `_mode` 的赋值", len(assignments) >= 1, f"只找到 {len(assignments)} 处")

# ---- 1) 比较用的字面量必须合法 ----
for rel, lineno, value in comparisons:
    if value in KNOWN_BAD:
        check(f"`_mode` 不与 \"{value}\" 比较", False, f"{rel}:{lineno} —— {KNOWN_BAD[value]}")
    else:
        check(f"`_mode` 比较值 \"{value}\" 合法（{rel}:{lineno}）", value in LEGAL_MODES,
              f"合法值只有 {sorted(LEGAL_MODES)}")

# ---- 2) 赋值来源必须合法 ----
for rel, lineno, value in assignments:
    check(f"`_mode` 初值 \"{value}\" 合法", value in LEGAL_MODES,
          f"{rel}:{lineno}，合法值只有 {sorted(LEGAL_MODES)}")

for rel, lineno, value in setmode_args:
    check(f"SetMode(\"{value}\") 合法", value in LEGAL_MODES,
          f"{rel}:{lineno}，合法值只有 {sorted(LEGAL_MODES)}")

# ---- 3) 至少有一个 SetMode 调用点（防止签名被改后正则静默失配）----
check("扫描到了 SetMode 调用", len(setmode_args) >= 2, f"只找到 {len(setmode_args)} 处")

# ---- 4) 模式判断不能只出现在一个文件里（partial 拆分后仍应分散）----
files_with_comparison = {rel for rel, _, _ in comparisons}
check("模式判断分布在多个 partial 文件中（扫描范围覆盖完整）",
      len(files_with_comparison) >= 2, f"只覆盖 {sorted(files_with_comparison)}")

print(f"\n=== 通过 {_ok} 项，失败 {_bad} 项 ===")
print("MODE_LITERALS " + ("PASS" if _bad == 0 else "FAIL"))
raise SystemExit(1 if _bad else 0)
