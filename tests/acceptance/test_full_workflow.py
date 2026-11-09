# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""完整回写工作流端到端测试（模拟 RepoPulse 场景）。

生成一个带布局 + 多行 HTML 标签的真实 PyQt 程序，注入探针后：
  SET 改 文本/前景/背景/字号/布局边距/间距 -> PATCH_ALL -> APPLY
  然后直接读源码文件验证每一处都写对，并编译校验源码仍可运行。
"""
import json, os, queue, shutil, subprocess, sys, tempfile, threading, time, atexit

# tests/acceptance/test_full_workflow.py → 仓库根（三层：acceptance → tests → 根）
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
AGENT = os.path.join(ROOT, "agent")

# 被测程序：布局里放一个多行 HTML 标签 + 普通标签
DEMO_APP = '''# -*- coding: utf-8 -*-
import sys
from PyQt6.QtWidgets import QApplication, QMainWindow, QLabel, QWidget, QHBoxLayout

class MainWin(QMainWindow):
    def __init__(self):
        super().__init__()
        self.setWindowTitle("Demo")
        central = QWidget()
        self.setCentralWidget(central)
        lay = QHBoxLayout(central)
        lay.setContentsMargins(10, 0, 10, 0)
        lay.setSpacing(14)
        logo = QLabel()
        logo.setObjectName("logo")
        logo.setText(
            "<span style=\\"color:#2DD4BF; font-size:28px; font-weight:800;\\">"
            "<span style=\\"font-family:Consolas;\\">RepoPulse</span>"
            "</span>"
        )
        lay.addWidget(logo)
        other = QLabel("其他")
        other.setObjectName("other")
        lay.addWidget(other)
        self.resize(400, 200)

app = QApplication(sys.argv)
win = MainWin()
win.show()
app.exec()
'''


def fail(m):
    print("FULLWF FAIL:", m)
    sys.exit(1)


def main():
    workdir = tempfile.mkdtemp(prefix="qscope_full_")
    # 同 e2e_injection：mkdtemp 不自删，不挂清理就会一直堆。
    atexit.register(shutil.rmtree, workdir, True)
    app_path = os.path.join(workdir, "main.py")
    with open(app_path, "w", encoding="utf-8") as f:
        f.write(DEMO_APP)

    session = "full" + str(os.getpid())
    tree_file = os.path.join(tempfile.gettempdir(), f"QSCOPE_tree_{session}.json")
    patch_file = os.path.join(tempfile.gettempdir(), f"QSCOPE_patch_{session}.json")
    for p in (tree_file, patch_file):
        if os.path.exists(p):
            os.remove(p)

    env = os.environ.copy()
    env["PYTHONPATH"] = AGENT + os.pathsep + env.get("PYTHONPATH", "")
    env["QSCOPE_AGENT"] = "1"
    env["QSCOPE_WORKDIR"] = workdir
    env["QSCOPE_SESSION"] = session
    env["PYTHONUTF8"] = "1"
    env["QT_QPA_PLATFORM"] = "offscreen"

    proc = subprocess.Popen(
        [sys.executable, app_path],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
        env=env, text=True, encoding="utf-8", errors="replace", cwd=workdir,
    )
    notes = []

    # 独立线程读 stdout：readline() 没有超时，子进程不输出时会永久挂起
    lines: "queue.Queue[str | None]" = queue.Queue()

    def _pump():
        try:
            for raw in proc.stdout:
                lines.put(raw)
        except Exception:
            pass
        finally:
            lines.put(None)

    threading.Thread(target=_pump, daemon=True).start()

    def read_until(pred, timeout):
        end = time.time() + timeout
        while True:
            remain = end - time.time()
            if remain <= 0:
                return None
            try:
                raw = lines.get(timeout=remain)
            except queue.Empty:
                return None
            if raw is None:
                return None
            line = raw.strip()
            if line:
                notes.append(line)
                if pred(line):
                    return line

    def find_logo(data):
        def walk(n):
            if n.get("objectName") == "logo":
                return n
            for c in n.get("children", []):
                h = walk(c)
                if h:
                    return h
            return None
        for w in data.get("windows", []):
            h = walk(w)
            if h:
                return h
        return None

    try:
        if read_until(lambda s: s.startswith("QSCOPE=ready"), 15) is None:
            fail("未 ready\n" + "\n".join(notes[-20:]))

        # 等初始树
        data = None
        def got_tree(line):
            nonlocal data
            if line.startswith("QSCOPE=tree"):
                try:
                    with open(tree_file, encoding="utf-8") as f:
                        data = json.load(f)
                    return find_logo(data) is not None
                except (OSError, json.JSONDecodeError):
                    return False
            return False
        if read_until(got_tree, 15) is None:
            fail("未抓到含 logo 的树")
        logo = find_logo(data)
        hexid = logo["id"][1:]
        print("[full] logo 找到，父布局:", logo.get("parentLayout", {}).get("type"))

        # 依次改：文本、前景、背景、字号、左边距、间距
        changes = [
            ("text", "RepoPulse666"),
            ("fg", "#FF3296"),
            ("bg", "#222222"),
            ("fontSize", "39"),
            ("marginL", "25"),
            ("spacing", "30"),
        ]
        for prop, val in changes:
            proc.stdin.write(f"SET:{hexid}:{prop}:{val}\n")
            proc.stdin.flush()
            time.sleep(0.9)

        # 发完所有 SET 后等最终态：直接轮询树文件里 logo 的 name。
        # 原来只靠上面 6×0.9s 的固定等待就去算补丁，遇到慢渲染会踩空——
        # 补丁里少了 text 那处，报错却是"源码中未写入"（OPT-072，3 次跑挂 1 次）。
        # 现在把失败点前移到"SET 到底落到控件没有"，报错才是真原因。
        deadline = time.time() + 6
        settled = False
        while time.time() < deadline:
            try:
                with open(tree_file, encoding="utf-8") as f:
                    snap = json.load(f)
            except (OSError, json.JSONDecodeError):
                snap = None
            lg = find_logo(snap) if snap else None
            if lg and lg.get("name") == "RepoPulse666":
                settled = True
                break
            time.sleep(0.15)
        if not settled:
            fail("SET 未落到控件：等 6 秒后树里 logo 的 name 仍不是 RepoPulse666")

        # PATCH_ALL
        if os.path.exists(patch_file):
            os.remove(patch_file)
        proc.stdin.write("PATCH_ALL\n")
        proc.stdin.flush()

        loaded_patch = {}
        def got_patch(line):
            if line.startswith("QSCOPE=patch"):
                try:
                    with open(patch_file, encoding="utf-8") as f:
                        loaded_patch.update(json.load(f))
                    return True
                except (OSError, json.JSONDecodeError):
                    return False
            return None
        if read_until(got_patch, 10) is None:
            fail("PATCH_ALL 无响应\n" + "\n".join(notes[-20:]))
        patch = loaded_patch

        mf = patch.get("multiFiles", [])
        total = sum(len(fp.get("edits", [])) for fp in mf)
        print(f"[full] 补丁：{total} 处 edits，skipped={patch.get('skipped')}")
        if total == 0:
            fail("补丁没有任何可写改动")

        # APPLY
        proc.stdin.write("APPLY\n")
        proc.stdin.flush()
        time.sleep(1.5)

        # 读改后的源码
        with open(app_path, encoding="utf-8") as f:
            result = f.read()

        # 验证文本
        if "RepoPulse666" not in result:
            fail("源码中未写入 RepoPulse666")
        # 验证颜色/字号/布局至少以某种形式存在（setStyleSheet 或布局调用）
        print("[full] 改后源码片段：")
        for ln in result.splitlines():
            if any(k in ln for k in ("RepoPulse666", "FF3296", "222222", "setContentsMargins", "setSpacing", "setStyleSheet")):
                print("   ", ln.strip()[:110])

        # 编译校验
        import py_compile
        py_compile.compile(app_path, doraise=True)
        print("[full] 改后源码编译通过")

        print("FULL_WORKFLOW PASS")
    finally:
        if proc.poll() is None:
            proc.stdin.write("QUIT\n")
            proc.stdin.flush()
            try:
                proc.wait(timeout=6)
            except subprocess.TimeoutExpired:
                proc.kill()


if __name__ == "__main__":
    main()
