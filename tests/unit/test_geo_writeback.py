# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""验证绝对定位控件 move/resize 回写。"""
import json, os, subprocess, sys, tempfile, time
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
AGENT = os.path.join(ROOT, "agent")
DEMO = '''# -*- coding: utf-8 -*-
import sys
from PyQt6.QtWidgets import QApplication, QMainWindow, QPushButton
app = QApplication(sys.argv)
w = QMainWindow(); w.setWindowTitle("G")
btn = QPushButton("确定", w); btn.setObjectName("ok")
btn.move(20, 20)
btn.resize(100, 40)
w.resize(300, 200)
w.show()
app.exec()
'''
workdir=tempfile.mkdtemp(prefix="geo_"); ap=os.path.join(workdir,"main.py")
open(ap,"w",encoding="utf-8").write(DEMO)
sid="geo"+str(os.getpid())
tf=os.path.join(tempfile.gettempdir(),f"QSCOPE_tree_{sid}.json")
pf=os.path.join(tempfile.gettempdir(),f"QSCOPE_patch_{sid}.json")
env=os.environ.copy()
env["PYTHONPATH"]=AGENT+os.pathsep+env.get("PYTHONPATH","")
env.update(QSCOPE_AGENT="1",QSCOPE_WORKDIR=workdir,QSCOPE_SESSION=sid,
           PYTHONUTF8="1",QT_QPA_PLATFORM="offscreen")
p=subprocess.Popen([sys.executable,ap],stdin=subprocess.PIPE,stdout=subprocess.PIPE,
                   stderr=subprocess.STDOUT,env=env,text=True,cwd=workdir)
def wait(pre,t=10):
    end=time.time()+t
    while time.time()<end:
        ln=p.stdout.readline()
        if ln and ln.strip().startswith(pre): return ln.strip()
        time.sleep(0.05)
try:
    assert wait("QSCOPE=ready"); time.sleep(2)
    data=json.load(open(tf,encoding="utf-8"))
    def find(n):
        if n.get("objectName")=="ok": return n
        for x in n.get("children",[]):
            r=find(x)
            if r: return r
    btn=None
    for win in data["windows"]:
        btn=find(win)
        if btn: break
    bid=btn["id"][1:]
    # 改位置和尺寸
    for s in [f"SET:{bid}:x:55",f"SET:{bid}:y:66",f"SET:{bid}:w:130",f"SET:{bid}:h:55"]:
        p.stdin.write(s+"\n"); p.stdin.flush(); time.sleep(0.8)
    p.stdin.write(f"PATCH:{bid}\n"); p.stdin.flush(); time.sleep(1.5)
    patch=json.load(open(pf,encoding="utf-8"))
    for e in patch["edits"]:
        print("edit:",e["note"],"|",e["old"].strip(),"->",e["new"].strip())
    assert patch["edits"]
    p.stdin.write("APPLY\n"); p.stdin.flush(); time.sleep(1)
    p.stdin.write("QUIT\n"); p.stdin.flush(); time.sleep(1)
    if p.poll() is None: p.kill()
    p.wait(timeout=5)
    res=open(ap,encoding="utf-8").read()
    print("\n改后 move/resize：")
    for ln in res.splitlines():
        if "move" in ln or ".resize" in ln: print("  ",ln.strip())
    assert "move(55, 66)" in res and "resize(130, 55)" in res
    import py_compile; py_compile.compile(ap,doraise=True)
    print("GEO_WRITEBACK PASS")
finally:
    if p.poll() is None: p.kill()
