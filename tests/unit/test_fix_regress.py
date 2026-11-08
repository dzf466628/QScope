# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""源码回写修复回归：f-string 字节偏移 / GBK 编码 / SVG 归属 / BOM 保留。

不依赖 Qt：直接驱动 source_patch 的 AST 逻辑，用临时文件验证写回结果。
"""
import ast
import os
import sys
import tempfile

sys.path.insert(0, os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), "agent"))
from qscope_probe import source_patch  # noqa: E402

TMP = tempfile.gettempdir()
failures: list[str] = []


def check(name: str, cond: bool, detail: str = "") -> None:
    print(f"  [{'OK' if cond else 'FAIL'}] {name}" + (f"：{detail}" if detail and not cond else ""))
    if not cond:
        failures.append(name)


def write(path: str, data: bytes) -> None:
    with open(path, "wb") as f:
        f.write(data)


# 1) f-string setStyleSheet + 中文行：原实现按字符索引切字节偏移会写坏该行
p1 = os.path.join(TMP, "qs_regress_fstr.py")
write(p1, 'label = QLabel("hi")\nlabel.setStyleSheet(f"颜色:{c}; font-size: 10px;")\n'.encode("utf-8"))
cur = {"text": "hi", "userChanges": {"fontSize": "21"}}
ok, _ = source_patch.apply_patch(source_patch.build_patch(object(), p1, 1, cur))
out1 = open(p1, encoding="utf-8").read()
try:
    ast.parse(out1)
    syntax1 = True
except SyntaxError:
    syntax1 = False
check("f-string 中文行样式追加", ok and syntax1 and "font-size: 21px" in out1 and "颜色:{c}" in out1, out1)

# 2) GBK 编码文件：原实现 UnicodeDecodeError，且回写必须保持原编码
p2 = os.path.join(TMP, "qs_regress_gbk.py")
write(p2, '# -*- coding: gbk -*-\nbtn = QPushButton("按钮")\nbtn.move(10, 20)\n'.encode("gbk"))
cur2 = {"text": "按钮", "x": 33, "y": 20, "w": 80, "h": 24, "inLayout": False,
        "userChanges": {"x": "33"}}
ok2, _ = source_patch.apply_patch(source_patch.build_patch(object(), p2, 2, cur2))
raw2 = open(p2, "rb").read()
try:
    txt2 = raw2.decode("gbk")
    kept_gbk = True
except UnicodeDecodeError:
    txt2 = raw2.decode("utf-8", errors="replace")
    kept_gbk = False
try:
    ast.parse(txt2)
    syntax2 = True
except SyntaxError:
    syntax2 = False
check("GBK 编码回写且保持编码", ok2 and kept_gbk and syntax2 and "btn.move(33, 20)" in txt2, txt2)

# 3) SVG 归属：同文件多个 SVG 时只改目标控件的
p3 = os.path.join(TMP, "qs_regress_svg.py")
src3 = ('a = QLabel("x")\na.setText(\'<svg stroke="#111111" stroke-width="1"><rect/></svg>\')\n'
        'b = QLabel("y")\nb.setText(\'<svg stroke="#222222" stroke-width="2"><rect/></svg>\')\n')
write(p3, src3.encode("utf-8"))
cur3 = {"text": "y", "userChanges": {"svgStroke": "#FF0000"}}
ok3, _ = source_patch.apply_patch(source_patch.build_patch(object(), p3, 3, cur3))
out3 = open(p3, encoding="utf-8").read()
check("SVG 回写控件归属", ok3 and 'stroke="#FF0000"' in out3 and 'stroke="#111111"' in out3, out3)

# 4) UTF-8 BOM 保留 / 无 BOM 文件不凭空加 BOM
p4 = os.path.join(TMP, "qs_regress_bom.py")
write(p4, b"\xef\xbb\xbf" + 'w = QLabel("t")\nw.move(1, 2)\n'.encode("utf-8"))
cur4 = {"text": "t", "x": 9, "y": 2, "w": 80, "h": 24, "inLayout": False,
        "userChanges": {"x": "9"}}
ok4, _ = source_patch.apply_patch(source_patch.build_patch(object(), p4, 1, cur4))
bom_kept = open(p4, "rb").read(3) == b"\xef\xbb\xbf"
check("UTF-8 BOM 保留", ok4 and bom_kept and "w.move(9, 2)" in open(p4, encoding="utf-8-sig").read())

p5 = os.path.join(TMP, "qs_regress_nobom.py")
write(p5, 'w = QLabel("t")\nw.move(1, 2)\n'.encode("utf-8"))
ok5, _ = source_patch.apply_patch(source_patch.build_patch(object(), p5, 1, cur4))
check("无 BOM 文件保持无 BOM", ok5 and open(p5, "rb").read(3) != b"\xef\xbb\xbf")

# 6) 密码框掩码（需要 Qt）
try:
    from PyQt6.QtWidgets import QApplication, QLineEdit
    app = QApplication.instance() or QApplication([])
    from qscope_probe.serializer import widget_text
    le = QLineEdit()
    le.setText("secret-pass")
    plain = widget_text(le)
    le.setEchoMode(QLineEdit.EchoMode.Password)
    masked = widget_text(le)
    check("密码框明文不进树", plain == "secret-pass" and masked == "••••", f"plain={plain!r} masked={masked!r}")
except Exception as e:
    print(f"  [SKIP] 密码框掩码（Qt 不可用：{e!r}）")

# 7) 样式等值回写：改成又改回原值不应产生重复声明噪声
p7 = os.path.join(TMP, "qs_regress_equal.py")
write(p7, 'label = QLabel("hi")\nlabel.setStyleSheet("color: red; font-size: 12px;")\n'.encode("utf-8"))
p_equal = source_patch.build_patch(object(), p7, 1,
                                   {"text": "hi", "userChanges": {"fg": "red"}})
p_part = source_patch.build_patch(object(), p7, 1,
                                  {"text": "hi", "userChanges": {"fg": "red", "fontSize": "20"}})
part_new = p_part["edits"][0]["new"] if p_part["edits"] else ""
check("等值样式不产生噪声补丁",
      len(p_equal["edits"]) == 0 and len(p_part["edits"]) == 1
      and "20px" in part_new and part_new.count("red") == 1,
      f"equal={len(p_equal['edits'])} part={part_new!r}")

# 8) f-string setStyleSheet：值含定界引号/大括号必须安全转义（语法完好 + 求值还原）
import re as _re  # noqa: E402

p8 = os.path.join(TMP, "qs_regress_fstr_esc.py")
write(p8, 'label = QLabel("hi")\nlabel.setStyleSheet(f"font-size: {s}px; color: blue;")\n'.encode("utf-8"))


def _eval_ss(path):
    src = open(path, encoding="utf-8").read()
    ast.parse(src)  # 语法必须完好
    line = [l for l in src.splitlines() if "setStyleSheet" in l][0]
    expr = _re.search(r'setStyleSheet\(((?:f)?["\'].*["\'])\)\s*$', line.strip()).group(1)
    return eval(expr, {"s": 16})


ok8a, _ = source_patch.apply_patch(source_patch.build_patch(
    object(), p8, 1, {"text": "hi", "userChanges": {"fontFamily": 'My"Font'}}))
val8a = _eval_ss(p8)
check("f-string 值含双引号安全转义",
      ok8a and 'font-family: \'My"Font\';' in val8a, val8a)

write(p8, 'label = QLabel("hi")\nlabel.setStyleSheet(f"font-size: {s}px; color: blue;")\n'.encode("utf-8"))
ok8b, _ = source_patch.apply_patch(source_patch.build_patch(
    object(), p8, 1, {"text": "hi", "userChanges": {"fontFamily": "Wei{rd"}}))
val8b = _eval_ss(p8)
check("f-string 值含大括号安全转义", ok8b and "Wei{rd" in val8b, val8b)

p8c = os.path.join(TMP, "qs_regress_fstr_sq.py")
write(p8c, "label = QLabel('hi')\nlabel.setStyleSheet(f'font-size: {s}px')\n".encode("utf-8"))
ok8c, _ = source_patch.apply_patch(source_patch.build_patch(
    object(), p8c, 1, {"text": "hi", "userChanges": {"fontFamily": "O'Neil"}}))
val8c = _eval_ss(p8c)
check("f-string 单引号定界 + QSS 转义保留",
      ok8c and "O\\'Neil" in val8c, val8c)

# 9) plainText（清除富文本格式）必须回写源码
p9 = os.path.join(TMP, "qs_regress_plain.py")
write(p9, 'label = QLabel("<b>加粗字</b>")\n'.encode("utf-8"))
ok9, _ = source_patch.apply_patch(source_patch.build_patch(
    object(), p9, 1, {"text": "加粗字", "userChanges": {"plainText": "<b>加粗字</b>"}}))
out9 = open(p9, encoding="utf-8").read()
check("plainText 清除格式可回写", ok9 and "加粗字" in out9, out9)

print()
if failures:
    print("FAILED:", ", ".join(failures))
    raise SystemExit(1)
print("FIX_REGRESS PASS")
