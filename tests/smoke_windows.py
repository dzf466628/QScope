# -*- coding: utf-8 -*-
"""QSCOPE 探针回归冒烟：启动真实 RepoPulse，自动弹出多个对话框，
验证探针能否把「后续新出现的窗口」全部抓进树。

用法（RepoPulse venv）：
  set QSCOPE_AGENT=1 & set QSCOPE_SESSION=smoke2
  set PYTHONPATH=<dudu>/agent
  python smoke_windows.py <RepoPulse工程根>
"""
import json
import os
import sys
import traceback

# 1) 装探针 hook（与 sitecustomize 注入完全同路径）
from QSCOPE_probe.bootstrap import install

install()

root = os.path.abspath(sys.argv[1]) if len(sys.argv) > 1 else os.getcwd()
sys.path.insert(0, root)
os.chdir(root)

from PyQt6.QtWidgets import QApplication
from PyQt6.QtCore import QTimer

from app.ui.theme import apply_theme
from app.ui.main_window import MainWindow
from app.ui.dialogs import SettingsDialog, ProjectDialog, GitDialog

app = QApplication(sys.argv)
apply_theme(app)
win = MainWindow()
win.show()

opened = []


def open_dialogs():
    for name, factory in (
        ("SettingsDialog", lambda: SettingsDialog(win)),
        ("ProjectDialog", lambda: ProjectDialog(win)),
        ("GitDialog", lambda: GitDialog(win, project=None)),
    ):
        try:
            dlg = factory()
            dlg.show()
            opened.append((name, dlg))
            print(f"[smoke] opened {name}", flush=True)
        except Exception as e:
            print(f"[smoke] open {name} failed: {e!r}", flush=True)
            traceback.print_exc()


def report():
    tree_path = os.path.join(os.environ.get("TEMP", "/tmp"),
                             f"QSCOPE_tree_{os.environ.get('QSCOPE_SESSION', 'x')}.json")
    try:
        with open(tree_path, "r", encoding="utf-8") as f:
            data = json.load(f)
        print(f"[smoke] === tree: windows={len(data['windows'])} count={data['count']} ===", flush=True)
        for w in data["windows"]:
            print(f"[smoke]  - [{w.get('windowKind')}] {w['cls']} "
                  f"title={w.get('windowTitle','')!r} visible={w['visible']} "
                  f"modal={w.get('modal')} children={w['childCount']}", flush=True)
    except Exception as e:
        print(f"[smoke] report failed: {e!r}", flush=True)


def finish():
    print("[smoke] done, exiting", flush=True)
    os._exit(0)


QTimer.singleShot(2500, open_dialogs)
QTimer.singleShot(5500, report)
QTimer.singleShot(7000, finish)

app.exec()
