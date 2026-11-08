# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""真实 PyQt 工程验收：把 QScope 的完整链路在指定工程上跑一遍。

用法：
  python tests/acceptance_pyqt_project.py <PyQt工程根> [--python <解释器>] [--keep]

与既有回归的区别：那些用的是自建的小 demo，这里跑的是**真实规模工程**，
能暴露「小工程看不出来」的问题：多文件源码归属、深层布局、真实控件类型分布、
大 UI 的 dump 开销、以及回写落到真实源码结构上是否正确。

链路覆盖

  阶段一（只读，直接跑真实工程，绝不动源码）
    1. 注入启动：PYTHONPATH + QSCOPE_* 环境变量，sitecustomize 自动挂载
    2. 收树：窗口/控件统计、internal 标记、源码定位覆盖率
    3. 命令链路：TREE / SELECT / PICK_ON / PICK_OFF / CLEAR
    4. SET 实时改：文本/颜色/字号/可见性 → 回到树里核对确实生效
    5. 性能：dump 耗时

  阶段二（在工程副本上做，含落盘）
    6. PATCH_ALL 生成补丁：改动条数、跨文件分布、skipped 噪声
    7. APPLY 落盘：改动落到正确文件/行、文件仍可解析、**其余文件零改动**

设计原则：绝不修改传入的真实工程。阶段二先在临时目录做完整副本，
所有落盘都发生在副本上；--keep 可保留副本供人工检查。
"""
from __future__ import annotations

import argparse
import ast
import json
import os
import shutil
import subprocess
import sys
import threading
import tempfile
import time

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
AGENT = os.path.join(ROOT, "agent")

PASS: list[str] = []
FAIL: list[str] = []
SKIP: list[str] = []


def check(name: str, ok: bool, detail: str = "") -> None:
    (PASS if ok else FAIL).append(name)
    print(f"  [{'OK' if ok else 'FAIL'}] {name}" + ("" if ok else f"：{detail}"))


def skip(name: str, why: str) -> None:
    SKIP.append(name)
    print(f"  [SKIP] {name}：{why}")


# ---------------- 探针会话封装 ----------------

class Probe:
    """以 Host 完全相同的方式启动目标程序并与之通信。"""

    COPY_EXCLUDE = {".venv", ".git", "build", "dist", "__pycache__", ".pytest_cache"}

    def __init__(self, workdir: str, python: str, session: str, data_dir: str | None = None):
        self.workdir = os.path.abspath(workdir)
        self.python = python
        self.sid = session
        # 工程数据目录（备份 + 改动历史）。不传就退回探针的旧全局位置，
        # 但那会在真实 %APPDATA% 里堆东西，测试一律显式给一个临时目录。
        self.data_dir = data_dir
        tmp = tempfile.gettempdir()
        self.tree_file = os.path.join(tmp, f"QSCOPE_tree_{session}.json")
        self.patch_file = os.path.join(tmp, f"QSCOPE_patch_{session}.json")
        self.history_file = (os.path.join(data_dir, "history.jsonl") if data_dir else "")
        self.backup_root = (os.path.join(data_dir, "backup") if data_dir else "")
        self.proc: subprocess.Popen | None = None
        self.lines: list[str] = []
        # 常驻读线程：持续把 stdout 吸进 lines。
        # 不能只在 wait_for 里读 —— 那样两次 wait_for 之间产生的输出会留在管道里，
        # 后面的断言扫到的就是过期内容（而且长时间不读还有写满管道阻塞目标进程的风险）。
        self._lock = threading.Lock()
        self._reader: threading.Thread | None = None

    def start(self, timeout: float = 60.0) -> bool:
        env = os.environ.copy()
        env["PYTHONPATH"] = AGENT + os.pathsep + env.get("PYTHONPATH", "")
        env["QSCOPE_AGENT"] = "1"
        env["QSCOPE_WORKDIR"] = self.workdir
        env["QSCOPE_SESSION"] = self.sid
        if self.data_dir:
            env["QSCOPE_DATA_DIR"] = self.data_dir
        env["PYTHONUTF8"] = "1"
        env["PYTHONIOENCODING"] = "utf-8"
        env.setdefault("QT_QPA_PLATFORM", "offscreen")
        self.proc = subprocess.Popen(
            [self.python, os.path.join(self.workdir, "main.py")],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
            env=env, text=True, encoding="utf-8", errors="replace", cwd=self.workdir,
        )
        self._reader = threading.Thread(target=self._read_loop, daemon=True)
        self._reader.start()
        return self.wait_for(lambda s: s.startswith("QSCOPE=ready"), timeout) is not None

    def _read_loop(self) -> None:
        try:
            assert self.proc and self.proc.stdout
            for raw in self.proc.stdout:
                line = raw.strip()
                if line:
                    with self._lock:
                        self.lines.append(line)
        except Exception:
            pass

    def snapshot(self) -> list[str]:
        with self._lock:
            return list(self.lines)

    def wait_for(self, predicate, timeout: float):
        end = time.time() + timeout
        idx = 0
        while time.time() < end:
            snap = self.snapshot()
            while idx < len(snap):
                if predicate(snap[idx]):
                    return snap[idx]
                idx += 1
            time.sleep(0.05)
        return None

    def tail(self, n: int = 12) -> str:
        return "\n".join(self.snapshot()[-n:])

    def send(self, cmd: str) -> None:
        """与 Host 完全一致的长度帧协议：@<字节长度>\\n<内容>\\n。

        必须写原始字节（走 .buffer）：文本层的通用换行会把负载里的 '\\n' 翻成
        '\\r\\n'，而探针是按头部声明的字节数精确 read(length) 的，一旦负载被撑长
        就会读到错的字节、后续帧全部错位。
        """
        assert self.proc and self.proc.stdin
        data = cmd.encode("utf-8")
        buf = self.proc.stdin.buffer
        self.proc.stdin.flush()
        buf.write(f"@{len(data)}\n".encode("ascii"))
        buf.write(data)
        buf.write(b"\n")
        buf.flush()

    def tree(self) -> dict | None:
        try:
            with open(self.tree_file, encoding="utf-8") as f:
                return json.load(f)
        except (OSError, json.JSONDecodeError):
            return None

    def refresh_tree(self, timeout: float = 30.0) -> dict | None:
        before = (self.tree() or {}).get("version", 0)
        self.send("TREE")
        self.wait_for(
            lambda s: s.startswith("QSCOPE=tree")
            and (self.tree() or {}).get("version", 0) > before, timeout)
        return self.tree()

    def patch(self) -> dict | None:
        try:
            with open(self.patch_file, encoding="utf-8") as f:
                return json.load(f)
        except (OSError, json.JSONDecodeError):
            return None

    def stop(self) -> None:
        if self.proc and self.proc.poll() is None:
            try:
                self.send("QUIT")
                self.proc.wait(timeout=10)
            except Exception:
                try:
                    self.proc.kill()
                except Exception:
                    pass


def walk(node: dict):
    yield node
    for c in node.get("children", []):
        yield from walk(c)


def all_nodes(tree: dict):
    for w in tree.get("windows", []):
        yield from walk(w)


def src_file(node: dict) -> str:
    """srcPath 形如 C:\\proj\\ui\\main_window.py:2256 → 取文件部分。

    注意必须按最后一个 ':' 切（盘符也含 ':'），而且**不能**直接对 srcPath
    做 endswith('.py')——它带着 ':行号'。
    """
    p = str(node.get("srcPath") or "")
    i = p.rfind(":")
    return p[:i] if i > 2 else p


# 可改文本的控件：既认 Qt 原生类名，也认自定义子类——后者靠 role 归类
# （serializer 按类名映射角色，自定义类多为 Unknown，所以两边都要收）
#
# 刻意**不收** QGroupBox / role=Group：分组框的文本是 title，探针没有 setTitle 分支，
# 属性面板对它给的是只读行（README「改不了的属性：下拉框当前项、分组框标题等」）。
# 把它当候选会让断言挑中一个产品明确标为只读的控件，然后判"SET 文本没生效"——
# 2026-11-08 实测的 3 个假红就是这么来的（同一根因连带导致 PATCH_ALL 0 edits）。
#
# QPlainTextEdit / QTextEdit **在候选内**：2026-11-08 修掉 OPT-064 后，探针的 text 分支
# 在 setText 缺席时会回退 setPlainText，面板那条 `SET:text:` 路径对它们已经生效。
TEXT_CLASSES = {"QLabel", "QPushButton", "QCheckBox", "QRadioButton",
                "QLineEdit", "QToolButton", "QCommandLinkButton",
                "QTextEdit", "QPlainTextEdit"}
TEXT_ROLES = {"Button", "Label", "Input", "TextArea", "CheckBox", "Radio"}


def pick_write_targets(root: str, nodes, limit: int = 6) -> list[dict]:
    """挑出可用于「改文本 → 回写源码」的控件，尽量分散在不同源文件。

    要求：有源码位置、看得见、类名或角色属于文本类、源码文件在工程内。
    优先带有非空文本的（空文本往往源码里没有可替换的字面量）。
    """
    root_n = os.path.normcase(os.path.abspath(root))
    cand = []
    for n in nodes:
        f = src_file(n)
        if not f.endswith(".py"):
            continue
        if not os.path.normcase(os.path.abspath(f)).startswith(root_n):
            continue
        if n.get("visible") is not True:
            continue
        if n.get("cls") not in TEXT_CLASSES and n.get("role") not in TEXT_ROLES:
            continue
        cand.append(n)
    cand.sort(key=lambda n: (0 if (n.get("name") or "").strip() else 1,))
    by_file: dict[str, list[dict]] = {}
    for n in cand:
        by_file.setdefault(src_file(n), []).append(n)
    # 先每个源文件取一个（保证跨文件覆盖），再用同文件的第 2、3… 个补足 limit。
    # 早期版本每个文件只取一个，单文件工程就只剩 1 个候选；一旦那个控件的创建语句
    # 恰好是 `layout.addWidget(QLabel(...))` 这种同行多调用（回写闸门会拒绝），
    # 整条回写链路就没有任何可用目标，看起来像产品坏了。
    first_round = [lst[0] for lst in by_file.values()]
    rest = [x for lst in by_file.values() for x in lst[1:]]
    return (first_round + rest)[:limit]


def copy_project(src: str, dst: str) -> None:
    def ignore(_dir, names):
        return [n for n in names if n in Probe.COPY_EXCLUDE]
    shutil.copytree(src, dst, ignore=ignore, dirs_exist_ok=True)


def py_files(root: str) -> dict[str, str]:
    """root 下所有 .py 的内容快照（排除虚拟环境等）。"""
    out = {}
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = [d for d in dirnames if d not in Probe.COPY_EXCLUDE]
        for fn in filenames:
            if fn.endswith(".py"):
                p = os.path.join(dirpath, fn)
                try:
                    with open(p, "rb") as f:
                        out[p] = f.read().decode("utf-8", errors="replace")
                except OSError:
                    pass
    return out


# ---------------- 阶段一：只读链路 ----------------

def phase1(project: str, python: str) -> dict:
    print("\n" + "=" * 70)
    print("阶段一：真实工程只读链路（注入 / 收树 / 命令 / 实时改）")
    print("=" * 70)

    probe = Probe(project, python, "acc1" + str(os.getpid()),
                  data_dir=os.path.join(tempfile.gettempdir(), f"qs_acc1_{os.getpid()}"))
    try:
        t0 = time.time()
        if not probe.start():
            check("注入启动并收到 ready", False, "\n".join(probe.lines[-15:]))
            return {}
        check("注入启动并收到 ready", True)
        print(f"       启动到 ready 用时 {time.time() - t0:.1f}s")

        t0 = time.time()
        tree = probe.wait_for(lambda s: s.startswith("QSCOPE=tree"), 30) and probe.tree()
        first_dump = time.time() - t0
        if not tree or not tree.get("windows"):
            check("收到控件树", False, f"tree={tree}")
            return {}
        check("收到控件树", True)

        n_win = len(tree["windows"])
        n_ctl = tree["count"]
        real_win = sum(1 for w in tree["windows"] if w.get("internal") is not True)
        internal = n_win - real_win
        print(f"       窗口 {n_win} 个（真实 {real_win}，internal {internal}）· 控件 {n_ctl} 个"
              f" · 首帧 {first_dump:.1f}s")

        # 源码定位覆盖率：这是回写能力的前提
        nodes = list(all_nodes(tree))
        with_src = [n for n in nodes if n.get("srcPath")]
        # 用去掉了 :行号 的文件路径做归属判断（直接比 srcPath 会因为尾部 ':行号' 失配）
        root_n = os.path.normcase(os.path.abspath(project))
        src_in_root = [n for n in with_src
                       if os.path.normcase(os.path.abspath(src_file(n))).startswith(root_n)]
        ratio = len(with_src) / max(1, len(nodes))
        print(f"       源码定位：{len(with_src)}/{len(nodes)}（{ratio:.0%}），"
              f"其中落在工程内 {len(src_in_root)}")
        # 判据是"够不够回写"，不是"覆盖率考高分"：探针只对在工程代码里创建的控件
        # 有调用栈，Qt 内部件（滚动区容器、分隔条手柄、视图端口…）天然没有。
        # 阈值原为 50%，在 50 个控件的小样本上实测 46%~54% 来回跳，同一份代码
        # 时而红时而绿（2026-11-08 连跑复现）。改成 30% + 绝对条数双条件：
        # 既能挡住"集体丢定位"的真退化，又不因小样本波动误报。
        check("源码定位覆盖率 > 30% 且可定位控件 >= 10（回写前提）",
              ratio > 0.3 and len(src_in_root) >= 10,
              f"实际 {ratio:.0%}（{len(src_in_root)} 个可定位）")
        check("所有 srcPath 都落在工程目录内", len(with_src) == len(src_in_root),
              f"越界 {len(with_src) - len(src_in_root)} 个")

        # internal 判定健全性
        bad_internal = [w for w in tree["windows"]
                        if w.get("internal") is True and (w.get("srcPath") or w.get("windowTitle"))]
        check("internal 窗口不带源码位置/标题（判定自洽）", not bad_internal,
              f"{[(w['cls'], w.get('srcPath')) for w in bad_internal[:3]]}")

        # 命令链路
        probe.send("TREE"); time.sleep(1.0)
        probe.send("PICK_ON"); time.sleep(0.4)
        probe.send("PICK_OFF"); time.sleep(0.4)
        probe.send("CLEAR"); time.sleep(0.4)
        if probe.proc.poll() is not None:
            check("命令链路不导致目标退出", False, f"exit={probe.proc.returncode}")
            return {}
        check("命令链路不导致目标退出", True)

        main_win = next((w for w in tree["windows"] if w.get("windowKind") == "main"), None)
        if main_win:
            probe.send(f"SELECT:{main_win['id'][1:]}")
            got_preview = probe.wait_for(lambda s: s.startswith("QSCOPE=preview"), 10)
            check("SELECT 生成控件预览", got_preview is not None and probe.proc.poll() is None)
        else:
            skip("SELECT 生成控件预览", "树中没有 windowKind=main 的窗口")

        # 实时改：挑几个有源码位置、可改文本的控件
        picked = pick_write_targets(project, src_in_root)
        files = sorted({os.path.basename(src_file(n)) for n in picked})
        print(f"       实时改目标：{len(picked)} 个控件，来自 {len(files)} 个源文件 {files}")

        if not picked:
            skip("SET 实时改属性", "没有找到可改文本的控件")
            return {"tree": tree, "targets": []}

        changed = []
        for i, node in enumerate(picked):
            marker = f"QSCOPE验收{i}"
            probe.send(f"SET:{node['id'][1:]}:text:{marker}")
            changed.append((node, marker))
            time.sleep(0.25)
        time.sleep(1.5)
        probe.send("TREE")
        time.sleep(2.0)
        tree2 = probe.tree() or tree

        applied = 0
        for node, marker in changed:
            cur = next((n for n in all_nodes(tree2) if n.get("id") == node["id"]), None)
            if cur and cur.get("name") == marker:
                applied += 1
        check("SET 文本在树里确实生效", applied == len(changed),
              f"{applied}/{len(changed)} 生效")

        # 再挑一个控件验证颜色与可见性（走 QSS 注入路径）
        c0 = picked[0]
        probe.send(f"SET:{c0['id'][1:]}:fg:#FF3296")
        probe.send(f"SET:{c0['id'][1:]}:fontSize:20")
        time.sleep(1.2)
        probe.send("TREE")
        time.sleep(1.5)
        tree3 = probe.tree() or tree2
        cur0 = next((n for n in all_nodes(tree3) if n.get("id") == c0["id"]), None)
        ss = (cur0 or {}).get("styleSheet") or ""
        fs = ((cur0 or {}).get("font") or {}).get("size")
        check("SET 颜色/字号写入样式表",
              "#FF3296" in ss.upper() and str(fs) == "20",
              f"styleSheet={ss!r} fontSize={fs}")

        # 未保存改动计数：探针每次收树在通知里带 changed=N，
        # 宿主机靠它决定「回首页/切工程」前要不要拦一下。
        changed = None
        for ln in reversed(probe.lines):
            if "changed=" in ln:
                try:
                    changed = int(ln.split("changed=")[1].split()[0])
                except (IndexError, ValueError):
                    pass
                break
        check("收树上报未保存改动数（changed=N）", changed is not None,
              "通知里没有 changed= 字段")
        check("改过之后改动计数 > 0", (changed or 0) > 0, f"changed={changed}")

        # THUMB：抓主窗口截图当工程库卡片封面
        thumb = os.path.join(tempfile.gettempdir(), f"qscope_thumb_{os.getpid()}.png")
        try:
            if os.path.exists(thumb):
                os.remove(thumb)
        except OSError:
            pass
        probe.send("THUMB:" + thumb)
        got_thumb = False
        for _ in range(80):
            if os.path.exists(thumb) and os.path.getsize(thumb) > 0:
                got_thumb = True
                break
            time.sleep(0.1)
        size = os.path.getsize(thumb) if os.path.exists(thumb) else 0
        check("THUMB 生成工程缩略图", got_thumb and size > 200, f"size={size}")
        if got_thumb:
            with open(thumb, "rb") as f:
                sig = f.read(8)
            check("缩略图是合法 PNG", sig == b"\x89PNG\r\n\x1a\n", f"签名={sig!r}")
            try:
                os.remove(thumb)
            except OSError:
                pass
        else:
            # 失败时把探针自己报的原因带出来，否则只能看到一个 size=0
            err = [ln for ln in probe.snapshot() if "thumb" in ln.lower()]
            check("失败时探针给出了原因", False, err[-3:] if err else "探针没有任何 thumb 相关输出")

        # dump 性能
        t0 = time.time()
        probe.refresh_tree()
        dt = time.time() - t0
        print(f"       单次 TREE dump 往返 {dt:.2f}s（{n_ctl} 控件）")
        check("单次 dump 往返 < 6s", dt < 6.0, f"实际 {dt:.2f}s")

        probe.stop()
        exit_ok = probe.proc.returncode == 0
        check("QUIT 后正常退出（exit 0）", exit_ok, f"exit={probe.proc.returncode}")

        return {"tree": tree, "targets": picked}
    finally:
        probe.stop()


# ---------------- 阶段二：副本上的完整回写 ----------------

def phase2(project: str, python: str, keep: bool) -> None:
    print("\n" + "=" * 70)
    print("阶段二：完整回写链路（在工程副本上做，真实工程不受影响）")
    print("=" * 70)

    tmp_root = tempfile.mkdtemp(prefix="qscope_acc_")
    copy = os.path.join(tmp_root, os.path.basename(project.rstrip("\\/")))
    print(f"       副本：{copy}")
    try:
        copy_project(project, copy)
        before = py_files(copy)
        print(f"       快照 {len(before)} 个 .py 文件")

        probe = Probe(copy, python, "acc2" + str(os.getpid()),
                      data_dir=os.path.join(tmp_root, "_qscope_data"))
        try:
            if not probe.start():
                check("副本上注入启动", False, "\n".join(probe.lines[-15:]))
                return
            check("副本上注入启动", True)
            tree = probe.wait_for(lambda s: s.startswith("QSCOPE=tree"), 30) and probe.tree()
            if not tree:
                check("副本上收到控件树", False)
                return
            check("副本上收到控件树", True)

            nodes = [n for n in all_nodes(tree) if n.get("srcPath")]
            picked = pick_write_targets(copy, nodes, limit=5)
            if not picked:
                skip("回写链路", "副本里没有可用于回写的控件")
                return
            names = [os.path.relpath(src_file(n), copy) for n in picked]
            print(f"       回写目标 {len(picked)} 个控件，分布在：{names}")

            for i, n in enumerate(picked):
                probe.send(f"SET:{n['id'][1:]}:text:QSCOPE回写验收{i}")
                time.sleep(0.3)
            time.sleep(1.5)

            probe.send("PATCH_ALL")
            got = probe.wait_for(lambda s: "PATCH_ALL:" in s, 30)
            if got is None:
                check("PATCH_ALL 返回结果", False, "\n".join(probe.lines[-15:]))
                return
            check("PATCH_ALL 返回结果", True)
            print(f"       {got}")

            payload = probe.patch()
            if not payload:
                check("读到补丁 JSON", False)
                return
            check("读到补丁 JSON", True)

            mf = payload.get("multiFiles") or []
            total_edits = sum(len(f.get("edits") or []) for f in mf)
            skipped = payload.get("skipped") or []
            conflicts = payload.get("conflicts") or []
            print(f"       补丁：{total_edits} 处改动 / {len(mf)} 个文件；"
                  f"skipped {len(skipped)} 条，conflicts {len(conflicts)} 条")
            for s in skipped[:8]:
                print(f"         skipped: {s}")

            check("补丁包含改动", total_edits > 0, f"edits={total_edits}")
            check("补丁无重叠冲突", not conflicts, f"{conflicts[:3]}")
            # 判据按**目标里实际有多少个不同源文件**来定，不写死 2：
            # 单文件工程（如 fixtures/pyqt_demo）不可能产出 2 个文件，写死就永远红。
            expected_files = len({src_file(n) for n in picked})
            check("改动落在传入的目标文件里",
                  len(mf) >= min(expected_files, 2),
                  f"文件数 {len(mf)} / 目标 {len(picked)} 个控件、{expected_files} 个文件")

            if not total_edits:
                return

            # 落盘。注意探针的结果是包在 QSCOPE=log session=... 里的，
            # 必须按子串匹配（Host 侧 WaitForLogAsync 也是 Contains 语义）。
            probe.send("APPLY")
            res = probe.wait_for(lambda s: "APPLY_" in s, 30)
            if res is None:
                check("APPLY 返回结果", False, "\n".join(probe.lines[-15:]))
                return
            print(f"       {res}")
            check("APPLY 报告成功", "APPLY_OK" in res, res)

            # ---- 落盘结果校验 ----
            after = py_files(copy)
            changed = [p for p in before if p in after and before[p] != after[p]]
            removed = [p for p in before if p not in after]
            touched_by_patch = {f["file"] for f in mf}
            norm = lambda p: os.path.normcase(os.path.abspath(p))

            check("落盘只改动了补丁涉及的文件",
                  all(norm(p) in {norm(t) for t in touched_by_patch} for p in changed),
                  f"改动了 {[os.path.relpath(p, copy) for p in changed]}")
            check("没有文件被删除", not removed, f"{removed}")

            syntax_bad = []
            for p in changed:
                try:
                    ast.parse(after[p], filename=p)
                except SyntaxError as e:
                    syntax_bad.append(f"{os.path.relpath(p, copy)}: {e.msg}")
            check("改动后的文件全部仍可解析", not syntax_bad, f"{syntax_bad}")

            marker_ok = sum(1 for p in changed if "QSCOPE回写验收" in after[p])
            check("每个被改动的文件都写进了回写标记",
                  changed and marker_ok == len(changed),
                  f"{marker_ok}/{len(changed)} 个文件含标记")

            # 行级损伤检查：只允许「等量替换」或「少量新增行」
            damage = []
            for p in changed:
                a, b = before[p], after[p]
                la, lb = a.count("\n") + 1, b.count("\n") + 1
                # 逐行比对，统计真正不同的行
                import difflib
                diff = list(difflib.unified_diff(a.splitlines(), b.splitlines(), n=0, lineterm=""))
                added = sum(1 for l in diff if l.startswith("+") and not l.startswith("+++"))
                removed_l = sum(1 for l in diff if l.startswith("-") and not l.startswith("---"))
                if removed_l > added + 2:
                    damage.append(f"{os.path.relpath(p, copy)}: -{removed_l} +{added}")
                print(f"       {os.path.relpath(p, copy)}: 行数 {la}→{lb}，"
                      f"差异 -{removed_l} +{added}")
            check("没有大段内容被误删", not damage, f"{damage}")

            # ---- 改动历史：探针侧的落盘 + 备份是否足以回退 ----
            # 这段补上「历史真的被写出来了」与「用备份能还原源码」两个环节：
            # C# 侧的解析与回退由 HostSmoke 覆盖，两边合起来才是完整链路。
            check("生成了改动历史文件", os.path.isfile(probe.history_file),
                  f"{probe.history_file}")
            entries = []
            try:
                with open(probe.history_file, encoding="utf-8") as f:
                    entries = [json.loads(ln) for ln in f if ln.strip()]
            except (OSError, json.JSONDecodeError) as ex:
                check("历史文件可解析（一行一条 JSON）", False, repr(ex))
            if entries:
                check("历史文件可解析（一行一条 JSON）", True)
                e0 = entries[-1]
                check("历史条目带时间/文件/改动数/备份目录",
                      bool(e0.get("time")) and e0.get("files") and e0.get("totalEdits")
                      and any(fl.get("backupDir") for fl in e0["files"]),
                      f"keys={sorted(e0.keys())}")
                check("历史里的改动数与补丁一致",
                      e0.get("totalEdits") == total_edits,
                      f"历史 {e0.get('totalEdits')} vs 补丁 {total_edits}")

                # 备份足以回退：备份目录里的原件内容 == 落盘前的内容
                revertable = 0
                for fl in e0["files"]:
                    bd = fl.get("backupDir")
                    if not bd:
                        continue
                    bak = os.path.join(probe.backup_root, bd, os.path.basename(fl["path"]))
                    if not os.path.isfile(bak):
                        continue
                    # 用备份内容覆盖回源码，应当与快照（落盘前）完全一致
                    with open(bak, "rb") as f:
                        bak_bytes = f.read()
                    rel = os.path.relpath(fl["path"], copy)
                    orig = before.get(os.path.normpath(os.path.join(copy, rel)))
                    if orig is not None and bak_bytes == orig.encode("utf-8"):
                        revertable += 1
                check("备份内容 = 落盘前的原件（回退可用）",
                      revertable == len(e0["files"]),
                      f"{revertable}/{len(e0['files'])} 个文件的备份与改动前一致")
            else:
                check("历史文件可解析（一行一条 JSON）", False, "没有条目")

            probe.stop()
        finally:
            probe.stop()
    finally:
        if keep:
            print(f"       副本已保留：{copy}")
        else:
            shutil.rmtree(tmp_root, ignore_errors=True)


def main() -> int:
    ap = argparse.ArgumentParser(description="真实 PyQt 工程验收")
    ap.add_argument("project", help="PyQt 工程根目录（含 main.py）")
    ap.add_argument("--python", default="", help="目标解释器（默认用工程内 .venv）")
    ap.add_argument("--keep", action="store_true", help="保留工程副本")
    args = ap.parse_args()

    project = os.path.abspath(args.project)
    if not os.path.isfile(os.path.join(project, "main.py")):
        print(f"[验收] {project} 下没有 main.py")
        return 64

    python = args.python
    if not python:
        cand = os.path.join(project, ".venv", "Scripts", "python.exe")
        python = cand if os.path.isfile(cand) else sys.executable
    print(f"[验收] 工程     : {project}")
    print(f"[验收] 解释器   : {python}")
    print(f"[验收] 探针     : {AGENT}")

    try:
        phase1(project, python)
    except Exception as e:
        import traceback
        traceback.print_exc()
        FAIL.append(f"阶段一异常：{e!r}")

    try:
        phase2(project, python, args.keep)
    except Exception as e:
        import traceback
        traceback.print_exc()
        FAIL.append(f"阶段二异常：{e!r}")

    print("\n" + "=" * 70)
    print(f"通过 {len(PASS)} 项，失败 {len(FAIL)} 项，跳过 {len(SKIP)} 项")
    if FAIL:
        print("失败：")
        for f in FAIL:
            print("  -", f)
        print("\nACCEPTANCE FAIL")
        return 1
    print("ACCEPTANCE PASS")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
