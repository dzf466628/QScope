# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""QScope 端到端冒烟（不依赖 RepoPulse）：

在临时目录生成一个最小 PyQt6 演示程序，完全模拟 Host 的注入方式启动它
（PYTHONPATH + QSCOPE_* 环境变量），然后通过 stdin 发命令、读 stdout 通知、
读 %TEMP% JSON，验证：
  1) sitecustomize/bootstrap 自动注入、runtime 就绪；
  2) 主窗口 + 运行中弹出的对话框都能自动入树（事件 + 对账）；
  3) TREE / SET / PICK_ON / PICK_OFF / CLEAR / QUIT 命令链路；
  4) SET 改文本后树快照里的属性确实变化。

子进程使用 offscreen 平台插件，无需桌面交互，可在自动化环境运行。
"""
import json
import os
import queue
import shutil
import subprocess
import sys
import tempfile
import atexit
import threading
import time

# tests/acceptance/e2e_injection.py → 仓库根（三层：acceptance → tests → 根）
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
AGENT = os.path.join(ROOT, "agent")

DEMO_APP = '''# -*- coding: utf-8 -*-
import sys
from PyQt6.QtCore import QTimer
from PyQt6.QtWidgets import (
    QApplication, QMainWindow, QPushButton, QLabel, QDialog, QVBoxLayout, QFrame,
)


class DemoDialog(QDialog):
    def __init__(self, parent=None):
        super().__init__(parent)
        self.setWindowTitle("Demo Dialog")
        lay = QVBoxLayout(self)
        lay.addWidget(QLabel("对话框内容"))
        lay.addWidget(QPushButton("对话框按钮"))


class MainWin(QMainWindow):
    def __init__(self):
        super().__init__()
        self.setWindowTitle("Demo Main")
        btn = QPushButton("确定", self)
        btn.setObjectName("okButton")
        self.btn = btn
        btn.move(20, 20)
        logo = QLabel(self)
        logo.setObjectName("logo")
        logo.setText(
            "<span style='color:#FF0000; font-size:30px;'>A</span>"
            "<span style='color:#0000FF; font-family:Consolas;'>BC</span>"
        )
        logo.move(20, 60)
        # 2px 分隔线：薄元素（<=3px）拾取要走「邻域吸附」那条路径，
        # 它的缓存现在由 dump 的单次遍历维护，必须有用例盯着
        line = QFrame(self)
        line.setObjectName("divider")
        line.setFrameShape(QFrame.Shape.HLine)
        line.setGeometry(20, 150, 200, 2)
        self.resize(300, 200)


app = QApplication(sys.argv)
win = MainWin()
win.show()
QTimer.singleShot(1200, lambda: DemoDialog(win).show())
app.exec()
'''


def fail(msg: str) -> None:
    print("E2E FAIL:", msg)
    sys.exit(1)


def main() -> None:
    workdir = tempfile.mkdtemp(prefix="qscope_e2e_")
    # mkdtemp 不会自己删：不挂清理的话每跑一次就在 %TEMP% 留一个（2026-11-08 清出上百个）。
    # atexit 在 sys.exit(1) 时同样会执行；子进程可能还占着文件，ignore_errors 兜底。
    atexit.register(shutil.rmtree, workdir, True)
    app_path = os.path.join(workdir, "main.py")
    with open(app_path, "w", encoding="utf-8") as f:
        f.write(DEMO_APP)

    session = "e2e" + str(os.getpid())
    tree_file = os.path.join(tempfile.gettempdir(), f"QSCOPE_tree_{session}.json")
    click_file = os.path.join(tempfile.gettempdir(), f"QSCOPE_click_{session}.json")
    for p in (tree_file, click_file):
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
        env=env, text=True, encoding="utf-8", errors="replace",
        cwd=workdir,
    )

    notifications: list[str] = []

    # 独立线程读 stdout：readline() 本身没有超时，子进程一声不吭时
    # 会把「等 15 秒后失败」变成「永远挂住」（这就是本脚本此前的真实表现）。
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
            if raw is None:          # 子进程输出结束：明确失败
                return None
            line = raw.strip()
            if line:
                notifications.append(line)
                if predicate(line):
                    return line

    try:
        # 1) 就绪
        if read_until(lambda s: s.startswith("QSCOPE=ready"), 15) is None:
            fail("未收到 ready，输出：\n" + "\n".join(notifications[-20:]))
        print("[e2e] runtime ready")

        # 2) 等对话框弹出后的树（>=2 个窗口）
        target = None

        def tree_has_dialog(line: str) -> bool:
            nonlocal target
            if not line.startswith("QSCOPE=tree"):
                return False
            try:
                with open(tree_file, "r", encoding="utf-8") as f:
                    data = json.load(f)
            except (OSError, json.JSONDecodeError):
                return False
            kinds = [w.get("windowKind") for w in data.get("windows", [])]
            if "dialog" in kinds:
                target = data
                return True
            return False

        if read_until(tree_has_dialog, 15) is None:
            fail("对话框出现后未抓到含 dialog 的树")
        print(f"[e2e] 树已含对话框：窗口 {len(target['windows'])} 个，控件 {target['count']} 个")

        # 3) 找主窗口里的 okButton，并验证源码定位（demo 文件在 workdir 内）
        button = None

        def find(node):
            nonlocal button
            if node.get("objectName") == "okButton":
                button = node
                return True
            return any(find(c) for c in node.get("children", []))

        any(find(w) for w in target["windows"])
        if button is None:
            fail("树中未找到 objectName=okButton")
        if not button.get("srcPath", "").endswith("main.py:" + str(button.get("srcLine", ""))):
            fail(f"按钮源码定位异常：{button.get('srcPath')!r}")
        print(f"[e2e] 找到按钮，源码位置 {button['srcPath']}")

        logo = None

        def find_logo(node):
            nonlocal logo
            if node.get("objectName") == "logo":
                logo = node
                return True
            return any(find_logo(c) for c in node.get("children", []))

        any(find_logo(w) for w in target["windows"])
        if logo is None or len(logo.get("richSegments", [])) != 2:
            fail(f"富文本片段解析异常：{logo!r}")
        print("[e2e] 富文本片段解析正常：2 个片段")

        # 4) SET 改文本
        before_ver = target["version"]
        hexid = button["id"][1:]  # 去掉 q 前缀
        proc.stdin.write(f"SET:{hexid}:text:已修改文本\n")
        proc.stdin.flush()

        updated = None

        def tree_updated(line: str) -> bool:
            nonlocal updated
            if not line.startswith("QSCOPE=tree"):
                return False
            try:
                with open(tree_file, "r", encoding="utf-8") as f:
                    data = json.load(f)
            except (OSError, json.JSONDecodeError):
                return False
            if data.get("version", 0) <= before_ver:
                return False

            def find_text(node):
                if node.get("objectName") == "okButton":
                    return node
                for c in node.get("children", []):
                    hit = find_text(c)
                    if hit:
                        return hit
                return None

            for w in data.get("windows", []):
                hit = find_text(w)
                if hit:
                    updated = hit
                    return True
            return False

        if read_until(tree_updated, 10) is None:
            fail("SET 后未收到更新的树")
        if updated.get("name") != "已修改文本":
            fail(f"SET 未生效，按钮文本仍为 {updated.get('name')!r}")
        print("[e2e] SET 文本生效：", updated["name"])

        # 5) SETSEG 只修改第二个富文本片段，第一段样式保持不变
        logo_id = logo["id"][1:]
        seg_before = target["version"]
        proc.stdin.write(f"SETSEG:{logo_id}:1:fontSize:18\n")
        proc.stdin.flush()

        seg_updated = None

        def segment_updated(line: str) -> bool:
            nonlocal seg_updated
            if not line.startswith("QSCOPE=tree"):
                return False
            try:
                with open(tree_file, "r", encoding="utf-8") as f:
                    data = json.load(f)
            except (OSError, json.JSONDecodeError):
                return False
            if data.get("version", 0) <= seg_before:
                return False
            for w in data.get("windows", []):
                if find_logo(w) and logo and len(logo.get("richSegments", [])) == 2:
                    seg_updated = logo
                    return logo["richSegments"][1].get("fontSize") == 18
            return False

        if read_until(segment_updated, 10) is None:
            fail(f"SETSEG 未生效：{seg_updated!r}")
        if seg_updated["richSegments"][0].get("fontSize") != 30:
            fail(f"SETSEG 错误影响了第一片段：{seg_updated!r}")
        print("[e2e] SETSEG 只修改第二片段，第一片段保持不变")

        # SET 后由 dump 刷新整树（不再单独回传 click 快照）

        # 6) 其余命令不报错
        for cmd in ("TREE", "PICK_ON", "PICK_OFF", "CLEAR"):
            proc.stdin.write(cmd + "\n")
            proc.stdin.flush()
            time.sleep(0.4)
        if proc.poll() is not None:
            fail(f"命令执行过程中目标进程意外退出 code={proc.returncode}")
        print("[e2e] TREE/PICK_ON/PICK_OFF/CLEAR 正常")

        # 6.5) SHOT：按控件 id 渲染 PNG（MCP screenshot 的通道）。
        # 尺寸必须与树里的 w/h 一致（offscreen 平台 dpr=1，所以两者可以直接比）——
        # 这条断言的真正意义是钉住「用 Qt grab 而不是屏幕截图」：
        # 换成 GDI 后，同一台机器在缩放显示器上就量对不上了。
        shot_png = os.path.join(tempfile.gettempdir(), f"QSCOPE_shot_{session}.png")
        if os.path.exists(shot_png):
            os.remove(shot_png)
        proc.stdin.write(f"SHOT:{updated['id'][1:]}:{shot_png}\n")
        proc.stdin.flush()
        if read_until(lambda s: "SHOT_OK" in s or "SHOT_FAIL" in s, 10) is None:
            fail("SHOT 没有回执")
        if not os.path.exists(shot_png):
            fail("SHOT 未产出 PNG：" + "\n".join(notifications[-10:]))
        with open(shot_png, "rb") as f:
            head = f.read(24)
        import struct
        png_w, png_h = struct.unpack(">II", head[16:24])
        if (png_w, png_h) != (updated.get("w"), updated.get("h")):
            fail(f"SHOT 尺寸不符：PNG {png_w}x{png_h}，控件 {updated.get('w')}x{updated.get('h')}")
        print(f"[e2e] SHOT 产出 {png_w}x{png_h} PNG")

        # 不存在的控件必须明确回 SHOT_FAIL，不能静默不响应
        proc.stdin.write(f"SHOT:deadbeef:{shot_png}.bad\n")
        proc.stdin.flush()
        if read_until(lambda s: "SHOT_FAIL" in s, 10) is None:
            fail("对不存在的控件 SHOT 没有回 SHOT_FAIL")
        try:
            os.remove(shot_png)
        except OSError:
            pass

        # 6.55) PICKAT：按屏幕坐标命中控件。盯的是"薄元素（<=3px）缓存"——
        # 它现在由 dump 的单次遍历顺手收（以前每次 dump 再跑一遍全树扫描），
        # 如果遍历漏收，这条 2px 分隔线就命不中。
        divider = None

        def find_divider(n):
            nonlocal divider
            if n.get("objectName") == "divider":
                divider = n
                return True
            return any(find_divider(c) for c in n.get("children", []))

        for w in target["windows"]:
            if find_divider(w):
                break
        if divider is None:
            fail("树里没有 divider（2px 分隔线），demo 改动没生效")
        cx = int(divider["screenX"]) + max(1, int(divider["w"])) // 2
        cy = int(divider["screenY"]) + max(1, int(divider["h"])) // 2
        proc.stdin.write(f"PICKAT:{cx}:{cy}\n")
        proc.stdin.flush()
        hit = read_until(lambda s: "PICKAT:" in s or "PICKAT_FAIL" in s, 10)
        if hit is None or "PICKAT_FAIL" in hit:
            fail(f"PICKAT 没有正常回执：{hit!r}")
        if divider["id"] not in hit:
            fail(f"PICKAT 没命中那条分隔线：{hit!r}（期望 {divider['id']}）")
        print(f"[e2e] PICKAT ({cx},{cy}) 命中 2px 分隔线（薄元素邻域吸附）")

        # 6.6) SETMANY：一次下发多条属性、只重抓一次树（「粘贴样式」走这条通道）。
        # 同时钉住一条曾经不一致的口径：fg 面板写的是 QSS、以前却只从调色板读，
        # 于是"改完文字颜色，下一帧又跳回原色"。现在读跟着写走。
        try:
            with open(tree_file, "r", encoding="utf-8") as f:
                many_before = json.load(f).get("version", 0)
        except (OSError, json.JSONDecodeError):
            many_before = 0
        proc.stdin.write(f'SETMANY:{updated["id"][1:]}:'
                         '[["fg","#FF0000"],["fontSize","18"]]\n')
        proc.stdin.flush()

        many_node = None

        def setmany_applied(line: str) -> bool:
            nonlocal many_node
            if not line.startswith("QSCOPE=tree"):
                return False
            try:
                with open(tree_file, "r", encoding="utf-8") as f:
                    data = json.load(f)
            except (OSError, json.JSONDecodeError):
                return False
            if data.get("version", 0) <= many_before:
                return False

            def find(n):
                if n.get("objectName") == "okButton":
                    return n
                for c in n.get("children", []):
                    hit = find(c)
                    if hit:
                        return hit
                return None

            for w in data.get("windows", []):
                hit = find(w)
                if hit:
                    many_node = hit
                    return True
            return False

        if read_until(setmany_applied, 10) is None:
            fail("SETMANY 后未收到更新的树")
        if (many_node.get("fg") or "").upper() != "#FF0000":
            fail(f"SETMANY 未改文字颜色（或 QSS 没被读回来）：{many_node.get('fg')!r}")
        if (many_node.get("font") or {}).get("size") != 18:
            fail(f"SETMANY 未改字号：{(many_node.get('font') or {}).get('size')!r}")
        print("[e2e] SETMANY 一次应用 fg + fontSize，且 fg 以 QSS 为准读回")

        # 6.7) 可见性与窗口透明度（OPT-028 PyQt 侧补齐）：运行时改 + 树回显。
        # 隐藏后探针树里 visible 应为 False（宿主的过滤是展示层行为，dump 是原始数据）。
        vis_node = None

        def find_okbtn(n):
            nonlocal vis_node
            if n.get("objectName") == "okButton":
                vis_node = n
                return True
            return any(find_okbtn(c) for c in n.get("children", []))

        def wait_btn_visible(expect):
            def check(line):
                nonlocal vis_node
                if not line.startswith("QSCOPE=tree"):
                    return False
                try:
                    with open(tree_file, "r", encoding="utf-8") as f:
                        data = json.load(f)
                except (OSError, json.JSONDecodeError):
                    return False
                for w in data.get("windows", []):
                    vis_node = None
                    if find_okbtn(w):
                        break
                return vis_node is not None and vis_node.get("visible") is expect
            return check

        proc.stdin.write(f"SET:{updated['id'][1:]}:visible:0\n")
        proc.stdin.flush()
        if read_until(wait_btn_visible(False), 10) is None:
            fail(f"SET visible:0 后树里没有变成隐藏（visible={vis_node.get('visible') if vis_node else '∅'}）")
        print("[e2e] SET visible:0 → 树里该控件 visible=False")

        proc.stdin.write(f"SET:{updated['id'][1:]}:visible:1\n")
        proc.stdin.flush()
        if read_until(wait_btn_visible(True), 10) is None:
            fail("SET visible:1 后没有恢复")
        print("[e2e] SET visible:1 → 恢复可见")

        # 窗口透明度：改主窗口，dump 里 windowOpacity 应回显 0.85
        win_id = target["windows"][0].get("id")
        if not win_id:
            fail("树里没有主窗口 id，无法测 windowOpacity")
        proc.stdin.write(f"SET:{win_id[1:]}:windowOpacity:0.85\n")
        proc.stdin.flush()

        def opacity_applied(line):
            if not line.startswith("QSCOPE=tree"):
                return False
            try:
                with open(tree_file, "r", encoding="utf-8") as f:
                    data = json.load(f)
            except (OSError, json.JSONDecodeError):
                return False
            for w in data.get("windows", []):
                if w.get("id") == win_id:
                    return abs((w.get("windowOpacity") or 0) - 0.85) < 0.01
            return False

        if read_until(opacity_applied, 10) is None:
            fail("SET windowOpacity:0.85 后树里没有回显")
        print("[e2e] SET windowOpacity:0.85 → 窗口节点回显 0.85")

        # 7) QUIT 应让进程自行退出
        proc.stdin.write("QUIT\n")
        proc.stdin.flush()
        try:
            proc.wait(timeout=8)
        except subprocess.TimeoutExpired:
            proc.kill()
            fail("QUIT 后进程未退出")
        if proc.returncode != 0:
            fail(f"QUIT 退出码异常：{proc.returncode}")
        print("[e2e] QUIT 正常退出，exit code = 0")

        print("E2E_INJECTION PASS")
    finally:
        if proc.poll() is None:
            proc.kill()
            proc.wait(timeout=5)


if __name__ == "__main__":
    main()
