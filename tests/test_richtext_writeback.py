# -*- coding: utf-8 -*-
"""回归测试：富文本回写保留字号 + f-string setStyleSheet 后插入不被覆盖。"""
import os, sys, tempfile, ast
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "..", "agent"))

from qscope_probe import source_patch as sp

# 场景：艺术字 Logo，多行 HTML + f-string setStyleSheet
sample = '''from PyQt6.QtWidgets import QLabel
title = QLabel(
    "<span style='font-size:39px; font-weight:700;'>R</span>"
    "<span style='font-size:30px; font-weight:700;'>epo</span>"
    "<span style='font-size:39px; font-weight:700;'>P</span>"
    "<span style='font-size:30px; font-weight:700;'>ulse</span>"
)
title.setTextFormat(1)
title.setStyleSheet(f"color: {'#00FF00'};")
title.setAlignment(2)
'''

with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False, encoding="utf-8") as f:
    f.write(sample)
    path = f.name

try:
    # 模拟运行时改字后的 richText（_rich_text 保留首个 span 样式）
    new_rich = "<span style='font-size:39px; font-weight:700;'>RepoPulse666</span>"
    current = {
        "text": "RepoPulse666",
        "richText": new_rich,
        "x": 0, "y": 0, "w": 100, "h": 50,
        "inLayout": False,
        "userChanges": {"text": "RepoPulse666", "fg": "#C22573"},
    }

    patch = sp.build_patch(object(), path, 2, current)
    print("=== edits ===")
    for e in patch["edits"]:
        print(f"  line {e['line']}: {e['note']}")
        print(f"    old: {e['old'][:80]}")
        print(f"    new: {e['new'][:80]}")
    print(f"=== skipped: {patch['skipped']}")

    # 验证 1：文本替换保留了 HTML（含 font-size），不是纯文本
    text_edit = [e for e in patch["edits"] if "文本" in e["note"]]
    assert text_edit, "没有文本改动"
    assert "font-size:39px" in text_edit[0]["new"], f"文本替换丢失字号: {text_edit[0]['new']}"
    assert "RepoPulse666" in text_edit[0]["new"], "文本替换没有新文字"
    print("\n[OK] 富文本回写保留了字号")

    # 验证 2：颜色新增的 setStyleSheet 插在 f-string setStyleSheet 之后
    color_edit = [e for e in patch["edits"] if "颜色" in e["note"]]
    assert color_edit, "没有颜色改动"
    # f-string setStyleSheet 在第 9 行，新增行的 anchor 应该是 9（insertAfter）
    assert color_edit[0]["line"] == 9, f"颜色新增行应锚定第 9 行(f-string setStyleSheet)，实际锚定第 {color_edit[0]['line']} 行"
    assert "color: #C22573" in color_edit[0]["new"], f"颜色值不对: {color_edit[0]['new']}"
    print("[OK] 颜色新增行插在原有 setStyleSheet 之后，不会被覆盖")

    # 实际落盘验证
    ok, msg = sp.apply_patch({"file": path, "edits": patch["edits"]})
    assert ok, f"落盘失败: {msg}"
    result = open(path, encoding="utf-8").read()
    print("\n=== 落盘后源码 ===")
    print(result)

    # 验证落盘后：富文本保留字号
    assert "font-size:39px" in result, "落盘后丢失字号"
    assert "RepoPulse666" in result, "落盘后丢失新文字"
    # 验证颜色 setStyleSheet 在 f-string 之后
    lines = result.splitlines()
    ss_lines = [i for i, ln in enumerate(lines) if "setStyleSheet" in ln]
    assert len(ss_lines) >= 2, f"应该有两行 setStyleSheet，实际 {len(ss_lines)}"
    # 新增的纯字符串 setStyleSheet 应该在 f-string 之后
    pure_ss = [i for i in ss_lines if '"color: #C22573' in lines[i]]
    fstring_ss = [i for i in ss_lines if "f\"color" in lines[i]]
    assert pure_ss and fstring_ss and pure_ss[0] > fstring_ss[0], \
        f"新增 setStyleSheet({pure_ss}) 应在 f-string({fstring_ss}) 之后"
    print("[OK] 落盘后颜色在 f-string 之后，不会被覆盖")

    import py_compile
    py_compile.compile(path, doraise=True)
    print("[OK] 落盘后源码语法正确")
    print("\nREGRESSION_TEST PASS")
finally:
    os.unlink(path)
