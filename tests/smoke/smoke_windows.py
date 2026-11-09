# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""QScope 探针回归：多窗口捕获（自包含，不依赖任何外部工程）。

在临时目录生成一个 PyQt6 演示程序，同样以「PYTHONPATH + QSCOPE_* 环境变量」注入，
运行中依次弹出多个对话框/菜单，验证：

  1) 启动时的主窗口立即入树；
  2) 运行中才出现的对话框「出现即自动入树」（Show 事件 + 2 秒定时对账双保险）；
  3) 带 parent 的 QDialog 作为独立顶层窗口列出，并带「归属窗口」信息，
     不会混进父窗口的控件树里重复出现；
  4) Qt 自建窗口（QMenu 内部件等）被标记为 internal，不冒充用户窗口；
  5) 每个控件的源码位置能定位到演示工程内的 file:line。

历史包袱说明：本脚本最初硬依赖外部项目 RepoPulse 的 app.ui.* 模块，
仓库里没有该工程时必然 ModuleNotFoundError: No module named 'app'。
现改为自建演示程序（与 e2e_injection.py 同思路），可在任意环境独立跑通。

用法：
  python tests/smoke_windows.py
子进程使用 offscreen 平台插件，无需桌面交互，可在自动化环境运行。
"""
from __future__ import annotations

import json
import os
import queue
import subprocess
import sys
import tempfile
import threading
import time

# tests/smoke/smoke_windows.py → 仓库根（三层：smoke → tests → 根）
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
AGENT = os.path.join(ROOT, "agent")

DIALOG_NAMES = ("SettingsDialog", "ProjectDialog", "GitDialog")

# 演示程序：主窗口 + 3 个运行中弹出的对话框（两个带 parent，一个不带）。
DEMO_APP = '''# -*- coding: utf-8 -*-
import sys
from PyQt6.QtCore import QTimer
from PyQt6.QtWidgets import (
    QApplication, QMainWindow, QWidget, QVBoxLayout, QPushButton, QLabel,
    QLineEdit, QComboBox, QDialog, QMenuBar, QMenu,
)


class SettingsDialog(QDialog):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.setWindowTitle("Settings")
        lay = QVBoxLayout(self)
        lay.addWidget(QLabel("User name"))
        box = QLineEdit(self)
        box.setObjectName("userEdit")
        lay.addWidget(box)
        btn = QPushButton("OK", self)
        btn.setObjectName("settingsOk")
        lay.addWidget(btn)


class ProjectDialog(QDialog):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.setWindowTitle("Project")
        lay = QVBoxLayout(self)
        lay.addWidget(QLabel("Projects"))
        lay.addWidget(QPushButton("Open", self))


class GitDialog(QDialog):
    # 故意不传 parent：验证无父对话框同样能独立入树
    def __init__(self):
        super().__init__()
        self.setWindowTitle("Git")
        lay = QVBoxLayout(self)
        lay.addWidget(QLabel("Branch"))
        lay.addWidget(QPushButton("Commit", self))


class MainWin(QMainWindow):
    def __init__(self):
        super().__init__()
        self.setWindowTitle("Window Smoke Main")
        self.resize(520, 360)
        central = QWidget(self)
        self.setCentralWidget(central)
        lay = QVBoxLayout(central)
        title = QLabel("Window Smoke", central)
        title.setObjectName("titleLabel")
        lay.addWidget(title)
        self.btn = QPushButton("placeholder", central)
        self.btn.setObjectName("placeholderButton")
        lay.addWidget(self.btn)
        # 下拉框的弹层容器由 Qt 在事件循环内部自建：用于验证「Qt 内部窗口」
        # 被正确标记 internal，且不会被误挂上假源码位置（如 app.exec() 行）。
        self.cb = QComboBox(central)
        self.cb.setObjectName("combo")
        self.cb.addItems(["item-a", "item-b"])
        lay.addWidget(self.cb)

        bar = QMenuBar(self)
        menu = QMenu("File", bar)
        menu.addAction("New")
        menu.addSeparator()
        locked = menu.addAction("Locked")
        locked.setEnabled(False)
        sub = menu.addMenu("More")
        sub.addAction("Deep Item")
        bar.addMenu(menu)
        self.setMenuBar(bar)

        # 持有引用，避免被 GC 提前回收（真实工程里通常由 self 持有）
        self._dlgs = []
        self._eph = None

    def open_ephemeral(self):
        """模拟"弹一下就关"的右键菜单：弹层 + 一个菜单项，稍后销毁。"""
        m = QMenu(self)
        m.addAction("Ephemeral Item")
        m.popup(self.mapToGlobal(self.rect().center()))
        self._eph = m

    def kill_ephemeral(self):
        """关闭并销毁浮层：之后它不在 topLevelWidgets 里，只能靠快照看。"""
        if self._eph is not None:
            self._eph.close()
            self._eph.deleteLater()
            self._eph = None

    def open_dialogs(self):
        for cls in (SettingsDialog, ProjectDialog):
            d = cls(self)          # 带 parent：应作为独立顶层窗口 + 归属窗口信息
            d.show()
            self._dlgs.append(d)
        g = GitDialog()            # 无 parent
        g.show()
        self._dlgs.append(g)
        self.cb.showPopup()        # 触发 Qt 自建弹层容器


app = QApplication(sys.argv)
win = MainWin()
win.show()
QTimer.singleShot(900, win.open_dialogs)
QTimer.singleShot(1200, win.open_ephemeral)
# 关闭/销毁往前挪到 6s：原来 3000ms 时，前面的用例在负载高（比如同时跑别的回归）
# 就会把"菜单还活着"的窗口整个错过，快照自然抓不到——测试假红过一次，
# 值得为它留出余量。探针侧行为不变，只是给测试一点时间。
QTimer.singleShot(6000, win.kill_ephemeral)


def tick():
    # 持续制造树变化，验证「改完会重抓」而窗口列表始终完整
    n = getattr(tick, "n", 0) + 1
    tick.n = n
    win.btn.setText("placeholder %d" % n)
    if n < 3:
        QTimer.singleShot(400, tick)


QTimer.singleShot(1600, tick)
app.exec()
'''


def fail(msg: str) -> None:
    print("WINDOW_SMOKE FAIL:", msg)
    sys.exit(1)


def walk(node: dict):
    yield node
    for c in node.get("children", []):
        yield from walk(c)


def find_by_object_name(node: dict, name: str):
    for n in walk(node):
        if n.get("objectName") == name:
            return n
    return None


def main() -> None:
    workdir = tempfile.mkdtemp(prefix="qscope_wsmoke_")
    app_path = os.path.join(workdir, "main.py")
    with open(app_path, "w", encoding="utf-8") as f:
        f.write(DEMO_APP)

    session = "wsmoke" + str(os.getpid())
    tree_file = os.path.join(tempfile.gettempdir(), f"QSCOPE_tree_{session}.json")
    if os.path.exists(tree_file):
        os.remove(tree_file)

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
        env=env, text=True, encoding="utf-8", errors="replace",
        cwd=workdir,
    )

    notifications: list[str] = []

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

    def read_until(predicate, timeout: float):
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
            if not line:
                continue
            notifications.append(line)
            if predicate(line):
                return line

    def load_tree():
        try:
            with open(tree_file, "r", encoding="utf-8") as f:
                return json.load(f)
        except (OSError, json.JSONDecodeError):
            return None

    try:
        if read_until(lambda s: s.startswith("QSCOPE=ready"), 15) is None:
            fail("未收到 ready，输出：\n" + "\n".join(notifications[-20:]))
        print("[wsmoke] runtime ready")

        # ---- 1) 主窗口（启动即在树里）----
        first = None

        def main_window_seen(line: str) -> bool:
            nonlocal first
            if not line.startswith("QSCOPE=tree"):
                return False
            data = load_tree()
            if not data:
                return False
            if any(w.get("windowKind") == "main" for w in data.get("windows", [])):
                first = data
                return True
            return False

        if read_until(main_window_seen, 15) is None:
            fail("主窗口未入树")
        main_win = next(w for w in first["windows"] if w.get("windowKind") == "main")
        print(f"[wsmoke] 主窗口入树：{main_win['cls']} count={first['count']}")

        # 源码定位必须在演示工程内
        title_node = find_by_object_name(main_win, "titleLabel")
        if title_node is None:
            fail("树中未找到 objectName=titleLabel")
        src = title_node.get("srcPath") or ""
        if not src.startswith(workdir) or f":{title_node.get('srcLine')}" not in src:
            fail(f"源码定位异常：{src!r}（应指向 {workdir}\\main.py）")
        print(f"[wsmoke] 源码定位正常：{os.path.basename(src)}")

        # ---- 2) 运行中弹出的 3 个对话框全部入树 ----
        final = None

        def tree_ready(line: str) -> bool:
            """等三个对话框 + 至少一个 Qt 内部窗口（下拉弹层）都在树里。"""
            nonlocal final
            if not line.startswith("QSCOPE=tree"):
                return False
            data = load_tree()
            if not data:
                return False
            classes = {w.get("cls") for w in data.get("windows", [])}
            has_internal = any(w.get("internal") is True for w in data.get("windows", []))
            if set(DIALOG_NAMES).issubset(classes) and has_internal:
                final = data
                return True
            return False

        if read_until(tree_ready, 15) is None:
            data = load_tree() or {}
            got = {w.get("cls") for w in data.get("windows", [])}
            fail(f"树未达预期。期望包含 {DIALOG_NAMES} 与至少 1 个 internal 窗口，"
                 f"实际 {sorted(c for c in got if c)}")
        print(f"[wsmoke] 运行中弹出 {len(DIALOG_NAMES)} 个对话框全部入树："
              f"窗口 {len(final['windows'])} 个，控件 {final['count']} 个")

        dialogs = {w["cls"]: w for w in final["windows"] if w.get("cls") in DIALOG_NAMES}
        for name in DIALOG_NAMES:
            d = dialogs[name]
            if d.get("windowKind") != "dialog":
                fail(f"{name} 的 windowKind 应为 dialog，实际 {d.get('windowKind')!r}")
            if d.get("visible") is not True:
                fail(f"{name} 已 show 但 visible 不为 True")

        # ---- 3) 带 parent 的对话框：独立顶层 + 归属窗口；且不在父树里重复 ----
        for name in ("SettingsDialog", "ProjectDialog"):
            d = dialogs[name]
            if d.get("ownerWindowId") != main_win["id"]:
                fail(f"{name} 带 parent，归属窗口应为主窗口，实际 {d.get('ownerWindowId')!r}")
        if dialogs["GitDialog"].get("ownerWindowId"):
            fail("GitDialog 未传 parent，不应带 ownerWindowId")
        if len(final["windows"]) != len({w["id"] for w in final["windows"]}):
            fail("窗口列表存在重复 id")

        # 顶层窗口不应跨层级重复出现在主窗口子树里
        for n in walk(main_win):
            if n.get("isWindow") and n.get("id") != main_win.get("id"):
                fail(f"顶层窗口 {n.get('cls')} 重复出现在主窗口子树里")

        # ---- 4) Qt 自建窗口：标 internal，且不挂假源码位置 ----
        # 下拉框弹层容器由 Qt 在事件循环内部创建，Python 栈上只有停在
        # app.exec() 那一行的帧——它必须被判为「无源码位置」而不是挂在 exec 行上，
        # 否则属性面板会显示假位置，保存时还可能把改动写到 app.exec() 那一行。
        internal = [w for w in final["windows"] if w.get("internal") is True]
        if not internal:
            classes = sorted(w.get("cls") or "?" for w in final["windows"])
            fail(f"未识别出任何 Qt 内部窗口（下拉弹层应被标记 internal）。窗口类名：{classes}")

        for w in final["windows"]:
            if w.get("internal") is not True:
                continue
            if w.get("srcPath"):
                fail(f"Qt 内部窗口 {w.get('cls')} 被误挂源码位置：{w.get('srcPath')}")
            if w.get("objectName") or w.get("windowTitle"):
                fail(f"Qt 内部窗口 {w.get('cls')} 不应带 objectName/标题")

        # 反向保护：用户自己的窗口/对话框绝不能被误标 internal
        for w in final["windows"]:
            if w.get("cls") in DIALOG_NAMES or w.get("windowKind") == "main":
                if w.get("internal") is True:
                    fail(f"用户窗口 {w.get('cls')} 被误标为 internal")
        for name in DIALOG_NAMES:
            if not dialogs[name].get("srcPath"):
                fail(f"用户对话框 {name} 应有源码位置，实际为空")

        # 源码位置不能落在事件循环行上（app.exec() 之类）
        for w in final["windows"]:
            src = w.get("srcPath") or ""
            if src.endswith("main.py:1") and w.get("windowKind") == "main":
                fail(f"主窗口源码位置可疑：{src}")
        print(f"[wsmoke] Qt 内部窗口标记正常：{len(internal)} 个 internal（均无源码位置），"
              f"用户对话框未被误标")

        # ---- 5) 菜单项（QAction）：探针要能把菜单"拆开"列出来 ----
        # 这是 2026-10-20 补的能力：QAction 不是 QWidget，child_widgets() 枚举不到，
        # 于是菜单在树里是空壳（实测 children 恒为空），用户看不到里面有哪些项。
        actions = []
        for w in final["windows"]:
            actions.extend(n for n in walk(w) if n.get("isAction"))
        texts = [a.get("name") or "" for a in actions]

        if "New" not in texts:
            fail(f"菜单项未入树（应有 New）。已枚举到的动作：{texts!r}")
        new_act = next(a for a in actions if a.get("name") == "New")
        if not new_act.get("enabled"):
            fail("菜单项 New 应为可用状态")

        if "Locked" not in texts:
            fail(f"禁用菜单项未入树：{texts!r}")
        locked = next(a for a in actions if a.get("name") == "Locked")
        if locked.get("enabled") is not False:
            fail("菜单项 Locked 是 setEnabled(False)，应上报 enabled=false")

        if not any(a.get("separator") for a in actions):
            fail("分隔线未标记（addSeparator 应上报 separator=true）")

        more = next((a for a in actions if a.get("name") == "More"), None)
        if more is None or not more.get("hasSubmenu"):
            fail(f"子菜单入口应上报 hasSubmenu=true。动作：{texts!r}")
        if "Deep Item" not in texts:
            fail(f"子菜单内的项未入树（应有 Deep Item）：{texts!r}")

        # 菜单项是只读节点：不能带源码位置（带了属性面板就会显示假行号）
        for a in actions:
            if a.get("srcPath"):
                fail(f"菜单项 {a.get('name')!r} 不该有源码位置：{a.get('srcPath')}")
            if a.get("isWindow"):
                fail(f"菜单项 {a.get('name')!r} 不该被当成窗口")
            # visible 必须恒为 True：QAction.isVisible() 反映"菜单此刻弹着没有"，
            # 照实上报会被宿主默认的「不显示隐藏元素」整片过滤掉（菜单平时都是收起的）。
            if a.get("visible") is not True or a.get("hidden"):
                fail(f"菜单项 {a.get('name')!r} 应恒报 visible=true，"
                     f"实际 visible={a.get('visible')} hidden={a.get('hidden')}")
        print(f"[wsmoke] 菜单项枚举正常：{len(actions)} 个动作（含分隔线/禁用/子菜单）")

        # ---- 5.5) 浮层快照：弹一下就关的菜单，关闭销毁后仍要能查到 ----
        # 演示程序在 1200ms 弹一个 "Ephemeral Item" 菜单，3000ms close + deleteLater。
        # 销毁后它不在 topLevelWidgets 里，只能靠探针缓存的快照补回。
        snap = None
        deadline = time.time() + 10
        while time.time() < deadline and snap is None:
            proc.stdin.write("TREE\n")
            proc.stdin.flush()
            read_until(lambda s: s.startswith("QSCOPE=tree"), 5)
            data = load_tree()
            if not data:
                continue
            for w in data.get("windows", []):
                if not w.get("snapshot"):
                    continue
                names = [n.get("name") for n in walk(w) if n.get("isAction")]
                if "Ephemeral Item" in names:
                    snap = w
                    break
            if snap is None:
                time.sleep(0.4)

        if snap is None:
            live_names = []
            for w in (load_tree() or {}).get("windows", []):
                live_names.extend(n.get("name") for n in walk(w) if n.get("isAction"))
            fail(f"已销毁的浮层没有补回快照（应含 Ephemeral Item）。当前动作：{live_names!r}")
        if snap.get("windowKind") != "menu":
            fail(f"快照的 windowKind 应为 menu，实际 {snap.get('windowKind')!r}")
        if snap.get("visible") is not True:
            fail("快照节点必须恒为可见，否则会被默认过滤掉")
        if not snap.get("snapshotNote"):
            fail("快照节点缺少 snapshotNote，界面无法说明它是什么")
        print(f"[wsmoke] 浮层快照正常：{snap.get('cls')} 的子项 "
              f"{[n.get('name') for n in walk(snap) if n.get('isAction')]}")

        # ---- 6) 命令链路仍正常（回归保护）----
        for cmd in ("TREE", "PICK_ON", "PICK_OFF", "CLEAR"):
            proc.stdin.write(cmd + "\n")
            proc.stdin.flush()
            time.sleep(0.3)
        if proc.poll() is not None:
            fail(f"命令执行过程中目标进程意外退出 code={proc.returncode}")
        print("[wsmoke] TREE/PICK_ON/PICK_OFF/CLEAR 正常")

        proc.stdin.write("QUIT\n")
        proc.stdin.flush()
        try:
            proc.wait(timeout=8)
        except subprocess.TimeoutExpired:
            proc.kill()
            fail("QUIT 后进程未退出")
        if proc.returncode != 0:
            fail(f"QUIT 退出码异常：{proc.returncode}")

        print("WINDOW_SMOKE PASS")
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait(timeout=5)


if __name__ == "__main__":
    main()
