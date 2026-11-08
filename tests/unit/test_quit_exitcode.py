# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""退出链路回归：注入状态下目标进程的退出码语义。

1) 目标程序崩溃（main 内未捕获异常）→ 退出码保持非零，不被探针的
   atexit 硬退出掩盖成 0（宿主靠退出码判断崩溃还是正常退出）。
2) 目标程序正常运行 → 探针接管退出后退出码为 0。
"""
import os
import subprocess
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
AGENT = os.path.join(ROOT, "agent")
failures: list[str] = []


def run_injected(code: str, session: str) -> subprocess.CompletedProcess:
    d = tempfile.mkdtemp(prefix="qs_quit_")
    main = os.path.join(d, "main.py")
    with open(main, "w", encoding="utf-8") as f:
        f.write(code)
    env = os.environ.copy()
    env.update({
        "PYTHONPATH": AGENT,
        "QSCOPE_AGENT": "1",
        "QSCOPE_WORKDIR": d,
        "QSCOPE_SESSION": session,
        "QT_QPA_PLATFORM": "offscreen",
        "PYTHONIOENCODING": "utf-8",
    })
    return subprocess.run([sys.executable, main], env=env,
                          stdin=subprocess.DEVNULL, capture_output=True, timeout=60)


# 1) QApplication 创建后、exec 之前抛未捕获异常 → 必须非零退出码
p = run_injected(
    "import sys\n"
    "from PyQt6.QtWidgets import QApplication, QLabel\n"
    "app = QApplication(sys.argv)\n"
    "QLabel('x').show()\n"
    "raise RuntimeError('boom-before-exec')\n",
    "exitcode1",
)
ok1 = p.returncode != 0 and b"RuntimeError: boom-before-exec" in p.stderr
print(f"  [{'OK' if ok1 else 'FAIL'}] 崩溃退出码非零（rc={p.returncode}）")
if not ok1:
    failures.append("crash-exit-code")

# 2) 正常创建窗口后 sys.exit(0) → 退出码 0
p2 = run_injected(
    "import sys\n"
    "from PyQt6.QtWidgets import QApplication, QLabel\n"
    "app = QApplication(sys.argv)\n"
    "QLabel('ok').show()\n"
    "sys.exit(0)\n",
    "exitcode2",
)
ok2 = p2.returncode == 0
print(f"  [{'OK' if ok2 else 'FAIL'}] 正常退出码为 0（rc={p2.returncode}）")
if not ok2:
    failures.append("clean-exit-code")

print()
if failures:
    print("FAILED:", ", ".join(failures))
    raise SystemExit(1)
print("QUIT_EXITCODE PASS")
