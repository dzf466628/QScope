# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""探针运行时：挂在被测进程内，负责多窗口发现、全量树 dump、跨窗口拾取。

通信（零第三方依赖）：
  stdin 命令（Host -> 探针）：
    TREE                 立即重抓整棵树
    PICK_ON / PICK_OFF   拾取模式开关
    SELECT:<hexid>       按 id 选中控件（树 -> 画面联动）
    SET:<hexid>:<p>:<v>  实时改属性（x/y/w/h/text/fontSize/bold/fg/bg/visible）
    CLEAR                清除高亮
    QUIT                 退出被测程序
  stdout 短通知（探针 -> Host）：
    QSCOPE=ready pid=.. session=..
    QSCOPE=tree ver=.. windows=.. count=..
    QSCOPE=click id=..
    QSCOPE=log ..
  大数据走 %TEMP% 原子 JSON：QSCOPE_tree_<sid>.json / QSCOPE_click_<sid>.json
"""
from __future__ import annotations

# 读不到可靠原值（该属性不支持撤销）的哨兵
_UNSUPPORTED = object()

import atexit
import json
import os
from PyQt6 import sip
import queue
import sys
import tempfile
import threading
import time

from .serializer import (build_windows, serialize, set_custom_text,
                         update_custom_text_segment)


def _atomic_write(path: str, data: str) -> None:
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8", newline="") as f:
        f.write(data)
    # Windows 上宿主可能正在读目标文件，os.replace 会抛 PermissionError（对方共享读时
    # 替换仍可能失败）。重试几次即可——读盘是毫秒级的。连发 SET 高频 dump 时这个问题必现：
    # 2026-11 的能力矩阵脚本每 120ms 改一个属性，日志里成片 "dump error: PermissionError"，
    # 表现是「改了但树里没变」，看起来像探针改写失败。
    last: Exception | None = None
    for _ in range(6):
        try:
            os.replace(tmp, path)
            return
        except PermissionError as e:
            last = e
            time.sleep(0.02)
    if last is not None:
        raise last


class _Overlay:
    """高亮框：独立的置顶透明小窗，按屏幕坐标定位，鼠标穿透，不挂在目标窗口上。

    （之前作为目标窗口的子控件画框，换位置时半透明旧区域擦不干净，会留残影叠框；
     独立顶层窗 hide->move->show 干净，且跨任意窗口/对话框都准。）
    """

    def __init__(self, runtime):
        from PyQt6.QtCore import Qt
        from PyQt6.QtWidgets import QWidget

        self._rt = runtime
        self._w = QWidget()
        self._w._QSCOPE_overlay = True  # type: ignore[attr-defined]
        self._w.setWindowFlags(
            Qt.WindowType.ToolTip
            | Qt.WindowType.FramelessWindowHint
            | Qt.WindowType.WindowTransparentForInput
            | Qt.WindowType.WindowDoesNotAcceptFocus
            | Qt.WindowType.WindowStaysOnTopHint
        )
        self._w.setAttribute(Qt.WidgetAttribute.WA_TranslucentBackground)
        self._w.setAttribute(Qt.WidgetAttribute.WA_ShowWithoutActivating)
        self._w.setAttribute(Qt.WidgetAttribute.WA_TransparentForMouseEvents)
        self._color = "#3B82F6"
        self._w.hide()

        outer = self

        def paintEvent(_e):  # noqa: N802
            from PyQt6.QtGui import QPainter, QPen, QColor

            p = QPainter(outer._w)
            p.setRenderHint(p.RenderHint.Antialiasing, True)
            p.setPen(QPen(QColor(outer._color), 1.5, Qt.PenStyle.DashLine))
            p.drawRect(outer._w.rect().adjusted(0, 0, -1, -1))

        self._w.paintEvent = paintEvent  # type: ignore[method-assign]

    def show_on(self, w, color: str) -> bool:
        from PyQt6.QtCore import QRect

        self._w.hide()  # 先隐藏，避免旧位置残影
        tl = w.mapToGlobal(w.rect().topLeft())
        br = w.mapToGlobal(w.rect().bottomRight())
        rect = QRect(tl, br)
        if rect.width() < 1 or rect.height() < 1:
            return False
        self._w.setGeometry(rect)
        self._color = color
        self._w.show()
        self._w.raise_()
        return True

    def hide(self) -> None:
        try:
            self._w.hide()
        except RuntimeError:
            pass

    def window_id(self) -> int:
        return id(self._w)

    def alive(self) -> bool:
        try:
            _ = self._w.parentWidget()
            return True
        except RuntimeError:
            return False


class ProbeRuntime:
    def __init__(self, app, source_records: dict, workdirs: list[str],
                 pixmap_paths_direct: dict | None = None,
                 pixmap_paths_from_icon: dict | None = None,
                 icon_paths: dict | None = None,
                 widget_pixmap_paths: dict | None = None,
                 widget_pixmap_source: dict | None = None,
                 widget_icon_paths: dict | None = None):
        self.app = app
        self.records = source_records
        self.workdirs = workdirs
        self.pixmap_paths_direct = pixmap_paths_direct or {}
        self.pixmap_paths_from_icon = pixmap_paths_from_icon or {}
        self.icon_paths = icon_paths or {}
        # 控件 -> 图片路径映射（setPixmap 调用时记录，最可靠）
        self.widget_pixmap_paths = widget_pixmap_paths or {}
        self.widget_pixmap_source = widget_pixmap_source or {}
        # 控件 -> 图标路径映射（setIcon 调用时记录）
        self.widget_icon_paths = widget_icon_paths or {}
        # 合并查询用：优先直接路径，再用图标间接路径
        self.pixmap_paths = {**self.pixmap_paths_from_icon, **self.pixmap_paths_direct}

        self.sid = os.environ.get("QSCOPE_SESSION") or f"pid{os.getpid()}"
        tmp = tempfile.gettempdir()
        self.tree_file = os.path.join(tmp, f"QSCOPE_tree_{self.sid}.json")
        self.click_file = os.path.join(tmp, f"QSCOPE_click_{self.sid}.json")
        self.patch_file = os.path.join(tmp, f"QSCOPE_patch_{self.sid}.json")
        self.preview_file = os.path.join(tmp, f"QSCOPE_preview_{self.sid}.png")
        self._pending_patch: dict | None = None

        # 工程数据目录（宿主按工程传入）：备份与改动历史都落在这里，
        # 一个字节都不写进用户的工程目录。缺省时退回旧的全局位置。
        self.data_dir = os.environ.get("QSCOPE_DATA_DIR") or ""
        self.backup_root = os.path.join(self.data_dir, "backup") if self.data_dir else ""
        self.history_file = os.path.join(self.data_dir, "history.jsonl") if self.data_dir else ""
        # 改动历史保留条数（宿主可调；见 DESIGN「备份与历史必须一起清理」）
        try:
            self.history_keep = max(1, int(os.environ.get("QSCOPE_HISTORY_KEEP") or "50"))
        except ValueError:
            self.history_keep = 50

        self.pick_mode = False
        self.hover_widget = None
        self.selected_widget = None
        self._overlay: "_Overlay | None" = None
        self._last_pick_ms = 0.0

        self.tree_ver = 0
        self._dirty = True
        self._last_sig = ""
        self._cmds: "queue.Queue[str]" = queue.Queue()
        self._quitting = False
        # PATCH_ALL 防活锁计数：连续挪到队尾超过该次数就直接生成补丁
        self._patch_defer = 0
        # 可见薄元素（宽/高 <=3px）缓存，随 dump 刷新；拾取热路径不再每次全树遍历
        self._thin_cache: list = []
        # 已关闭/已销毁的浮层（菜单、提示）的最后一份快照，见 _merge_snapshots()
        self._snapshots: dict = {}
        self._snapshot_order: list = []
        import weakref
        self._style_overrides = weakref.WeakKeyDictionary()
        # 状态样式（悬浮态/滚动条子控件）：key 同样用弱引用，控件销毁自动清理
        self._state_overrides = weakref.WeakKeyDictionary()
        self._orig_stylesheet = weakref.WeakKeyDictionary()
        self._rich_overrides = weakref.WeakKeyDictionary()
        # 记录用户在属性面板改了哪些属性（用于 PATCH 回写）
        self._user_changes = weakref.WeakKeyDictionary()
        # 撤销：每个 (控件, 属性) 的"改动前原值"栈（同属性改多次 = 多步可退）。
        # 值语义：字符串 = 用 SET 改回去；None = 原本无覆盖，移除覆盖即回到原状。
        self._undo_history = weakref.WeakKeyDictionary()
        # 第一次改字体前存下的原字体（撤销时按属性还原字号/粗体/斜体/下划线/删除线）
        self._orig_font = weakref.WeakKeyDictionary()

    def _notify(self, kind: str, detail: str = "") -> None:
        """发带会话标识的控制通知，避免目标程序 stdout 偶然撞协议。"""
        tail = f" {detail}" if detail else ""
        print(f"QSCOPE={kind} session={self.sid}{tail}", flush=True)

    # ---------------- 启动 ----------------
    def start(self) -> None:
        from PyQt6.QtCore import QObject, QTimer, Qt, QEvent

        rt = self
        Qt_mod = Qt
        QEvent_mod = QEvent

        class Filter(QObject):
            def eventFilter(self, obj, event):
                try:
                    t = event.type()
                    # 结构/可见性变化 -> 防抖重抓。窗口激活/失活不改变树数据
                    # （序列化结果中没有激活态字段），不再触发全量 dump。
                    if t in (QEvent_mod.Type.Show, QEvent_mod.Type.Hide,
                             QEvent_mod.Type.Close):
                        if not rt._quitting:
                            rt._dirty = True
                        return False

                    if not rt.pick_mode:
                        return False

                    if t == QEvent_mod.Type.MouseMove:
                        # 节流：鼠标移动事件每秒几十次，避免全树命中遍历打满主线程
                        now = time.time()
                        if now - rt._last_pick_ms < 0.045:
                            return False
                        rt._last_pick_ms = now
                        gp = event.globalPosition().toPoint()
                        w = rt.pick(gp)
                        if w is not rt.hover_widget:
                            rt.hover_widget = w
                            rt.highlight(w, "#3B82F6", select=False)
                        return False
                    if t == QEvent_mod.Type.MouseButtonPress:
                        if event.button() == Qt_mod.MouseButton.LeftButton:
                            gp = event.globalPosition().toPoint()
                            w = rt.pick(gp)
                            rt.hover_widget = None
                            rt.selected_widget = w
                            rt.highlight(w, "#FF3296", select=True)
                            rt.emit_click(w)
                            return True  # 吃掉点击，审查模式不触发业务
                except Exception as e:
                    rt.log(f"filter error: {e!r}")
                return False

        self._filter = Filter()
        self.app.installEventFilter(self._filter)

        # 1000ms 防抖 dump；2s 窗口签名对账
        self._dump_timer = QTimer()
        self._dump_timer.setInterval(1000)
        self._dump_timer.timeout.connect(self._tick)
        self._dump_timer.start()

        self._reconcile_timer = QTimer()
        self._reconcile_timer.setInterval(2000)
        self._reconcile_timer.timeout.connect(self._reconcile)
        self._reconcile_timer.start()

        # 100ms 处理一次 stdin 命令（Qt 操作必须在主线程）
        self._cmd_timer = QTimer()
        self._cmd_timer.setInterval(100)
        self._cmd_timer.timeout.connect(self.poll_commands)
        self._cmd_timer.start()

        QTimer.singleShot(600, lambda: self.dump("initial"))

        # stdin 命令线程
        threading.Thread(target=self._stdin_loop, daemon=True).start()

        def _on_quit():
            # 只做探针自身的收尾，绝不 os._exit：探针的 aboutToQuit 处理器
            # 连接得最早，若在这里强杀进程，目标程序自己的清理逻辑
            # （closeEvent / aboutToQuit 保存、atexit）会全部被跳过。
            # 守护线程（stdin 读取）由解释器关闭流程硬停，不会阻塞退出。
            self._quitting = True
            for t_name in ("_dump_timer", "_reconcile_timer", "_cmd_timer"):
                t = getattr(self, t_name, None)
                if t is not None:
                    try:
                        t.stop()
                    except Exception:
                        pass

        self.app.aboutToQuit.connect(_on_quit)

        # 解释器关闭的最后一步硬退出：atexit 按 LIFO 执行，本回调注册最早、
        # 一定最后运行——此时目标程序的 aboutToQuit / 用户 atexit / 非守护线程
        # join 都已完成。跳过 Py_Finalize 的析构阶段：阻塞在原生 IO 上的 stdin
        # 守护线程与 sip 包装对象在该阶段析构会触发访问冲突（0xC0000005）。
        # 退出码语义保持：main() 未捕获异常崩溃时按非零退出（经 excepthook 标记），
        # 避免宿主把崩溃误判为正常退出。
        state = {"crashed": False}
        try:
            orig_hook = sys.excepthook

            def _crash_mark(t, v, tb):
                state["crashed"] = True
                orig_hook(t, v, tb)

            sys.excepthook = _crash_mark  # type: ignore[assignment]
        except Exception:
            pass

        def _final_exit():
            # 清理本会话自己的临时文件，避免 %TEMP% 逐渐堆积。
            # 只删自己 session 的文件：别的实例（含并行跑的另一个工程）的文件不能碰，
            # 会话名里带的随机串就是用来隔离的。
            # 用 self.sid 而不是环境变量：没设 QSCOPE_SESSION 时探针会退回
            # pid<进程号> 作为会话名，拿环境变量判断会漏掉这一类，文件就留下了。
            try:
                sid = self.sid
                if sid:
                    tmp = tempfile.gettempdir()
                    for name in (f"QSCOPE_claim_{sid}",
                                 f"QSCOPE_tree_{sid}.json", f"QSCOPE_tree_{sid}.json.tmp",
                                 f"QSCOPE_click_{sid}.json", f"QSCOPE_click_{sid}.json.tmp",
                                 f"QSCOPE_patch_{sid}.json", f"QSCOPE_patch_{sid}.json.tmp",
                                 f"QSCOPE_preview_{sid}.png", f"QSCOPE_preview_{sid}.png.tmp"):
                        p = os.path.join(tmp, name)
                        try:
                            if os.path.exists(p):
                                os.remove(p)
                        except OSError:
                            pass   # 单个删不掉不影响其余
            except Exception:
                pass
            os._exit(1 if state["crashed"] else 0)

        atexit.register(_final_exit)

        print(f"QSCOPE=ready pid={os.getpid()} session={self.sid}", flush=True)

    # ---------------- 定时任务 ----------------
    def _tick(self) -> None:
        if self._dirty:
            self._dirty = False
            self.dump("event")

    def _reconcile(self) -> None:
        """定时对账：顶层窗口数量/可见性/子控件数变化就重抓，兜底事件遗漏。"""
        try:
            from PyQt6.QtWidgets import QApplication, QWidget

            app = QApplication.instance()
            if app is None:
                return
            parts = []
            for t in app.topLevelWidgets():
                if getattr(t, "_QSCOPE_overlay", False):
                    continue
                try:
                    parts.append(f"{id(t):x}:{int(t.isVisible())}:{len(t.findChildren(QWidget))}:{t.windowTitle()}")
                except RuntimeError:
                    continue
            sig = "|".join(parts)
            if sig != self._last_sig:
                self._last_sig = sig
                self._dirty = True
            if self._overlay is not None and not self._overlay.alive():
                self._overlay = None
        except Exception as e:
            self.log(f"reconcile error: {e!r}")

    # ---------------- 树输出 ----------------
    def _overlay_ids(self) -> set[int]:
        ids = set()
        if self._overlay is not None:
            try:
                ids.add(self._overlay.window_id())
            except RuntimeError:
                pass
        return ids

    # 浮层快照：只留这两类（菜单/提示）
    SNAPSHOT_KINDS = ("menu", "tooltip")
    SNAPSHOT_KEEP = 3

    def _merge_snapshots(self, live: list) -> list:
        """把「已经关掉 / 对象已销毁」的浮层，用最后一次抓到的快照补回树里。

        为什么需要：工具提示和右键菜单往往弹一下就关。关闭（或被 GC 销毁）之后，
        它们从 topLevelWidgets() 里消失，树里也就没了——用户想回头核对
        「刚才那个菜单项到底叫什么 / 为什么是灰的」时无从下手。
        这里在每次 dump 时缓存菜单/提示类窗口的最后一份快照，消失后仍列出来，
        节点带 snapshot=True，宿主显示为「快照」，也不对它发 SELECT/SET。

        分寸（为什么不是无脑缓存所有窗口）：
        · 只缓存 menu / tooltip。对话框关掉就消失是预期行为（用户能重新打开），
          缓存它只会在树里堆一堆历史窗口，反而更难用。
        · 最多 SNAPSHOT_KEEP 份（3），新的挤掉最旧的；同一 id 还活着就始终用实时节点。
        · 快照里 visible 恒为 True：否则宿主的「不显示隐藏元素」默认开关会把它过滤掉。
        """
        live_ids = {str(n.get("id")) for n in live}

        # 1) 实时节点刷新缓存（浮层类才进缓存）
        for n in live:
            if n.get("windowKind") in self.SNAPSHOT_KINDS:
                nid = str(n.get("id"))
                if nid in self._snapshots and nid in self._snapshot_order:
                    self._snapshot_order.remove(nid)
                self._snapshots[nid] = n
                self._snapshot_order.append(nid)

        # 2) 已经不在缓存类型里的 id（例如某窗口从 menu 变成 dialog）清掉
        for nid in list(self._snapshots):
            if nid in live_ids and nid not in self._snapshot_order:
                self._snapshots.pop(nid, None)

        while len(self._snapshot_order) > self.SNAPSHOT_KEEP:
            old = self._snapshot_order.pop(0)
            self._snapshots.pop(old, None)

        # 3) 补回已经消失的快照（深拷贝：绝不能把标记写进缓存本体）
        out = list(live)
        for nid in reversed(self._snapshot_order):
            if nid in live_ids:
                continue
            try:
                snap = json.loads(json.dumps(self._snapshots[nid], ensure_ascii=False))
            except Exception:
                continue
            snap["snapshot"] = True
            snap["snapshotNote"] = "已关闭 · 这是关闭前的最后一份快照"
            snap["visible"] = True
            snap["hidden"] = False
            out.append(snap)
        return out

    def dump(self, reason: str = "") -> None:
        try:
            thin: list = []
            data = build_windows(self.records, self.pixmap_paths_direct, self.pixmap_paths_from_icon,
                                 self.widget_pixmap_paths, self.icon_paths, self.widget_icon_paths,
                                 exclude_ids=self._overlay_ids(), thin_sink=thin)
            # 已经关闭/销毁的浮层用快照补回（菜单、提示），否则用户看不到它们的最后状态
            windows = self._merge_snapshots(data["windows"])
            # 薄元素缓存跟着这一次遍历一起收好（不再单独跑一遍 findChildren 全树扫描）
            self._thin_cache = thin
            self.tree_ver += 1
            payload = {
                "agent": "QScope",
                "version": self.tree_ver,
                "reason": reason,
                "capturedAt": time.strftime("%Y-%m-%d %H:%M:%S"),
                "pid": os.getpid(),
                "workdir": os.getcwd(),
                "windows": windows,
                "count": data["count"],
            }
            _atomic_write(self.tree_file, json.dumps(payload, ensure_ascii=False))
            # changed=N：还没回写到源码的控件数。宿主用它决定「切工程/回首页」时
            # 要不要拦一下（提醒改动只在目标进程内存里，停进程就没了）。
            self._notify("tree",
                         f"ver={self.tree_ver} windows={len(windows)} "
                         f"count={data['count']} changed={len(self._user_changes)}")
            # 全量重抓已包含最新状态，清掉脏标记避免 _tick 在 1 秒后再重复 dump 一次
            self._dirty = False
        except Exception as e:
            self.log(f"dump error: {e!r}")

    # ---------------- 拾取 ----------------
    def pick(self, global_pos):
        """快速路径：先 Qt 原生命中；只在命中很薄/落空时才做邻域吸附。"""
        from PyQt6.QtWidgets import QApplication

        w = QApplication.widgetAt(global_pos)
        if w is not None and not getattr(w, "_QSCOPE_overlay", False):
            if w.width() <= 3 or w.height() <= 3:
                thin = self._pick_thin(global_pos)
                if thin is not None:
                    return thin
            return w
        return self._pick_thin(global_pos)

    def handle_pick_at(self, payload: str) -> None:
        """PICKAT:<x>:<y> —— 按屏幕坐标命中控件，回一行 `PICKAT: q<hexid> <类名>`。

        与真实鼠标走同一条 pick()：包括 <=3px 薄元素在 6px 邻域内优先吸附，
        所以它既能给自动化验证"拾取没被改坏"，也是以后 MCP「点这个位置」的底座。
        """
        try:
            xs, ys = payload.split(":", 1)
            from PyQt6.QtCore import QPoint
            w = self.pick(QPoint(int(float(xs)), int(float(ys))))
        except Exception as e:
            self.log(f"PICKAT_FAIL: {e!r}")
            return
        if w is None:
            # 带上缓存规模与 dirty 状态：拾取命不中时，这两项能区分"坐标不对"
            # 与"薄元素缓存没收全"，省得靠猜。
            self.log(f"PICKAT: (无命中) thin={len(self._thin_cache)} dirty={self._dirty}")
            return
        self.selected_widget = w
        self.highlight(w, "#FF3296", select=True)
        self.log(f"PICKAT: q{id(w):x} {type(w).__name__}")

    def _collect_thin(self) -> list:
        """全树扫描可见薄元素（宽或高 <=3px），供拾取邻域吸附。

        现在是**兜底路径**：正常每帧的缓存由 build_windows 在序列化时顺手收
        （thin_sink），只有"结构刚变、dump 还没跟上"时才会走到这里——
        比如菜单刚弹出、鼠标立刻移上去。以前它挂在每次 dump 后面，
        等于每帧白跑一趟 findChildren 全树扫描。
        """
        from PyQt6.QtWidgets import QApplication, QWidget

        thin: list = []
        app = QApplication.instance()
        if app is None:
            return thin
        for top in app.topLevelWidgets():
            if getattr(top, "_QSCOPE_overlay", False):
                continue
            try:
                kids = top.findChildren(QWidget)
            except RuntimeError:
                continue
            for w in kids:
                try:
                    if getattr(w, "_QSCOPE_overlay", False):
                        continue
                    if not w.isVisible() or w.width() <= 0 or w.height() <= 0:
                        continue
                    if w.width() <= 3 or w.height() <= 3:
                        thin.append(w)
                except RuntimeError:
                    continue
        return thin

    def _pick_thin(self, global_pos):
        """薄元素（<=3px，如分隔线/边框）在 6px 邻域内优先命中。"""
        from PyQt6.QtCore import QRect

        # 菜单/弹窗刚出现、dump 尚未跟上时，先刷新一次缓存避免漏拾
        if self._dirty:
            self._thin_cache = self._collect_thin()

        best_thin = None
        best_dist = 7
        for w in self._thin_cache:
            try:
                if not w.isVisible() or w.width() <= 0 or w.height() <= 0:
                    continue
                tl = w.mapToGlobal(w.rect().topLeft())
                r = QRect(tl.x(), tl.y(), w.width(), w.height())
                if not r.adjusted(-6, -6, 6, 6).contains(global_pos):
                    continue
                dx = max(r.left() - global_pos.x(), 0, global_pos.x() - r.right())
                dy = max(r.top() - global_pos.y(), 0, global_pos.y() - r.bottom())
                d = max(dx, dy)
                if d < best_dist:
                    best_dist = d
                    best_thin = w
            except RuntimeError:
                continue
        return best_thin

    def _overlay_for(self, _top=None):
        if self._overlay is None or not self._overlay.alive():
            self._overlay = _Overlay(self)
        return self._overlay

    def highlight(self, w, color: str, select: bool) -> None:
        if w is None:
            return
        try:
            self._overlay_for().show_on(w, color)
        except RuntimeError:
            pass

    def clear_highlights(self) -> None:
        if self._overlay is not None:
            try:
                self._overlay.hide()
            except RuntimeError:
                pass
        self.hover_widget = None
        self.selected_widget = None

    def _render_preview(self, w) -> None:
        """把选中控件渲染成 PNG，供宿主属性栏预览。只渲染控件本身，不包含父窗口。"""
        try:
            if w is None:
                return
            pm = w.grab()
            if pm.isNull() or pm.width() < 1 or pm.height() < 1:
                return
            # 限制最大尺寸，避免超大控件生成巨大 PNG
            max_dim = 800
            if pm.width() > max_dim or pm.height() > max_dim:
                from PyQt6.QtCore import Qt
                pm = pm.scaled(max_dim, max_dim, Qt.AspectRatioMode.KeepAspectRatio,
                               Qt.TransformationMode.SmoothTransformation)
            tmp = self.preview_file + ".tmp"
            if not pm.save(tmp, "PNG"):
                return
            os.replace(tmp, self.preview_file)
            self._notify("preview", self.preview_file)
        except Exception as e:
            self.log(f"preview render error: {e!r}")

    def handle_screenshot(self, payload: str) -> None:
        """SHOT:<hexid>:<out_path> —— 按控件 id 渲染一张 PNG（MCP screenshot 用）。

        为什么不用屏幕截图（GDI CopyFromScreen）：
        1. Qt 报的坐标是**设备无关像素**，GDI 吃物理像素，125%/150% 缩放下会截到
           偏移且裁切的区域；
        2. 目标窗口被别的窗口挡住或最小化时，屏幕截图拿到的是别人的画面，
           而 grab() 走控件自己的渲染路径，不存在这个问题。

        写 <out_path>，成功/失败都发一条 SHOT_OK / SHOT_FAIL 日志——宿主靠它
        判定结果，不猜。
        """
        try:
            hexid, out_path = payload.split(":", 1)
            hexid = hexid.strip()
            w = self.find_widget(hexid)
            if w is None:
                self.log(f"SHOT_FAIL: 控件不存在（可能已销毁）：{hexid}")
                return
            pm = w.grab()
            if pm.isNull() or pm.width() < 1 or pm.height() < 1:
                self.log("SHOT_FAIL: 控件当前没有可渲染区域（尺寸为 0 或未布局）")
                return
            # 超大控件限一下尺寸：base64 要塞进 MCP 响应，原图会炸客户端上下文
            max_dim = 2000
            if pm.width() > max_dim or pm.height() > max_dim:
                from PyQt6.QtCore import Qt
                pm = pm.scaled(max_dim, max_dim, Qt.AspectRatioMode.KeepAspectRatio,
                               Qt.TransformationMode.SmoothTransformation)
            parent = os.path.dirname(out_path)
            if parent:
                os.makedirs(parent, exist_ok=True)
            tmp = out_path + ".tmp"
            if not pm.save(tmp, "PNG"):
                self.log(f"SHOT_FAIL: PNG 写入失败：{out_path}")
                return
            os.replace(tmp, out_path)
            self.log(f"SHOT_OK: {pm.width()}x{pm.height()} -> {out_path}")
        except Exception as e:
            self.log(f"SHOT_FAIL: {e!r}")

    def handle_thumbnail(self, out_path: str) -> None:
        """抓一张主窗口截图当工程缩略图（工程库首页卡片用）。

        与 _render_preview 的区别：那个只渲染被选中的控件本身，这里要整个窗口。
        取「面积最大的可见顶层窗口」，避免抓到菜单/下拉弹层这类小窗口。
        结果写到调用方指定的路径（宿主决定放哪），并写进日志供宿主确认。
        """
        try:
            from PyQt6.QtCore import Qt
            from PyQt6.QtWidgets import QApplication

            # 排除浮层类窗口。用 getattr 逐个取而不是直接写死：Qt6 里
            # Qt.WindowType.Menu 已经不存在（Qt5 有），写死会抛 AttributeError
            # 让整条 THUMB 命令静默失败；取不到的常量直接跳过即可。
            skip_names = ("Popup", "ToolTip", "Menu", "Tool", "SplashScreen", "Desktop")
            skip_types = set()
            for nm in skip_names:
                v = getattr(Qt.WindowType, nm, None)
                if v is not None:
                    skip_types.add(v)
            best = None
            best_area = 0
            for w in QApplication.topLevelWidgets():
                try:
                    if not w.isVisible():
                        continue
                    if w.windowType() in skip_types:
                        continue
                    area = int(w.width()) * int(w.height())
                    if area > best_area:
                        best, best_area = w, area
                except Exception:
                    continue
            if best is None or best_area <= 0:
                self.log("thumb: no visible top-level window")
                return
            pm = best.grab()
            if pm.isNull() or pm.width() < 1 or pm.height() < 1:
                self.log("thumb: grab failed")
                return
            max_dim = 640
            if pm.width() > max_dim or pm.height() > max_dim:
                pm = pm.scaled(max_dim, max_dim, Qt.AspectRatioMode.KeepAspectRatio,
                               Qt.TransformationMode.SmoothTransformation)
            tmp = out_path + ".tmp"
            if not pm.save(tmp, "PNG"):
                self.log("thumb: save failed")
                return
            os.replace(tmp, out_path)
            self.log(f"thumb saved: {out_path} ({pm.width()}x{pm.height()})")
        except Exception as e:
            self.log(f"thumb error: {e!r}")

    def emit_click(self, w) -> None:
        try:
            info = serialize(w, self.records, self.pixmap_paths_direct, self.pixmap_paths_from_icon, self.widget_pixmap_paths, self.icon_paths, self.widget_icon_paths)
            _atomic_write(self.click_file, json.dumps(info, ensure_ascii=False))
            self._notify("click", f"id={info['id']}")
            self._render_preview(w)
        except Exception as e:
            self.log(f"emit click error: {e!r}")

    def find_widget(self, hexid: str):
        """按 hex id 找活的控件（含顶层窗口自身），找不到返回 None。"""
        from PyQt6.QtWidgets import QApplication, QWidget

        try:
            target = int(hexid, 16)
        except ValueError:
            return None
        app = QApplication.instance()
        for top in app.topLevelWidgets():
            if getattr(top, "_QSCOPE_overlay", False):
                continue
            if id(top) == target:
                return top
            try:
                for cand in top.findChildren(QWidget):
                    if id(cand) == target:
                        return cand
            except RuntimeError:
                continue
        return None

    def select_by_id(self, hexid: str) -> bool:
        w = self.find_widget(hexid)
        if w is None:
            return False
        try:
            self.selected_widget = w
            self.highlight(w, "#FF3296", select=True)
            # 不调 emit_click：树 -> 画面方向不需要再回传 click，否则形成反馈循环
            self._render_preview(w)
            w.window().raise_()
            w.window().activateWindow()
        except RuntimeError:
            return False
        return True

    # ---------------- 源码回写 ----------------
    def _clear_committed_changes(self, patch: dict) -> None:
        for widget, committed in patch.get("_change_refs", []):
            changes = self._user_changes.get(widget)
            if not changes:
                continue
            for prop in committed:
                changes.pop(prop, None)
                # 已写进源码 = 新的基线：这些属性的撤销历史一并作废，
                # 否则 Ctrl+Z 会把控件改回旧值、而源码里已是新值，两边对不上。
                hist = self._undo_history.get(widget)
                if hist:
                    hist.pop(prop, None)
                    if not hist:
                        self._undo_history.pop(widget, None)
            if not changes:
                self._user_changes.pop(widget, None)

    @staticmethod
    def _ptr(obj):
        try:
            return sip.unwrapinstance(obj)
        except Exception:
            return id(obj)

    def _build_current(self, w) -> dict:
        """汇总控件当前值 + 用户改动 + 父布局源码位置，供 build_patch 使用。"""
        from .serializer import widget_text, _is_in_layout, _find_parent_layout, _looks_rich

        g = w.geometry()
        cur: dict = {
            "text": widget_text(w),
            "x": g.x(), "y": g.y(), "w": g.width(), "h": g.height(),
            "inLayout": bool(_is_in_layout(w)),
        }
        # 富文本控件：把运行时改字后的完整 HTML 传给回写器，
        # 避免回写时把多行 HTML 替换成纯文本导致字号/粗体丢失。
        if hasattr(w, "text"):
            try:
                rt = w.text() or ""
                if isinstance(rt, str) and _looks_rich(rt):
                    cur["richText"] = rt
            except Exception:
                pass
        uc = self._user_changes.get(w)
        if uc:
            cur["userChanges"] = dict(uc)
        # 原图片路径（绝对路径）：用于保存时把新图片复制覆盖到原位置，文件名不变
        try:
            pm = w.pixmap()
            if pm is not None and not pm.isNull():
                orig_path = (self.widget_pixmap_paths.get(self._ptr(w))
                             or self.widget_pixmap_paths.get(id(w))
                             or self.pixmap_paths.get(self._ptr(pm))
                             or self.pixmap_paths.get(id(pm)))
                if orig_path:
                    # 相对路径转绝对路径（相对于工程工作目录）
                    if not os.path.isabs(orig_path) and self.workdirs:
                        orig_path = os.path.abspath(os.path.join(self.workdirs[0], orig_path))
                    cur["originalPixmapPath"] = orig_path
        except Exception:
            pass
        try:
            icon_path = (self.widget_icon_paths.get(self._ptr(w))
                         or self.widget_icon_paths.get(id(w)))
            if icon_path:
                if not os.path.isabs(icon_path) and self.workdirs:
                    icon_path = os.path.abspath(os.path.join(self.workdirs[0], icon_path))
                cur["originalIconPath"] = icon_path
        except Exception:
            pass
        # 父布局当前完整边距/间距（回写用；布局变量由源码里的 addWidget 反推）
        play, _idx = _find_parent_layout(w)
        if play is not None:
            try:
                pm = play.contentsMargins()
                cur["layoutMargin"] = [pm.left(), pm.top(), pm.right(), pm.bottom()]
                cur["layoutSpacing"] = play.spacing()
            except Exception:
                pass
            # 布局类型：回写 stretch 时必须据此判断 addWidget 是否接受该参数
            # （QGridLayout / QStackedLayout 不接受 stretch，硬加会生成 TypeError 源码）
            try:
                cur["parentLayoutType"] = type(play).__name__
            except Exception:
                pass
        return cur

    def handle_patch(self, hexid: str) -> None:
        """计算把当前属性写回源码的补丁，写补丁 JSON 并通知宿主预览。"""
        from . import source_patch

        w = self.find_widget(hexid)
        if w is None:
            self.log(f"PATCH widget not found: {hexid}")
            return
        src = self.records.get(w)
        if not src or not src[0]:
            self.log("PATCH: 该控件无源码创建位置")
            payload = {"id": f"q{hexid}", "file": "", "widget": "",
                       "edits": [], "skipped": ["该控件无源码创建位置（Qt 内部创建）"]}
            _atomic_write(self.patch_file, json.dumps(payload, ensure_ascii=False))
            self._notify("patch", f"id=q{hexid}")
            return
        try:
            current = self._build_current(w)
            patch = source_patch.build_patch(w, src[0], src[1], current)
            patch["_change_refs"] = [(w, patch.get("_committed_changes", []))]
            self._pending_patch = patch
            # 内部字段不写给宿主
            payload = {k: v for k, v in patch.items() if not k.startswith("_")}
            _atomic_write(self.patch_file, json.dumps(payload, ensure_ascii=False))
            self.log(f"patch proposed: {len(patch['edits'])} edits")
            self._notify("patch", f"id=q{hexid}")
        except Exception as e:
            self.log(f"PATCH error: {e!r}")

    def handle_patch_all(self) -> None:
        """收集所有改过的控件，生成合并补丁。"""
        from . import source_patch

        all_files: dict[str, dict] = {}
        all_skipped: list[str] = []
        all_file_copies: list[dict] = []
        all_copy_conflicts: list[str] = []
        all_change_refs: list[tuple[object, list[str]]] = []
        total_edits = 0

        for w in list(self._user_changes.keys()):
            try:
                src = self.records.get(w)
                if not src or not src[0]:
                    continue
                current = self._build_current(w)
                patch = source_patch.build_patch(w, src[0], src[1], current)
                all_change_refs.append((w, patch.get("_committed_changes", [])))
                all_copy_conflicts.extend(patch.get("conflicts", []))
                if patch["edits"] or patch.get("file_copies"):
                    fp = os.path.abspath(src[0])
                    if fp not in all_files:
                        all_files[fp] = {"file": fp, "edits": [], "lines": patch["_lines"],
                                         "encoding": patch.get("_encoding")}
                    all_files[fp]["edits"].extend(patch["edits"])
                    total_edits += len(patch["edits"])
                all_file_copies.extend(patch.get("file_copies", []))
                all_skipped.extend(patch["skipped"])
            except Exception as e:
                self.log(f"PATCH_ALL widget error: {e!r}")

        copy_targets: dict[str, str] = {}
        unique_copies: list[dict] = []
        for copy in all_file_copies:
            target = os.path.normcase(os.path.realpath(os.path.abspath(copy["to"])))
            source = os.path.normcase(os.path.realpath(os.path.abspath(copy["from"])))
            previous = copy_targets.setdefault(target, source)
            if previous != source:
                all_copy_conflicts.append(f"图片目标冲突：多个新图片都要写入 {copy['to']}")
            elif not any(os.path.normcase(os.path.realpath(os.path.abspath(old["to"]))) == target
                         for old in unique_copies):
                unique_copies.append(copy)
        all_file_copies = unique_copies

        if total_edits == 0 and not all_skipped and not all_copy_conflicts:
            all_skipped.append("没有检测到任何改动")

        payload = {
            "id": "all",
            "file": "",
            "widget": "",
            "edits": [],
            "skipped": all_skipped,
            "file_copies": all_file_copies,
            "multiFiles": list(all_files.values()),
            "_change_refs": all_change_refs,
        }
        # 同一文件同一行的多个控件编辑无法安全叠加，显式标记冲突，禁止半写入。
        conflicts = list(all_copy_conflicts)
        for fp, file_patch in all_files.items():
            unique = []
            seen = set()
            for edit in file_patch["edits"]:
                signature = (edit.get("line"), edit.get("endLine", edit.get("line")),
                             edit.get("old", ""), edit.get("new", ""),
                             bool(edit.get("insertBefore")), bool(edit.get("insertAfter")))
                if signature in seen:
                    continue
                seen.add(signature)
                start = int(edit.get("line", 0))
                end = int(edit.get("endLine", start))
                for old in unique:
                    old_start = int(old.get("line", 0))
                    old_end = int(old.get("endLine", old_start))
                    if not (edit.get("insertBefore") or edit.get("insertAfter") or
                            old.get("insertBefore") or old.get("insertAfter")) and not (end < old_start or start > old_end):
                        conflicts.append(f"{fp}: 第 {start} 行与第 {old_start} 行补丁重叠")
                unique.append(edit)
            file_patch["edits"] = unique
        if conflicts:
            all_skipped.extend(conflicts)
            payload["conflicts"] = conflicts
        total_edits = sum(len(fp["edits"]) for fp in all_files.values())
        self._pending_patch = payload
        # 发给宿主的 JSON 裁剪掉内部字段（lines 是整文件行数组、encoding 仅供写回），
        # 否则大文件场景补丁文件会携带数倍体积的无用内容。
        wire = {k: v for k, v in payload.items() if not k.startswith("_")}
        wire["multiFiles"] = [{"file": fp["file"], "edits": fp["edits"]}
                              for fp in all_files.values()]
        _atomic_write(self.patch_file, json.dumps(wire, ensure_ascii=False))
        self.log(f"PATCH_ALL: {total_edits} edits across {len(all_files)} files")
        self._notify("patch", "id=all")

    def handle_apply_patch(self) -> None:
        """APPLY 的兜底壳：任何异常都必须落成 APPLY_FAIL。

        宿主的「保存修改」按钮等的是 APPLY_ 前缀（APPLY_OK / APPLY_FAIL）日志，
        5 秒收不到就报"超时"。而真正的原因——源码编码被外部改过、文件被别的
        程序占着、磁盘满、临时文件写不进去——原本会冒泡到 poll_commands 的兜底
        except，变成 `cmd 'APPLY' error: ...`；宿主匹配不上，用户只看到"超时"，
        然后反复重试。所以这里兜住一切异常，转成人能看懂的一句话。
        """
        try:
            self._apply_patch()
        except Exception as e:
            self.log(f"APPLY_FAIL: 写入失败（源码未改或已回滚）：{e!r}")

    def _apply_patch(self) -> None:
        if self._pending_patch is None:
            self.log("APPLY: 无待应用补丁，请先 PATCH")
            return
        from . import source_patch
        if self._pending_patch.get("conflicts"):
            self.log("APPLY_FAIL: 补丁存在编辑或图片目标冲突，请重新生成或分开保存")
            return

        # 多文件补丁
        mf = self._pending_patch.get("multiFiles")
        if mf:
            copies = self._pending_patch.get("file_copies", [])
            patches = [{"file": fp["file"], "edits": fp["edits"], "_lines": fp.get("lines", []),
                        "_encoding": fp.get("encoding")} for fp in mf]
            for patch in patches:
                ok, msg = source_patch.validate_patch(patch)
                if not ok:
                    self.log("APPLY_FAIL: " + msg)
                    return
            backups = {}
            copy_backups = {}
            try:
                for patch in patches:
                    with open(patch["file"], "rb") as f:
                        backups[patch["file"]] = f.read()
                for fc in copies:
                    src_file, dst_file = fc["from"], fc["to"]
                    if not os.path.isfile(src_file):
                        raise OSError(f"图片不存在：{src_file}")
                    if dst_file not in copy_backups:
                        if os.path.isfile(dst_file):
                            with open(dst_file, "rb") as f:
                                old_data = f.read()
                            copy_backups[dst_file] = (True, old_data)
                        else:
                            copy_backups[dst_file] = (False, b"")
                msgs = []
                for patch in patches:
                    ok, msg = source_patch.apply_patch(patch, perform_copies=False,
                                                       backup_root=self.backup_root or None)
                    if not ok:
                        raise OSError(msg)
                    msgs.append(msg)
                import shutil
                for fc in copies:
                    os.makedirs(os.path.dirname(fc["to"]), exist_ok=True)
                    shutil.copy2(fc["from"], fc["to"])
                self._record_history("patch-all", patches)
                self.log("APPLY_OK: " + "; ".join(msgs) + (f"，已复制 {len(copies)} 张图片" if copies else ""))
                self._clear_committed_changes(self._pending_patch)
                self._pending_patch = None
            except Exception as e:
                for path, data in backups.items():
                    try:
                        with open(path, "wb") as f: f.write(data)
                    except Exception: pass
                for path, (exists, data) in copy_backups.items():
                    try:
                        if exists:
                            with open(path, "wb") as f: f.write(data)
                        elif os.path.exists(path):
                            os.remove(path)
                    except Exception: pass
                self.log("APPLY_FAIL: 多文件写入已回滚：" + str(e))
            return

        ok, msg = source_patch.apply_patch(self._pending_patch,
                                           backup_root=self.backup_root or None)
        if ok:
            self._record_history("single", [self._pending_patch])
        self.log(("APPLY_OK: " if ok else "APPLY_FAIL: ") + msg)
        if ok:
            self._clear_committed_changes(self._pending_patch)
            self._pending_patch = None

    # ---------------- 改动历史（工程库「像 git 一样」的提交记录） ----------------

    def _history_backup_names(self) -> set[str]:
        """历史条目引用过的备份目录名。清理备份时这些一律不能删 ——
        删了对应历史条目的「回退到这次之前」就变成坏按钮。"""
        names: set[str] = set()
        if not self.history_file:
            return names
        try:
            # utf-8-sig：容忍历史文件带 BOM（旧版宿主用 Encoding.UTF8 写入会带）。
            # 若按纯 utf-8 读，首行会残留 U+FEFF，json.loads 失败被跳过，
            # 那条历史引用的备份就会被误当成「没人引用」清掉。
            with open(self.history_file, encoding="utf-8-sig") as f:
                for line in f:
                    line = line.strip()
                    if not line:
                        continue
                    try:
                        entry = json.loads(line)
                    except json.JSONDecodeError:
                        continue   # 单行损坏不影响其余条目
                    for fl in entry.get("files", []):
                        d = fl.get("backupDir")
                        if d:
                            names.add(os.path.basename(d))
        except OSError:
            pass
        return names

    def _trim_history(self) -> None:
        """只保留最近 history_keep 条，避免无限增长。"""
        try:
            with open(self.history_file, encoding="utf-8-sig") as f:
                lines = [ln for ln in f if ln.strip()]
            if len(lines) <= self.history_keep:
                return
            tmp = self.history_file + ".tmp"
            with open(tmp, "w", encoding="utf-8") as f:
                f.writelines(lines[-self.history_keep:])
            os.replace(tmp, self.history_file)
        except Exception:
            pass

    def _record_history(self, source: str, patches: list[dict]) -> None:
        """把这次落盘记成一条历史（时间 / 改了哪些文件哪些行 / 备份在哪）。

        注意执行顺序：**先写历史，再清理备份**。反过来会先把这次刚要引用的
        备份当成"没人引用"删掉。
        """
        if not self.history_file:
            return
        from datetime import datetime
        from . import source_patch

        def clip(s: str, n: int = 300) -> str:
            s = s or ""
            return s if len(s) <= n else s[:n] + "…"

        files = []
        for p in patches:
            edits = [{
                "line": e.get("line"),
                "endLine": e.get("endLine", e.get("line")),
                "note": e.get("note") or "",
                "old": clip(e.get("old") or ""),
                "new": clip(e.get("new") or ""),
                "insertBefore": bool(e.get("insertBefore")),
                "insertAfter": bool(e.get("insertAfter")),
            } for e in (p.get("edits") or [])]
            bd = p.get("_backup_dir")
            files.append({
                "path": p.get("file"),
                "edits": edits,
                "backupDir": os.path.basename(bd) if bd else None,
            })

        entry = {
            "time": datetime.now().isoformat(timespec="seconds"),
            "source": source,
            "files": files,
            "totalEdits": sum(len(f["edits"]) for f in files),
            "skipped": (self._pending_patch or {}).get("skipped") or [],
        }
        try:
            os.makedirs(os.path.dirname(self.history_file), exist_ok=True)
            with open(self.history_file, "a", encoding="utf-8") as f:
                f.write(json.dumps(entry, ensure_ascii=False) + "\n")
            self._trim_history()
        except Exception as e:
            self.log(f"history write error: {e!r}")
            return

        # 清理只删「没有任何历史引用」的旧备份，被引用的必须留着给回退用
        if self.backup_root:
            removed = source_patch.prune_backups(
                self.backup_root, self.history_keep, self._history_backup_names())
            if removed:
                self.log(f"已清理 {removed} 份未被历史引用的旧备份")

    # ---------------- 实时改属性 ----------------
    def handle_set(self, payload: str) -> None:
        """格式 SET:<hexid>:<prop>:<value>，value 内可含冒号。"""
        parts = payload.split(":", 2)
        if len(parts) != 3:
            self.log(f"bad SET: {payload!r}")
            return
        hexid, prop, value = parts[0], parts[1], parts[2]
        w = self.find_widget(hexid)
        if w is None:
            self.log(f"SET widget not found: {hexid}")
            return
        try:
            self._push_undo(w, prop)   # 改动前记原值：Ctrl+Z 靠它回退
            self.apply_set(w, prop, value)
            self._user_changes.setdefault(w, {})[prop] = value
            if w is self.selected_widget:
                self.highlight(w, "#FF3296", select=True)
            # SET 后立即刷新快照（dump 已把最新整树发给宿主，无需再单独回传 click）。
            self.dump("set")
        except Exception as e:
            self.log(f"SET {prop} error: {e!r}")

    def handle_set_many(self, payload: str) -> None:
        """格式 SETMANY:<hexid>:<json [[prop, value], ...]>。

        用途是「粘贴样式」：一次套十几项属性。逐个 SET 会触发同样多次全树 dump
        （200 控件约 0.13s/次，粘一次就卡一秒多），这里合并成一次。
        每一项仍然单独记 undo 和 user_changes，所以 Ctrl+Z 与源码回写的行为
        跟逐条改完全一致 —— 批量只是省掉中间那些 dump。
        """
        try:
            hexid, raw = payload.split(":", 1)
        except ValueError:
            self.log(f"bad SETMANY: {payload!r}")
            return
        w = self.find_widget(hexid)
        if w is None:
            self.log(f"SETMANY widget not found: {hexid}")
            return
        try:
            pairs = json.loads(raw)
        except Exception as e:
            self.log(f"SETMANY bad json: {e!r}")
            return
        applied = 0
        errors: list[str] = []
        for item in pairs:
            if not isinstance(item, (list, tuple)) or len(item) != 2:
                continue
            prop, value = str(item[0]), str(item[1])
            try:
                self._push_undo(w, prop)
                self.apply_set(w, prop, value)
                self._user_changes.setdefault(w, {})[prop] = value
                applied += 1
            except Exception as e:
                errors.append(f"{prop}: {e!r}")
        if applied and w is self.selected_widget:
            self.highlight(w, "#FF3296", select=True)
        suffix = f"（{len(errors)} 项失败：{'; '.join(errors[:3])}）" if errors else ""
        self.log(f"SETMANY_OK: {applied}/{len(pairs)}{suffix}")
        if applied:
            self.dump("setmany")

    def handle_set_segment(self, payload: str) -> None:
        """格式 SETSEG:<hexid>:<segmentIndex>:<prop>:<value>。"""
        parts = payload.split(":", 3)
        if len(parts) != 4:
            self.log(f"bad SETSEG: {payload!r}")
            return
        hexid, raw_index, prop, value = parts
        try:
            index = int(raw_index)
        except ValueError:
            self.log(f"bad SETSEG index: {raw_index!r}")
            return
        w = self.find_widget(hexid)
        if w is None:
            self.log(f"SETSEG widget not found: {hexid}")
            return
        try:
            from .serializer import _looks_rich, update_rich_segment
            old = w.text() if hasattr(w, "text") else ""
            if isinstance(old, str) and _looks_rich(old):
                w.setText(update_rich_segment(old, index, prop, value))
            else:
                update_custom_text_segment(w, index, prop, value)
            self._user_changes.setdefault(w, {})[f"richSegment:{index}:{prop}"] = value
            if w is self.selected_widget:
                self.highlight(w, "#FF3296", select=True)
            self.dump("setseg")
        except Exception as e:
            self.log(f"SETSEG {prop} error: {e!r}")

    def apply_set(self, w, prop: str, value: str) -> None:
        from PyQt6.QtCore import QRect

        if prop in ("x", "y", "w", "h"):
            g = w.geometry()
            r = QRect(g)
            n = int(float(value))
            if prop == "x":
                r.setX(n)
            elif prop == "y":
                r.setY(n)
            elif prop == "w":
                r.setWidth(max(1, n))
            elif prop == "h":
                r.setHeight(max(1, n))
            w.setGeometry(r)
        elif prop == "text":
            setter = getattr(w, "setText", None)
            if callable(setter):
                # 富文本标签：保留首个 span 的样式重新包一层 HTML，
                # 改字不丢粗体/字号；非富文本直接 setText 纯文本。
                setter(self._rich_text(w, value))
            elif bool(w.isWindow()) and callable(getattr(w, "setWindowTitle", None)):
                w.setWindowTitle(value)
            elif callable(getattr(w, "setPlainText", None)):
                # QPlainTextEdit 没有 setText（只有 setPlainText）。属性面板的「文本」行
                # 对所有控件统一发 text，不接这一层就会出现"能编辑但改不动"：
                # 改完探针抛 ValueError，树里文本不变（OPT-064）。
                w.setPlainText(value)
            elif not set_custom_text(w, value):
                raise ValueError(f"{type(w).__name__} has no editable text property")
        elif prop == "plainText":
            # 清除富文本格式：去掉所有 HTML 标签后设为纯文本，之后颜色/字号设置才能生效
            try:
                from PyQt6.QtGui import QTextDocument
                doc = QTextDocument()
                doc.setHtml(value)
                plain = doc.toPlainText()
            except Exception:
                import re as _re
                plain = _re.sub(r"<[^>]+>", "", value)
            if callable(getattr(w, "setText", None)):
                w.setText(plain)
            elif callable(getattr(w, "setPlainText", None)):
                # 与 text 分支同理：QPlainTextEdit 只有 setPlainText（OPT-064）
                w.setPlainText(plain)
            elif bool(w.isWindow()) and callable(getattr(w, "setWindowTitle", None)):
                w.setWindowTitle(value)
        elif prop == "fontSize":
            size = max(1, int(float(value)))
            self._set_font(w, point_size=size)
            self._style_override(w, "font-size", f"{size}px")
        elif prop == "bold":
            on = value in ("1", "true", "True", "on")
            self._set_font(w, bold=on)
            self._style_override(w, "font-weight", "bold" if on else "normal")
        elif prop == "italic":
            on = value in ("1", "true", "True", "on")
            self._set_font(w, italic=on)
            self._style_override(w, "font-style", "italic" if on else "normal")
        elif prop in ("underline", "strikeout"):
            # underline 和 strikeout 都映射到 text-decoration，需要合并避免互相覆盖
            on = value in ("1", "true", "True", "on")
            uc = self._user_changes.setdefault(w, {})
            uc[prop] = "1" if on else "0"
            ul = uc.get("underline", "0") in ("1", "true", "True", "on")
            st = uc.get("strikeout", "0") in ("1", "true", "True", "on")
            parts = []
            if ul: parts.append("underline")
            if st: parts.append("line-through")
            decoration = " ".join(parts) if parts else "none"
            self._set_font(w, underline=ul, strikeout=st)
            self._style_override(w, "text-decoration", decoration)
        elif prop == "alignment":
            # alignment 是 Qt.AlignmentFlag 的位或值，直接传整数
            setter = getattr(w, "setAlignment", None)
            if callable(setter):
                from PyQt6.QtCore import Qt
                setter(Qt.AlignmentFlag(int(value)))
            else:
                raise ValueError(f"{type(w).__name__} 不支持 setAlignment")
        elif prop in ("svgStroke", "svgStrokeWidth"):
            # SVG 文本控件：修改 text 里的 stroke/stroke-width
            import re
            cur = w.text() or ""
            if not cur.lstrip().startswith("<svg"):
                raise ValueError(f"{type(w).__name__} 不是 SVG 文本控件")
            if prop == "svgStroke":
                cur = re.sub(r'stroke="[^"]*"', f'stroke="{value}"', cur, count=1)
            else:
                cur = re.sub(r'stroke-width="[^"]*"', f'stroke-width="{value}"', cur, count=1)
            w.setText(cur)
        elif prop == "pixmapPath":
            # 改图片路径：加载新图片并 setPixmap
            from PyQt6.QtGui import QPixmap
            pm = QPixmap(value)
            if pm.isNull():
                raise ValueError(f"图片加载失败: {value}")
            w.setPixmap(pm)
            ptr = self._ptr(pm)
            self.pixmap_paths[ptr] = value
            self.pixmap_paths[id(pm)] = value
            self.widget_pixmap_paths[self._ptr(w)] = value
            self.widget_pixmap_paths[id(w)] = value
            self.widget_pixmap_source[self._ptr(w)] = "runtime"
            self.widget_pixmap_source[id(w)] = "runtime"
        elif prop == "iconPath":
            from PyQt6.QtGui import QIcon
            icon = QIcon(value)
            if icon.isNull():
                raise ValueError(f"图标加载失败: {value}")
            setter = getattr(w, "setIcon", None)
            if not callable(setter):
                raise ValueError(f"{type(w).__name__} 不支持 setIcon")
            setter(icon)
            self.widget_icon_paths[self._ptr(w)] = value
            self.widget_icon_paths[id(w)] = value
            self.icon_paths[self._ptr(icon)] = value
            self.icon_paths[id(icon)] = value
        elif prop == "scaledContents":
            # 图片自适应控件大小
            setter = getattr(w, "setScaledContents", None)
            if callable(setter):
                setter(value in ("1", "true", "True", "on"))
            else:
                raise ValueError(f"{type(w).__name__} 不支持 setScaledContents")
        elif prop in ("pixmapWidth", "pixmapHeight"):
            # 图片显示尺寸：缩放当前 pixmap
            pm = getattr(w, "pixmap", lambda: None)()
            if pm is None or pm.isNull():
                raise ValueError(f"{type(w).__name__} 没有图片")
            from PyQt6.QtCore import Qt
            w_new = int(float(value)) if prop == "pixmapWidth" else pm.width()
            h_new = int(float(value)) if prop == "pixmapHeight" else pm.height()
            w_new = max(1, w_new)
            h_new = max(1, h_new)
            # 保存原路径映射（缩放后 setPixmap 会触发 patch，但新 pixmap 查不到路径）
            orig_path = self.widget_pixmap_paths.get(self._ptr(w))
            orig_src = self.widget_pixmap_source.get(self._ptr(w))
            new_pm = pm.scaled(w_new, h_new,
                               Qt.AspectRatioMode.IgnoreAspectRatio,
                               Qt.TransformationMode.SmoothTransformation)
            w.setPixmap(new_pm)
            # 恢复路径映射
            if orig_path:
                self.widget_pixmap_paths[self._ptr(w)] = orig_path
                if orig_src:
                    self.widget_pixmap_source[self._ptr(w)] = orig_src
        elif prop == "windowTitle":
            w.setWindowTitle(value)
        elif prop == "enabled":
            w.setEnabled(value in ("1", "true", "True", "on"))
        elif prop == "toolTip":
            w.setToolTip(value)
        elif prop == "placeholderText":
            setter = getattr(w, "setPlaceholderText", None)
            if callable(setter):
                setter(value)
            else:
                raise ValueError(f"{type(w).__name__} 不支持 setPlaceholderText")
        elif prop == "fontFamily":
            self._set_font(w, family=value)
            self._style_override(w, "font-family", self._qss_font_family(value))
        elif prop == "checked":
            setter = getattr(w, "setChecked", None)
            if callable(setter):
                setter(value in ("1", "true", "True", "on"))
            else:
                raise ValueError(f"{type(w).__name__} 不支持 setChecked")
        elif prop == "value":
            setter = getattr(w, "setValue", None)
            if callable(setter):
                setter(int(float(value)))
            else:
                raise ValueError(f"{type(w).__name__} 不支持 setValue")
        elif prop in ("minimumWidth", "minimumHeight", "maximumWidth", "maximumHeight"):
            setter = getattr(w, f"set{prop[0].upper()}{prop[1:]}", None)
            if callable(setter):
                setter(max(0, int(float(value))))
            else:
                raise ValueError(f"{type(w).__name__} 不支持 set{prop}")
        elif prop in ("hoverBg", "hoverFg"):
            # 悬浮态：QSS 伪状态规则 QPushButton:hover { background: ... }
            key = "background-color" if prop == "hoverBg" else "color"
            st = self._state_overrides.setdefault(w, {}).setdefault("hover", {})
            st[key] = value
            self._apply_overrides(w)
            self._user_changes.setdefault(w, {})["styleSheet"] = w.styleSheet()
        elif prop in ("scrollbarWidth", "scrollbarHandle", "scrollbarGroove"):
            # 滚动条样式：QScrollBar:vertical / ::handle / ::groove 子控件规则
            st = self._state_overrides.setdefault(w, {}).setdefault("scrollbar", {})
            key = {"scrollbarWidth": "width", "scrollbarHandle": "handle-bg",
                   "scrollbarGroove": "groove-bg"}[prop]
            st[key] = value
            self._apply_overrides(w)
            self._user_changes.setdefault(w, {})["styleSheet"] = w.styleSheet()
        elif prop == "radius":
            # 圆角走与颜色/字号同一条 setStyleSheet 注入通道；
            # 回写由 source_patch 按键值处理 _style_overrides（border-radius）
            try:
                px = f"{float(value):g}px"
            except ValueError:
                raise ValueError(f"radius 需要数字，收到 {value!r}")
            self._style_override(w, "border-radius", px)
        elif prop == "styleSheet":
            w.setStyleSheet(value)
            self._orig_stylesheet[w] = value
            self._style_overrides.pop(w, None)
        elif prop == "fg":
            self._style_override(w, "color", value)
        elif prop == "bg":
            self._style_override(w, "background-color", value)
            w.setAutoFillBackground(True)
        elif prop == "visible":
            w.setVisible(value in ("1", "true", "True", "on"))
        elif prop == "windowOpacity":
            # 只对顶层窗口有意义：非窗口 Qt 会静默忽略，但 user_changes 仍会记下，
            # 保存时就会往子控件上写一行无效的 setWindowOpacity —— 必须在这里拒绝。
            if not w.isWindow():
                raise ValueError("windowOpacity 只对顶层窗口生效")
            w.setWindowOpacity(max(0.0, min(1.0, float(value))))
        elif prop in ("marginL", "marginT", "marginR", "marginB", "spacing", "stretch"):
            self._set_layout_prop(w, prop, value)
        else:
            self.log(f"unknown prop: {prop}")

    def _set_layout_prop(self, w, prop: str, value: str) -> None:
        """修改父级布局参数。"""
        from .serializer import _find_parent_layout
        lay, idx = _find_parent_layout(w)
        if lay is None:
            raise ValueError("控件不在布局中")
        if prop == "stretch":
            from PyQt6.QtWidgets import QBoxLayout
            if not isinstance(lay, QBoxLayout):
                # QGridLayout 等没有控件级 setStretch，给出明确错误而不是让异常泛化
                raise ValueError(f"{type(lay).__name__} 不支持控件级拉伸（仅箱式布局），请改行/列拉伸")
            lay.setStretch(idx, max(0, int(float(value))))
            return
        m = lay.contentsMargins()
        margins = [m.left(), m.top(), m.right(), m.bottom()]
        key = {"marginL": 0, "marginT": 1, "marginR": 2, "marginB": 3}.get(prop)
        if key is not None:
            margins[key] = max(0, int(float(value)))
            lay.setContentsMargins(*margins)
        elif prop == "spacing":
            lay.setSpacing(max(0, int(float(value))))

    # ---------------- 撤销（UNSET:<hexid>:<prop>） ----------------

    # QSS 覆盖键 → 属性名：撤销这些属性时移除覆盖即回到原状
    _QSS_KEY_OF_PROP = {
        "fg": "color", "bg": "background-color",
        "fontSize": "font-size", "fontFamily": "font-family",
        "bold": "font-weight", "italic": "font-style",
        "underline": "text-decoration", "strikeout": "text-decoration",
        "radius": "border-radius",
    }
    _FONT_PROPS = ("fontSize", "bold", "italic", "underline", "strikeout")
    # 状态样式（:hover / 滚动条子控件）属性的撤销映射：prop → (状态组, QSS 键)
    _STATE_KEY_OF_PROP = {
        "hoverBg": ("hover", "background-color"),
        "hoverFg": ("hover", "color"),
        "scrollbarWidth": ("scrollbar", "width"),
        "scrollbarHandle": ("scrollbar", "handle-bg"),
        "scrollbarGroove": ("scrollbar", "groove-bg"),
    }

    def _read_prop(self, w, prop: str):
        """读「撤销这一步要还原成什么」。

        返回值语义：
        - None：原本没有我们的覆盖 → 撤销 = 移除覆盖（回到原状）
        - ("css", 覆盖键, 旧声明值)：撤销 = 把该声明写回覆盖
        - ("font", 字体属性值, 覆盖键, 旧声明值)：字体类属性，两者都要还原
        - 字符串：撤销 = 用 SET 把该值写回去（文本 / 几何 / 提示等直接属性）
        - _UNSUPPORTED：读不到可靠原值 → 该属性不支持撤销
        """
        try:
            if prop in ("x", "y", "w", "h"):
                g = w.geometry()
                return str({"x": g.x(), "y": g.y(), "w": g.width(), "h": g.height()}[prop])
            if prop in ("text", "plainText"):
                getter = getattr(w, "text", None)
                if callable(getter):
                    return getter()
                if bool(w.isWindow()) and callable(getattr(w, "windowTitle", None)):
                    return w.windowTitle()
                return _UNSUPPORTED
            if prop in ("fg", "bg"):
                key = self._QSS_KEY_OF_PROP[prop]
                cur = (self._style_overrides.get(w) or {}).get(key)
                return None if cur is None else ("css", key, cur)
            if prop == "pixmapPath":
                ptr = self._ptr(w)
                cur = self.widget_pixmap_paths.get(ptr) or self.widget_pixmap_paths.get(id(w))
                return cur if cur else None
            if prop == "iconPath":
                ptr = self._ptr(w)
                cur = self.widget_icon_paths.get(ptr) or self.widget_icon_paths.get(id(w))
                return cur if cur else None
            if prop == "pixmapWidth":
                pm = getattr(w, "pixmap", lambda: None)()
                return str(pm.width()) if pm is not None and not pm.isNull() else _UNSUPPORTED
            if prop == "pixmapHeight":
                pm = getattr(w, "pixmap", lambda: None)()
                return str(pm.height()) if pm is not None and not pm.isNull() else _UNSUPPORTED
            if prop in ("marginL", "marginT", "marginR", "marginB", "spacing", "stretch"):
                from .serializer import _find_parent_layout
                lay, idx = _find_parent_layout(w)
                if lay is None:
                    return _UNSUPPORTED
                if prop == "stretch":
                    from PyQt6.QtWidgets import QBoxLayout
                    if not isinstance(lay, QBoxLayout):
                        return _UNSUPPORTED
                    return str(lay.stretch(idx))
                if prop == "spacing":
                    return str(lay.spacing())
                m = lay.contentsMargins()
                return str({"marginL": m.left(), "marginT": m.top(),
                            "marginR": m.right(), "marginB": m.bottom()}[prop])
            if prop in self._STATE_KEY_OF_PROP:
                group, key = self._STATE_KEY_OF_PROP[prop]
                cur = ((self._state_overrides.get(w) or {}).get(group) or {}).get(key)
                return None if cur is None else ("state", group, key, cur)
            if prop == "radius":
                cur = (self._style_overrides.get(w) or {}).get("border-radius")
                return None if cur is None else ("css", "border-radius", cur)
            if prop == "fontFamily":
                cur = (self._style_overrides.get(w) or {}).get("font-family")
                if cur is None:
                    return None
                return ("fontfamily", w.font().family(), cur)
            if prop == "fontSize":
                cur = (self._style_overrides.get(w) or {}).get("font-size")
                if cur is None:
                    return None
                return ("font", w.font().pointSize(), "font-size", cur)
            if prop in ("bold", "italic", "underline", "strikeout"):
                key = self._QSS_KEY_OF_PROP[prop]
                cur = (self._style_overrides.get(w) or {}).get(key)
                if cur is None:
                    return None
                f = w.font()
                v = {"bold": f.bold(), "italic": f.italic(),
                     "underline": f.underline(), "strikeout": f.strikeOut()}[prop]
                return ("font", v, key, cur)
            if prop == "alignment":
                getter = getattr(w, "alignment", None)
                return str(int(getter())) if callable(getter) else _UNSUPPORTED
            if prop == "toolTip":
                return w.toolTip()
            if prop == "placeholderText":
                getter = getattr(w, "placeholderText", None)
                return getter() if callable(getter) else _UNSUPPORTED
            if prop == "windowTitle":
                return w.windowTitle()
            if prop == "windowOpacity":
                op = getattr(w, "windowOpacity", None)
                return str(round(float(op()), 3)) if callable(op) else _UNSUPPORTED
            if prop == "enabled":
                return "1" if w.isEnabled() else "0"
            if prop == "visible":
                vis = getattr(w, "isVisible", None)
                return ("1" if vis() else "0") if callable(vis) else _UNSUPPORTED
            if prop == "checked":
                getter = getattr(w, "isChecked", None)
                return ("1" if getter() else "0") if callable(getter) else _UNSUPPORTED
            if prop == "value":
                getter = getattr(w, "value", None)
                return str(getter()) if callable(getter) else _UNSUPPORTED
            if prop == "minimumWidth":
                return str(w.minimumWidth())
            if prop == "minimumHeight":
                return str(w.minimumHeight())
            if prop == "maximumWidth":
                return str(w.maximumWidth())
            if prop == "maximumHeight":
                return str(w.maximumHeight())
            if prop == "scaledContents":
                getter = getattr(w, "hasScaledContents", None)
                return ("1" if getter() else "0") if callable(getter) else _UNSUPPORTED
            if prop == "styleSheet":
                return w.styleSheet() or None
        except Exception:
            return _UNSUPPORTED
        return _UNSUPPORTED

    @staticmethod
    def _set_font_attr(w, prop: str, v) -> None:
        """只改字体的某一个属性（撤销时按属性还原，不整份覆盖）。"""
        try:
            from PyQt6.QtGui import QFont
            f = QFont(w.font())
            if prop == "fontSize":
                f.setPointSize(max(1, int(v)))
            elif prop == "bold":
                f.setBold(bool(v))
            elif prop == "italic":
                f.setItalic(bool(v))
            elif prop == "underline":
                f.setUnderline(bool(v))
            elif prop == "strikeout":
                f.setStrikeOut(bool(v))
            w.setFont(f)
        except Exception:
            pass

    def _apply_history_value(self, w, prop: str, old) -> None:
        """把属性还原成历史里的旧值。"""
        if old is None:
            self._restore_original(w, prop)
        elif isinstance(old, tuple) and old[0] == "css":
            ov = self._style_overrides.setdefault(w, {})
            ov[old[1]] = old[2]
            self._apply_overrides(w)
        elif isinstance(old, tuple) and old[0] == "state":
            st = self._state_overrides.setdefault(w, {}).setdefault(old[1], {})
            st[old[2]] = old[3]
            self._apply_overrides(w)
        elif isinstance(old, tuple) and old[0] == "fontfamily":
            self._set_font(w, family=old[1])
            ov = self._style_overrides.setdefault(w, {})
            ov["font-family"] = old[2]
            self._apply_overrides(w)
        elif isinstance(old, tuple) and old[0] == "font":
            self._set_font_attr(w, prop, old[1])
            ov = self._style_overrides.setdefault(w, {})
            ov[old[2]] = old[3]
            self._apply_overrides(w)
        else:
            self.apply_set(w, prop, old)

    @staticmethod
    def _user_value_of(prop: str, old):
        """历史旧值 → 该属性在 _user_changes 里应记的用户值（None = 不再有改动）。"""
        if old is None:
            return None
        if isinstance(old, tuple):
            if old[0] == "css":
                return old[2]
            if old[0] == "state":
                return old[3]
            if old[0] == "font":
                return str(old[1]) if prop == "fontSize" else ("1" if old[1] else "0")
            if old[0] == "fontfamily":
                return old[2]
        return str(old)

    def _push_undo(self, w, prop: str) -> None:
        """改动前记录原值（同属性多次改 = 多步可退）。"""
        old = self._read_prop(w, prop)
        if old is _UNSUPPORTED:
            return   # 读不到原值：该属性不进撤销历史（UNSET 时如实回报）
        hist = self._undo_history.get(w)
        if hist is None:
            hist = {}
            self._undo_history[w] = hist
        stack = hist.setdefault(prop, [])
        stack.append(old)
        if len(stack) > 50:   # 单属性最多留 50 步，防长时间调参把内存撑起来
            del stack[0]

    def _restore_original(self, w, prop: str) -> None:
        """把属性恢复到"我们从未覆盖过"的状态：移除 QSS 覆盖 + 还原字体属性。"""
        if prop in ("pixmapPath", "iconPath"):
            # 恢复到“从未设置过”：清掉图片/图标（空 pixmap / 空 icon）
            try:
                if prop == "pixmapPath":
                    from PyQt6.QtGui import QPixmap
                    w.setPixmap(QPixmap())
                else:
                    from PyQt6.QtGui import QIcon
                    w.setIcon(QIcon())
            except Exception:
                pass
            return
        state_key = self._STATE_KEY_OF_PROP.get(prop)
        if state_key is not None:
            group, key = state_key
            st = (self._state_overrides.get(w) or {}).get(group) or {}
            st.pop(key, None)
            self._apply_overrides(w)
            return
        key = self._QSS_KEY_OF_PROP.get(prop)
        if key:
            ov = self._style_overrides.get(w)
            if ov is not None:
                ov.pop(key, None)
                if not ov:
                    self._style_overrides.pop(w, None)
            if prop in ("underline", "strikeout"):
                uc = self._user_changes.get(w)
                if uc:
                    uc.pop(prop, None)
        if prop in self._FONT_PROPS:
            orig = self._orig_font.get(w)
            if orig is not None:
                try:
                    from PyQt6.QtGui import QFont
                    f = QFont(w.font())
                    if prop == "fontSize":
                        f.setPointSize(orig.pointSize())
                    elif prop == "bold":
                        f.setBold(orig.bold())
                    elif prop == "italic":
                        f.setItalic(orig.italic())
                    elif prop == "underline":
                        f.setUnderline(orig.underline())
                    elif prop == "strikeout":
                        f.setStrikeOut(orig.strikeOut())
                    w.setFont(f)
                except Exception:
                    pass
        if prop in ("underline", "strikeout"):
            # text-decoration 是下划线/删除线共用的：按当前字体状态重算（没有则移除该覆盖）
            f = w.font()
            parts = []
            try:
                if f.underline():
                    parts.append("underline")
                if f.strikeOut():
                    parts.append("line-through")
            except Exception:
                pass
            ov = self._style_overrides.get(w)
            if ov is not None:
                if parts:
                    ov["text-decoration"] = " ".join(parts)
                else:
                    ov.pop("text-decoration", None)
                    if not ov:
                        self._style_overrides.pop(w, None)
        self._apply_overrides(w)

    def apply_unset(self, w, prop: str) -> bool:
        """撤销一步：把属性还原成上一次改动前的值。返回是否真的退了一步。"""
        hist = self._undo_history.get(w)
        stack = hist.get(prop) if hist else None
        if not stack:
            return False
        old = stack.pop()
        if not stack:
            hist.pop(prop, None)
            if not hist:
                self._undo_history.pop(w, None)
        # 改动记录同步：撤销后该属性的"用户值"回到上一步；没有上一步就整条移除，
        # 这样 PATCH 回写与"未回写控件数"都自动跟着回退。
        uc = self._user_changes.get(w)
        if uc is not None:
            if stack:
                nv = self._user_value_of(prop, old)
                if nv is None:
                    uc.pop(prop, None)
                else:
                    uc[prop] = nv
            else:
                uc.pop(prop, None)
            if not uc:
                self._user_changes.pop(w, None)
        self._apply_history_value(w, prop, old)
        return True

    def handle_unset(self, payload: str) -> None:
        """格式 UNSET:<hexid>:<prop> —— 撤销一步（还原到该属性上一次改动前的值）。"""
        parts = payload.split(":", 1)
        if len(parts) != 2:
            self.log(f"bad UNSET: {payload!r}")
            return
        hexid, prop = parts[0], parts[1]
        w = self.find_widget(hexid)
        if w is None:
            self.log(f"撤销失败：控件已不存在（{hexid}）")
            return
        try:
            if not self.apply_unset(w, prop):
                self.log(f"撤销：{prop} 没有可撤销的改动（或该属性不支持撤销）")
                return
            if w is self.selected_widget:
                self.highlight(w, "#FF3296", select=True)
            self.dump("unset")
        except Exception as e:
            self.log(f"UNSET {prop} error: {e!r}")

    def _style_override(self, w, key: str, css_value: str) -> None:
        """通过合法的 QSS 规则注入覆盖，兼容已有选择器样式表。"""
        if w not in self._orig_stylesheet:
            self._orig_stylesheet[w] = w.styleSheet() or ""
        ov = self._style_overrides.get(w)
        if ov is None:
            ov = {}
            self._style_overrides[w] = ov
        ov[key] = css_value
        self._apply_overrides(w)
        if key in {"color", "font-size", "font-family", "font-weight",
                   "font-style", "text-decoration"}:
            self._apply_rich_style(w, key, css_value)

    def _apply_overrides(self, w) -> None:
        """按「原始样式表 + 当前覆盖 + 状态样式」重建控件样式表。

        撤销时移除某条覆盖后必须走这里重建，否则控件上还留着旧声明
        （表现为"撤了没反应"）。状态样式（:hover / 滚动条）单独成规则块；
        只有状态样式、没有常态覆盖时也要重建，否则"只改悬浮色"根本写不进去。"""
        if w not in self._orig_stylesheet:
            self._orig_stylesheet[w] = w.styleSheet() or ""
        base = self._orig_stylesheet.get(w) or ""
        ov = self._style_overrides.get(w) or {}
        states = self._state_overrides.get(w) or {}
        if not ov and not states:
            try:
                w.setStyleSheet(base)
            except Exception:
                pass
            return

        selector = type(w).__name__
        try:
            name = w.objectName() or ""
        except Exception:
            name = ""
        if name:
            import re
            safe_name = re.sub(r"[^A-Za-z0-9_-]", "_", name)
            selector += f"#{safe_name}"

        parts = []
        if base.strip():
            parts.append(base.rstrip())
        declarations = " ".join(f"{k}: {v};" for k, v in ov.items())
        if declarations:
            parts.append(f"{selector} {{ {declarations} }}")

        hover = states.get("hover") or {}
        if hover:
            decls = " ".join(f"{k}: {v};" for k, v in hover.items())
            parts.append(f"{selector}:hover {{ {decls} }}")

        sb = states.get("scrollbar") or {}
        if sb:
            parts.append(
                f"QScrollBar:vertical {{ width: {sb.get('width', '12px')};"
                f" background: {sb.get('groove-bg', 'transparent')}; }}"
                f"\nQScrollBar::handle:vertical {{ background: {sb.get('handle-bg', '#555555')};"
                f" border-radius: 4px; min-height: 20px; }}")

        css = "\n".join(parts)
        try:
            w.setStyleSheet(css)
        except Exception:
            pass

    @staticmethod
    def _qss_font_family(value: str) -> str:
        """Return a QSS-safe font family value."""
        value = str(value).strip()
        if not value:
            return value
        escaped = value.replace("\\", "\\\\").replace("'", "\\'")
        return f"'{escaped}'"

    def _set_font(self, w, family=None, point_size=None, bold=None, italic=None,
                  underline=None, strikeout=None) -> None:
        """Apply font edits through QFont so the visible widget and tree agree."""
        setter = getattr(w, "setFont", None)
        if not callable(setter):
            return
        from PyQt6.QtGui import QFont
        # 第一次改字体前留一份原字体：撤销要按属性还原（字号/粗体/斜体/下划线/删除线）
        if w not in self._orig_font:
            try:
                self._orig_font[w] = QFont(w.font())
            except Exception:
                pass
        font = QFont(w.font())
        if family is not None:
            font.setFamily(str(family).strip())
        if point_size is not None:
            font.setPointSize(max(1, int(point_size)))
        if bold is not None:
            font.setBold(bool(bold))
        if italic is not None:
            font.setItalic(bool(italic))
        if underline is not None:
            font.setUnderline(bool(underline))
        if strikeout is not None:
            font.setStrikeOut(bool(strikeout))
        setter(font)

    @staticmethod
    def _apply_rich_style(w, key: str, value: str) -> None:
        """Merge a font/color edit into rich text inline CSS."""
        try:
            from .serializer import _looks_rich
            old = w.text() or ""
            if not isinstance(old, str) or not _looks_rich(old):
                return
            import re
            css_key = {"font-size": "font-size", "font-family": "font-family",
                       "font-weight": "font-weight", "font-style": "font-style",
                       "text-decoration": "text-decoration", "color": "color"}[key]
            def update_tag(match):
                tag = match.group(0)
                sm = re.search(r"\sstyle\s*=\s*(['\"])(.*?)\1", tag, re.I | re.S)
                style = sm.group(2) if sm else ""
                parts = []
                for item in style.split(";"):
                    if ":" not in item:
                        continue
                    k, v = item.split(":", 1)
                    if k.strip().lower() != css_key:
                        parts.append(f"{k.strip()}: {v.strip()}")
                parts.append(f"{css_key}: {str(value).strip().strip(chr(39)).strip(chr(34))}")
                css = "; ".join(parts) + ";"
                if sm:
                    return tag[:sm.start()] + f" style='{css}'" + tag[sm.end():]
                if tag.rstrip().endswith("/>"):
                    # 自闭合标签（如 <br/>）：补进属性后保持自闭合形式
                    return tag.rstrip()[:-2] + f" style='{css}'/>"
                return tag[:-1] + f" style='{css}'>"
            # The first opening element is the common style container for QLabel HTML.
            updated = re.sub(r"<(?!(?:/|!))[A-Za-z][^>]*>", update_tag, old, count=1)
            if updated != old:
                w.setText(updated)
        except Exception:
            pass

    @staticmethod
    def _rich_text(w, plain: str) -> str:
        """富文本标签改字：保留首个 span 的样式，把新文字包成一个 span。
        原本就是纯文本的标签直接返回纯文本，不强行包 span。"""
        import re

        old = ""
        if hasattr(w, "text"):
            try:
                old = w.text() or ""
            except Exception:
                old = ""
        # The rich editor sends complete HTML. Do not escape it into literal text.
        if re.search(r"<\s*(span|div|b|i|u|font|p|br|h\d|img|a|table|style)\b", plain or "", re.I):
            return plain
        m = re.search(r"<span\b[^>]*\bstyle=['\"]([^'\"]+)['\"]", old, re.I)
        if not m:
            return plain  # 纯文本标签，不富化
        style = m.group(1)
        esc = (plain.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;"))
        return f"<span style='{style}'>{esc}</span>"

    def set_pick(self, on: bool) -> None:
        from PyQt6.QtCore import Qt

        if on == self.pick_mode:
            return  # 幂等：避免重复 PICK_ON 导致覆盖光标栈不平衡
        self.pick_mode = on
        if on:
            self.app.setOverrideCursor(Qt.CursorShape.CrossCursor)
        else:
            try:
                self.app.restoreOverrideCursor()
            except Exception:
                pass
            self.clear_highlights()
        self.log(f"pick mode {'ON' if on else 'OFF'}")

    # ---------------- stdin 命令 ----------------
    def _stdin_loop(self) -> None:
        """读取宿主命令。

        协议（长度帧，支持命令内容含换行）：
            @<字节长度>\n<命令内容>\n
        例如 @12\nSET:q1:text:a\nb\n
        兼容旧格式裸行命令（无 @ 前缀），按行读取。
        """
        import locale
        import sys

        try:
            stream = getattr(sys.stdin, "buffer", sys.stdin)
            while True:
                header = stream.readline()
                if not header:
                    # 宿主异常关闭时主动结束目标，避免留下孤儿进程。
                    self._cmds.put("QUIT")
                    break  # EOF
                try:
                    header_text = header.decode("utf-8").rstrip("\r\n")
                except UnicodeDecodeError:
                    header_text = header.decode(locale.getpreferredencoding(False), errors="replace").rstrip("\r\n")
                # Be tolerant of launchers that prepend a UTF-8 BOM to the first frame.
                header_text = header_text.lstrip("\ufeff")
                if not header_text.strip():
                    continue

                # 长度帧：@<len>
                if header_text.startswith("@"):
                    try:
                        length = int(header_text[1:].strip())
                    except ValueError:
                        # 不是合法帧头，当裸行命令处理
                        self._cmds.put(header_text.strip())
                        continue
                    try:
                        data = stream.read(length)
                        # 吃掉帧末尾的换行（内容本身已含在 length 内，这里只读分隔换行）
                        stream.readline()
                        try:
                            line = data.decode("utf-8")
                        except UnicodeDecodeError:
                            line = data.decode(locale.getpreferredencoding(False), errors="replace")
                        # 帧正文是用户数据，保留首尾空格和换行；仅过滤完全空的命令。
                        if line:
                            self._cmds.put(line)
                        continue
                    except (ValueError, OSError):
                        break

                # 兼容旧格式：裸行命令。只去掉命令前缀的缩进和行结束符，
                # SET/SETSEG 的 value 属于用户数据，尾随空格必须保留。
                command = header_text.lstrip()
                self._cmds.put(command if command.startswith(("SET:", "SETSEG:"))
                               else command.strip())
        except (ValueError, OSError, EOFError):
            # stdin 被关闭或管道断开，线程正常退出
            pass
        except Exception:
            pass

    def poll_commands(self) -> None:
        for _ in range(16):
            try:
                line = self._cmds.get_nowait()
            except queue.Empty:
                break
            try:
                if line == "TREE":
                    self.dump("manual")
                elif line == "PICK_ON":
                    self.set_pick(True)
                elif line == "PICK_OFF":
                    self.set_pick(False)
                elif line.startswith("SELECT:"):
                    self.select_by_id(line[7:].strip())
                elif line.startswith("SET:"):
                    self.handle_set(line[4:])
                elif line.startswith("SETMANY:"):
                    self.handle_set_many(line[8:])
                elif line.startswith("UNSET:"):
                    self.handle_unset(line[6:])
                elif line.startswith("SETSEG:"):
                    self.handle_set_segment(line[7:])
                elif line.startswith("PATCH:"):
                    self.handle_patch(line[6:].strip())
                elif line == "PATCH_ALL":
                    # 宿主提交完属性面板的编辑就立即发 PATCH_ALL；若命令队列里
                    # 还有积压的 SET/SETSEG 未消化，把 PATCH_ALL 挪到队尾，
                    # 保证尾部的属性改动也进入补丁（超过次数则直接生成，防活锁）。
                    if self._patch_defer < 20 and not self._cmds.empty():
                        self._patch_defer += 1
                        self._cmds.put(line)
                        continue
                    self._patch_defer = 0
                    self.handle_patch_all()
                elif line == "APPLY":
                    self.handle_apply_patch()
                elif line == "CLEAR":
                    self.clear_highlights()
                elif line.startswith("THUMB:"):
                    self.handle_thumbnail(line[6:].strip())
                elif line.startswith("PICKAT:"):
                    self.handle_pick_at(line[7:].strip())
                elif line.startswith("SHOT:"):
                    self.handle_screenshot(line[5:].strip())
                elif line == "QUIT":
                    self.log("quit requested")
                    self.request_quit()
                else:
                    self.log(f"unknown cmd: {line}")
            except Exception as e:
                self.log(f"cmd '{line}' error: {e!r}")

    def request_quit(self) -> None:
        """优雅退出：走 Qt 正常关闭流程，保留目标程序的清理逻辑。

        app.quit() 让事件循环退出后，aboutToQuit（含目标程序自己的处理器）、
        atexit、main() 的收尾代码都会正常执行，进程自然结束。
        兜底：若用户代码在退出链路中挂死（2.5s 内未退出），由守护定时器
        强制结束进程，保证宿主的【停止】按钮始终有效。
        """
        if self._quitting:
            # 二次请求（如宿主 Stop 超时后再次发 QUIT）视为用户已挂死，直接强杀
            os._exit(0)
        self._quitting = True
        for t_name in ("_dump_timer", "_reconcile_timer", "_cmd_timer"):
            t = getattr(self, t_name, None)
            if t is not None:
                try:
                    t.stop()
                except Exception:
                    pass
        guard = threading.Timer(2.5, lambda: os._exit(0))
        guard.daemon = True  # 正常退出时随进程消失，不阻塞解释器关闭
        guard.start()
        try:
            self.app.quit()
        except Exception:
            os._exit(0)

    def log(self, msg: str) -> None:
        msg = str(msg).replace("\n", " ")[:300]
        self._notify("log", msg)
