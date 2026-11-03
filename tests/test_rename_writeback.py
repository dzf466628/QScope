# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""objectName 改名：运行时改得动、源码只改定义处、引用位置只报告不改。

这是「最小安全版」的验收：改名最容易出的事故是"改完看着对，运行起来样式没了"——
因为 QSS 的 `#id`、`findChild(..., "id")` 还指着旧名字。所以这里断言三件事：

1. SET objectName 之后运行时确实改成了新名字（树上能看到）；
2. 补丁只改 `setObjectName("...")` 那一处字面量，不动任何引用；
3. 工程里其它引用旧名字的位置被**列出来**（helpers.py 的 findChild、style.qss 的 #id），
   而且 `#old_name_2` 这种前缀相同的选择器**不能**被误判成引用。
"""
import json
import os
import subprocess
import sys
import tempfile
import threading
import time

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
AGENT = os.path.join(ROOT, "agent")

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


DEMO = '''# -*- coding: utf-8 -*-
import sys
from PyQt6.QtWidgets import QApplication, QMainWindow, QPushButton

app = QApplication(sys.argv)
w = QMainWindow()
w.setWindowTitle("R")
btn = QPushButton("确定", w)
btn.setObjectName("old_name")
btn.move(20, 20)
w.show()
app.exec()
'''

HELPERS = '''# -*- coding: utf-8 -*-
from PyQt6.QtWidgets import QPushButton


def find_ok(root):
    return root.findChild(QPushButton, "old_name")
'''

STYLE = """#old_name { color: #ff0000; }
#old_name_2 { color: #00ff00; }
"""

workdir = tempfile.mkdtemp(prefix="rename_")
main_py = os.path.join(workdir, "main.py")
helpers_py = os.path.join(workdir, "helpers.py")
style_qss = os.path.join(workdir, "style.qss")
with open(main_py, "w", encoding="utf-8") as f:
    f.write(DEMO)
with open(helpers_py, "w", encoding="utf-8") as f:
    f.write(HELPERS)
with open(style_qss, "w", encoding="utf-8") as f:
    f.write(STYLE)

sid = "rn" + str(os.getpid())
tree_file = os.path.join(tempfile.gettempdir(), f"QSCOPE_tree_{sid}.json")
patch_file = os.path.join(tempfile.gettempdir(), f"QSCOPE_patch_{sid}.json")

env = os.environ.copy()
env["PYTHONPATH"] = AGENT + os.pathsep + env.get("PYTHONPATH", "")
env.update(QSCOPE_AGENT="1", QSCOPE_WORKDIR=workdir, QSCOPE_SESSION=sid,
           PYTHONUTF8="1", QT_QPA_PLATFORM="offscreen")

proc = subprocess.Popen([sys.executable, main_py], stdin=subprocess.PIPE,
                        stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                        env=env, text=True, cwd=workdir)

# 后台线程收输出：直接 readline 会在没有新行时阻塞，等待超时就永远走不到。
# 把「收」和「判」分开，断言才不会因为读的顺序卡住。
_log: list[str] = []


def _drain() -> None:
    try:
        for line in proc.stdout:            # type: ignore[union-attr]
            _log.append(line.rstrip("\n"))
    except Exception:
        pass


threading.Thread(target=_drain, daemon=True).start()


def wait_until(pred, timeout: float = 15.0) -> bool:
    end = time.time() + timeout
    while time.time() < end:
        if any(pred(ln) for ln in _log):
            return True
        time.sleep(0.05)
    return False


def send(cmd: str) -> bool:
    try:
        proc.stdin.write(cmd + "\n")    # type: ignore[union-attr]
        proc.stdin.flush()              # type: ignore[union-attr]
        return True
    except Exception as e:
        print(f"[warn] 写命令 {cmd!r} 失败（目标进程可能已退出）：{e!r}")
        return False


def find_node(node: dict, name: str):
    if node.get("objectName") == name:
        return node
    for child in node.get("children") or []:
        hit = find_node(child, name)
        if hit:
            return hit
    return None


try:
    check("探针 ready", wait_until(lambda s: s.startswith("QSCOPE=ready")))
    time.sleep(2)

    with open(tree_file, encoding="utf-8") as f:
        tree = json.load(f)
    btn = None
    for win in tree["windows"]:
        btn = find_node(win, "old_name")
        if btn:
            break
    check("树里能找到 objectName=old_name 的按钮", btn is not None)
    if not btn:
        raise SystemExit(1)

    bid = btn["id"][1:]
    send(f"SET:{bid}:objectName:new_name")
    time.sleep(1.2)

    with open(tree_file, encoding="utf-8") as f:
        tree2 = json.load(f)
    renamed = None
    for win in tree2["windows"]:
        renamed = find_node(win, "new_name")
        if renamed:
            break
    check("SET objectName 后运行时已改名（树上可见 new_name）", renamed is not None)
    check("改名后控件 id 不变（后续命令仍能命中）",
          renamed is not None and renamed["id"] == btn["id"],
          f'{renamed["id"] if renamed else "?"} vs {btn["id"]}')

    # 撤销：Ctrl+Z 走的是 UNSET → apply_set(旧值)，改名必须和别的属性一样能退回去
    send(f"UNSET:{bid}:objectName")
    time.sleep(1.0)
    with open(tree_file, encoding="utf-8") as f:
        tree3 = json.load(f)
    restored = None
    for win in tree3["windows"]:
        restored = find_node(win, "old_name")
        if restored:
            break
    check("UNSET 能把 objectName 撤回旧名字（Ctrl+Z 可用）", restored is not None)

    # 再改一次，让后面的回写断言有东西可写
    send(f"SET:{bid}:objectName:new_name")
    time.sleep(1.0)

    send("PATCH_ALL")
    time.sleep(2.0)

    with open(patch_file, encoding="utf-8") as f:
        patch = json.load(f)
    edits = []
    for fp in patch.get("multiFiles") or []:
        edits.extend(fp.get("edits") or [])
    name_edits = [e for e in edits if "objectName" in (e.get("note") or "")]
    check("补丁里有一条 objectName 改动", len(name_edits) == 1,
          f"实际 {len(name_edits)} 条：{[e.get('note') for e in edits]}")
    if name_edits:
        e = name_edits[0]
        check("补丁改的是定义处的旧名字字面量",
              "old_name" in e.get("old", ""), e.get("old", "")[:80])
        check("补丁写入的是新名字", "new_name" in e.get("new", ""), e.get("new", "")[:80])

    refs = patch.get("renameRefs") or []
    ref_files = {os.path.basename(r["file"]) for r in refs}
    check("引用扫描覆盖 findChild（helpers.py）", "helpers.py" in ref_files, str(ref_files))
    check("引用扫描覆盖 QSS #id（style.qss）", "style.qss" in ref_files, str(ref_files))
    check("定义行自身不算引用（main.py 不在清单里）", "main.py" not in ref_files, str(ref_files))
    check("前缀相同的 #old_name_2 不被误判",
          all("old_name_2" not in r["text"] for r in refs),
          str([r["text"] for r in refs]))
    check("引用项带 file/line/text 三样",
          all(r.get("file") and r.get("line") and r.get("text") for r in refs), str(refs[:2]))

    send("APPLY")
    applied = wait_until(lambda s: "APPLY_OK" in s or "APPLY_FAIL" in s, 8.0)
    ok_line = next((s for s in _log if "APPLY_OK" in s or "APPLY_FAIL" in s), "")
    check("APPLY 返回结果", applied, "\n".join(_log[-8:]))
    check("APPLY 成功", "APPLY_OK" in ok_line, ok_line)

    with open(main_py, encoding="utf-8") as f:
        written = f.read()
    check("源码里 setObjectName 已改成新名字",
          'setObjectName("new_name")' in written, written[written.find("setObjectName"):][:80])
    check("改写保留了原有的双引号风格（diff 只动名字，不动引号）",
          "setObjectName('new_name')" not in written)
    check("源码里不再有旧名字字面量", '"old_name"' not in written)

    with open(helpers_py, encoding="utf-8") as f:
        check("引用文件完全没有被改（helpers.py 保持原样）", f.read() == HELPERS)
    with open(style_qss, encoding="utf-8") as f:
        check("QSS 文件完全没有被改（style.qss 保持原样）", f.read() == STYLE)

    send("QUIT")
    time.sleep(1.0)
finally:
    if proc.poll() is None:
        try:
            proc.kill()
        except Exception:
            pass

print(f"\n=== 通过 {_ok} 项，失败 {_bad} 项 ===")
print("RENAME_WRITEBACK " + ("PASS" if _bad == 0 else "FAIL"))
raise SystemExit(1 if _bad else 0)
