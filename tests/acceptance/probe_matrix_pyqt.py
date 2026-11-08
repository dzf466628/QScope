# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""探针控件能力矩阵：对复杂夹具里的每一类具名控件，逐个验证「读得到 / 改得动 / 回显对」。

和 acceptance_pyqt_project 的分工：
- acceptance 只挑 6 个文本类控件，走完「改 → 补丁 → 回写 → 编译」全链路（深度）；
- 本脚本不碰回写，只做**广度**：每个控件类型都试一遍，把能力表打出来。

定位方式用 objectName 而不是 id：探针的 hexid 有相当一部分每次 dump 都会变
（Qt 内部动态控件，如菜单栏的 ext button），拿它做「改完回读」必然对不上，
会被误判成「改了没回显」。

判定口径（四类结果）：
  回显   —— 改完新树里该字段确实变了（text / enabled / visible / checked 这类树里有的字段）
  接受   —— 探针没报错，但树里没有对应字段可供核对（fg / bg / fontSize 属于这类）
  拒绝   —— 探针明确报错。多数是控件不支持该属性，属预期
  无回显 —— 探针没报错、但树里该字段没变成期望值。**这才算缺陷**，脚本会以非零码退出

用法：
    python tests/acceptance/probe_matrix_pyqt.py [工程目录]
"""
from __future__ import annotations

import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import acceptance_pyqt_project as A  # noqa: E402

# 树里能直接核对回显的字段：属性名 -> 节点字段名
ECHO_FIELDS = {
    "enabled": "enabled",
    "visible": "visible",
    "checked": "checked",
}

# 只在日志里验证「探针接受」的属性（树里没有对应字段）
ACCEPT_ONLY = ["fg", "bg", "fontSize"]

PROPS = ["text"] + list(ECHO_FIELDS) + ACCEPT_ONLY

FLAG = {"回显": "OK", "接受": "ok", "拒绝": "--", "无回显": "!!", "跳过": "·"}


def find_by_name(tree, name: str):
    if not tree:
        return None
    for n in A.all_nodes(tree):
        if n.get("objectName") == name:
            return n
    return None


def main() -> int:
    project = sys.argv[1] if len(sys.argv) > 1 else os.path.join(
        os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "fixtures", "pyqt_app")

    python = os.environ.get("QSCOPE_TEST_PYTHON") or sys.executable
    print("=== 探针控件能力矩阵 ===")
    print(f"    工程：{project}")

    probe = A.Probe(project, python, "matrix" + str(os.getpid()))
    if not probe.start():
        print("启动失败：\n" + probe.tail())
        return 1

    try:
        # 等树稳定：窗口刚显示时控件还在陆续创建，立刻取样只能拿到一半
        # （第一次跑只看到 56 个节点 / 13 个具名，实际有 150+ / 78）。
        tree, prev = None, -1
        for _ in range(25):
            tree = probe.refresh_tree()
            n = len(list(A.all_nodes(tree))) if tree else 0
            if n == prev and n > 0:
                break
            prev = n
            time.sleep(0.2)
        nodes = list(A.all_nodes(tree))
        candidates = [n for n in nodes
                      if n.get("objectName") and not n.get("isWindow") and not n.get("isAction")
                      and n.get("visible") is True
                      # 排除 Qt 自动生成的内部控件（qt_splithandle_* / qt_tabwidget_* / qt_menubar_*）：
                      # 它们会随布局重建而换 id，SET 必然 "widget not found"，但不代表能力缺失。
                      and not n.get("objectName").startswith("qt_")]

        # 同一 objectName 只留一个代表；同一控件类型只取一个，控制耗时
        seen_name, groups = set(), {}
        for n in candidates:
            name = n.get("objectName")
            if name in seen_name:
                continue
            seen_name.add(name)
            groups.setdefault(n.get("cls") or "?", []).append(n)

        print(f"    节点 {len(nodes)} 个，具名可见 {len(seen_name)} 个，覆盖 {len(groups)} 类控件\n")

        rows, bugs = [], []
        for cls in sorted(groups):
            for node in groups[cls][:1]:
                name = node.get("objectName")
                for prop in PROPS:
                    cur = find_by_name(probe.tree(), name)
                    if cur is None:
                        rows.append((cls, name, prop, "跳过", "树里已找不到该控件"))
                        continue
                    if prop == "text" and not (cur.get("name") or "").strip():
                        rows.append((cls, name, prop, "跳过", "空文本"))
                        continue
                    if prop == "checked" and not cur.get("checkable"):
                        rows.append((cls, name, prop, "跳过", "不可勾选"))
                        continue

                    original = cur.get("name")
                    raw = cur["id"][1:]
                    mark = len(probe.snapshot())

                    if prop == "text":
                        new_val, expect_field, expect = "矩阵改写", "name", "矩阵改写"
                    elif prop == "enabled":
                        new_val, expect_field, expect = "false", "enabled", False
                    elif prop == "visible":
                        new_val, expect_field, expect = "false", "visible", False
                    elif prop == "checked":
                        new_val, expect_field, expect = "true", "checked", True
                    elif prop == "fg":
                        new_val, expect_field, expect = "#123456", None, None
                    elif prop == "bg":
                        new_val, expect_field, expect = "#FEDCBA", None, None
                    else:
                        new_val, expect_field, expect = "29", None, None

                    probe.send(f"SET:{raw}:{prop}:{new_val}")
                    time.sleep(0.3)
                    after = find_by_name(probe.tree(), name)
                    err = next((ln for ln in probe.snapshot()[mark:]
                                if "error" in ln or "not found" in ln), "")

                    if err:
                        rows.append((cls, name, prop, "拒绝", err.split("]")[-1].strip()[:56]))
                    elif expect_field is None:
                        rows.append((cls, name, prop, "接受", ""))
                    elif after is not None and after.get(expect_field) == expect:
                        rows.append((cls, name, prop, "回显", ""))
                    else:
                        got = after.get(expect_field) if after else None
                        detail = f"期望 {expect} 实际 {got}"
                        rows.append((cls, name, prop, "无回显", detail))
                        bugs.append((cls, name, prop, detail))

                    # 还原，避免影响后续项
                    if prop in ("enabled", "visible"):
                        probe.send(f"SET:{raw}:{prop}:true")
                        time.sleep(0.2)
                    elif prop == "checked":
                        probe.send(f"SET:{raw}:checked:false")
                        time.sleep(0.2)
                    elif prop == "text" and original is not None:
                        probe.send(f"SET:{raw}:text:{original}")
                        time.sleep(0.2)

        # ---- 矩阵 ----
        print(f"{'控件类型':<20}{'objectName':<22}{'属性':<11}{'结果':<7}{'说明'}")
        print("-" * 84)
        for cls, name, prop, result, detail in rows:
            print(f"{cls:<20}{name:<22}{prop:<11}{FLAG.get(result, '?'):<7}{detail}")

        total = len(rows)
        def count(r):
            return sum(1 for x in rows if x[3] == r)
        print()
        print(f"控件类型 {len(groups)} 类 / 属性组合 {total} 项")
        print(f"  回显 {count('回显')} · 接受 {count('接受')} · 明确拒绝 {count('拒绝')} · 跳过 {count('跳过')}")

        if bugs:
            print(f"\n!! 改了但没回显：{len(bugs)} 处")
            for cls, name, prop, detail in bugs:
                print(f"   {cls}.{name}.{prop}: {detail}")
            return 1
        print("\nPROBE_MATRIX PASS")
        return 0
    finally:
        probe.stop()


if __name__ == "__main__":
    sys.exit(main())
