# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""验证 stretch 回写 + 改后程序可真实运行（带自动退出）。"""
import json, os, subprocess, sys, tempfile, time
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
AGENT = os.path.join(ROOT, "agent")

DEMO = '''# -*- coding: utf-8 -*-
import sys
from PyQt6.QtWidgets import QApplication, QMainWindow, QLabel, QWidget, QHBoxLayout
app = QApplication(sys.argv)
w = QMainWindow(); c = QWidget(); w.setCentralWidget(c)
lay = QHBoxLayout(c)
a = QLabel("A"); a.setObjectName("a"); lay.addWidget(a)
b = QLabel("B"); b.setObjectName("b"); lay.addWidget(b)
w.show()
app.exec()
'''

# 运行器：导入改后的 main，但 800ms 后自动退出
RUNNER = '''
import importlib.util, sys
from PyQt6.QtCore import QTimer
from PyQt6.QtWidgets import QApplication
# 预建 app：demo 里的 QApplication(sys.argv) 会复用这个实例
app = QApplication.instance() or QApplication(sys.argv)
QTimer.singleShot(800, app.quit)
spec = importlib.util.spec_from_file_location("m", sys.argv[1])
mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mod)   # demo 内部 app.exec() 到点退出
print("RERUN_OK")
'''

workdir = tempfile.mkdtemp(prefix="st_")
ap = os.path.join(workdir, "main.py")
rp = os.path.join(workdir, "runner.py")
open(ap, "w", encoding="utf-8").write(DEMO)
open(rp, "w", encoding="utf-8").write(RUNNER)
sid = "st" + str(os.getpid())
tf = os.path.join(tempfile.gettempdir(), f"QSCOPE_tree_{sid}.json")
pf = os.path.join(tempfile.gettempdir(), f"QSCOPE_patch_{sid}.json")
env = os.environ.copy()
env["PYTHONPATH"] = AGENT + os.pathsep + env.get("PYTHONPATH","")
env.update(QSCOPE_AGENT="1", QSCOPE_WORKDIR=workdir, QSCOPE_SESSION=sid,
           PYTHONUTF8="1", QT_QPA_PLATFORM="offscreen")
p = subprocess.Popen([sys.executable, ap], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                     stderr=subprocess.STDOUT, env=env, text=True, cwd=workdir)

def wait_notice(prefix, timeout=10):
    end=time.time()+timeout
    while time.time()<end:
        ln=p.stdout.readline()
        if ln and ln.strip().startswith(prefix): return ln.strip()
        time.sleep(0.05)
    return None

try:
    assert wait_notice("QSCOPE=ready")
    time.sleep(2)
    data=json.load(open(tf,encoding="utf-8"))
    def find(n,obj):
        if n.get("objectName")==obj: return n
        for x in n.get("children",[]):
            r=find(x,obj)
            if r: return r
    a_node=None
    for win in data["windows"]:
        a_node=find(win,"a")
        if a_node: break
    aid=a_node["id"][1:]
    p.stdin.write(f"SET:{aid}:stretch:3\n"); p.stdin.flush(); time.sleep(1.5)
    p.stdin.write(f"PATCH:{aid}\n"); p.stdin.flush(); time.sleep(1.5)
    patch=json.load(open(pf,encoding="utf-8"))
    for e in patch["edits"]:
        print("edit:", e["note"], "|", e["old"], "->", e["new"])
    assert patch["edits"], "stretch 无 edit"
    p.stdin.write("APPLY\n"); p.stdin.flush(); time.sleep(1)
    p.stdin.write("QUIT\n"); p.stdin.flush(); time.sleep(1)
    if p.poll() is None: p.kill()
    p.wait(timeout=5)

    result=open(ap,encoding="utf-8").read()
    assert "stretch=3" in result
    print("addWidget 改后：", [l.strip() for l in result.splitlines() if "addWidget" in l])

    # 干净环境（不注入探针）实际运行改后程序
    clean_env = os.environ.copy()
    clean_env["QT_QPA_PLATFORM"]="offscreen"
    clean_env.pop("PYTHONPATH", None)
    r = subprocess.run([sys.executable, rp, ap], env=clean_env, capture_output=True,
                       text=True, timeout=15)
    print("rerun stdout tail:", r.stdout.strip().splitlines()[-1:] , "rc=", r.returncode)
    if r.returncode != 0:
        print("STDERR:", r.stderr)
    assert "RERUN_OK" in r.stdout
    print("STRETCH PASS")
finally:
    if p.poll() is None:
        p.kill()
