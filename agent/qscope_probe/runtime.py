# -*- coding: utf-8 -*-
"""探针运行时：挂在被测进程内，负责多窗口发现、全量树 dump、跨窗口拾取。

通信（零第三方依赖）：
  stdin 命令（Host -> 探针）：
    TREE                 立即重抓整棵树
    PICK_ON / PICK_OFF   拾取模式开关
    SELECT:<hexid>       按 id 选中控件（树 -> 画面联动）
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

import json
import math
import os
import queue
import tempfile
import threading
import time

from .serializer import build_windows, serialize, child_widgets


def _atomic_write(path: str, data: str) -> None:
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        f.write(data)
    os.replace(tmp, path)


def _set_custom_painted_text(w, value: str) -> bool:
    """更新采用 _head/_rest/_tail/_version 绘制文本的 QWidget。

    这是对 AppNameLabel 一类控件的无侵入适配：保留首段和尾段的
    原有长度，把中间内容放入 _rest，并重新计算固定宽度。
    """
    head = getattr(w, "_head", None)
    rest = getattr(w, "_rest", None)
    tail = getattr(w, "_tail", None)
    version = getattr(w, "_version", None)
    if not all(isinstance(x, str) for x in (head, rest, tail, version)):
        return False

    # 输入完整显示文本时，识别并保留版本号；没有版本号则清空它。
    base = value.strip()
    new_version = ""
    if version and base.endswith(version):
        base = base[: -len(version)].rstrip()
        new_version = version
    elif " " in base:
        candidate, maybe_version = base.rsplit(" ", 1)
        if maybe_version.lower().startswith("v"):
            base, new_version = candidate, maybe_version

    head_len = len(head)
    tail_len = len(tail)
    if len(base) < head_len + tail_len:
        new_head, new_rest, new_tail = base, "", ""
    else:
        new_head = base[:head_len]
        new_tail = base[-tail_len:] if tail_len else ""
        end = len(base) - tail_len if tail_len else len(base)
        new_rest = base[head_len:end]

    w._head, w._rest, w._tail, w._version = (
        new_head, new_rest, new_tail, new_version
    )

    # AppNameLabel 在构造时缓存了宽度；同步缓存，否则新文字会被裁剪。
    fm_head = getattr(w, "_fm_head", None)
    fm_base = getattr(w, "_fm_base", None)
    fm_version = getattr(w, "_fm_version", None)
    if fm_head is not None and fm_base is not None:
        width = fm_head.horizontalAdvance(new_head) + fm_base.horizontalAdvance(new_rest + new_tail)
        if new_version and fm_version is not None:
            width += getattr(w, "VERSION_GAP", 0) + fm_version.horizontalAdvance(new_version)
        w._width = width
        if hasattr(w, "setFixedSize"):
            w.setFixedSize(int(math.ceil(width)) + 2, w.height())
    if hasattr(w, "updateGeometry"):
        w.updateGeometry()
    if hasattr(w, "update"):
        w.update()
    return True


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
    def __init__(self, app, source_records: dict, workdirs: list[str]):
        self.app = app
        self.records = source_records
        self.workdirs = workdirs

        self.sid = os.environ.get("QSCOPE_SESSION") or f"pid{os.getpid()}"
        tmp = tempfile.gettempdir()
        self.tree_file = os.path.join(tmp, f"QSCOPE_tree_{self.sid}.json")
        self.click_file = os.path.join(tmp, f"QSCOPE_click_{self.sid}.json")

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
                    # 窗口/控件结构变化 -> 防抖重抓
                    if t in (QEvent_mod.Type.Show, QEvent_mod.Type.Hide,
                             QEvent_mod.Type.Close, QEvent_mod.Type.WindowActivate,
                             QEvent_mod.Type.WindowDeactivate):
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

        # 500ms 防抖 dump；2s 窗口签名对账
        self._dump_timer = QTimer()
        self._dump_timer.setInterval(500)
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
            self._quitting = True
            for t_name in ("_dump_timer", "_reconcile_timer", "_cmd_timer"):
                t = getattr(self, t_name, None)
                if t is not None:
                    try:
                        t.stop()
                    except Exception:
                        pass

        self.app.aboutToQuit.connect(_on_quit)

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
                    parts.append(f"{id(t):x}:{int(t.isVisible())}:{len(t.findChildren(QWidget))}")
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

    def dump(self, reason: str = "") -> None:
        try:
            data = build_windows(self.records, exclude_ids=self._overlay_ids())
            self.tree_ver += 1
            payload = {
                "agent": "QScope",
                "version": self.tree_ver,
                "reason": reason,
                "capturedAt": time.strftime("%Y-%m-%d %H:%M:%S"),
                "pid": os.getpid(),
                "workdir": os.getcwd(),
                "windows": data["windows"],
                "count": data["count"],
            }
            _atomic_write(self.tree_file, json.dumps(payload, ensure_ascii=False))
            print(
                f"QSCOPE=tree ver={self.tree_ver} windows={len(data['windows'])} count={data['count']}",
                flush=True,
            )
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

    def _pick_thin(self, global_pos):
        """薄元素（<=3px，如分隔线/边框）在 6px 邻域内优先命中。"""
        from PyQt6.QtWidgets import QApplication, QWidget
        from PyQt6.QtCore import QRect

        best_thin = None
        best_dist = 7
        try:
            app = QApplication.instance()
            for top in app.topLevelWidgets():
                if getattr(top, "_QSCOPE_overlay", False):
                    continue
                try:
                    for w in top.findChildren(QWidget):
                        try:
                            if not w.isVisible() or getattr(w, "_QSCOPE_overlay", False):
                                continue
                            if w.width() <= 0 or w.height() <= 0:
                                continue
                            if w.width() > 3 and w.height() > 3:
                                continue
                            tl = w.mapToGlobal(w.rect().topLeft())
                            r = QRect(tl.x(), tl.y(), w.width(), w.height())
                            hit = r.adjusted(-6, -6, 6, 6).contains(global_pos)
                            if not hit:
                                continue
                            dx = max(r.left() - global_pos.x(), 0, global_pos.x() - r.right())
                            dy = max(r.top() - global_pos.y(), 0, global_pos.y() - r.bottom())
                            d = max(dx, dy)
                            if d < best_dist:
                                best_dist = d
                                best_thin = w
                        except RuntimeError:
                            continue
                except RuntimeError:
                    continue
        except Exception as e:
            self.log(f"pick thin error: {e!r}")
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

    def emit_click(self, w) -> None:
        try:
            info = serialize(w, self.records)
            _atomic_write(self.click_file, json.dumps(info, ensure_ascii=False))
            print(f"QSCOPE=click id={info['id']}", flush=True)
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
            self.emit_click(w)
            w.window().raise_()
            w.window().activateWindow()
        except RuntimeError:
            return False
        return True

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
            self.apply_set(w, prop, value)
            if w is self.selected_widget:
                self.highlight(w, "#FF3296", select=True)
            self.emit_click(w)
            # SET 后立即刷新快照，宿主属性面板不会继续显示旧值。
            self.dump("set")
        except Exception as e:
            self.log(f"SET {prop} error: {e!r}")

    def apply_set(self, w, prop: str, value: str) -> None:
        from PyQt6.QtCore import QRect
        from PyQt6.QtGui import QPalette, QColor, QFont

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
                setter(value)
            elif bool(w.isWindow()) and callable(getattr(w, "setWindowTitle", None)):
                w.setWindowTitle(value)
            elif not _set_custom_painted_text(w, value):
                raise ValueError(f"{type(w).__name__} has no editable text property")
        elif prop == "fontSize":
            f = QFont(w.font())
            f.setPointSize(max(1, int(float(value))))
            w.setFont(f)
        elif prop == "bold":
            f = QFont(w.font())
            f.setBold(value in ("1", "true", "True", "on"))
            w.setFont(f)
        elif prop == "fg":
            pal = w.palette()
            pal.setColor(QPalette.ColorRole.WindowText, QColor(value))
            pal.setColor(QPalette.ColorRole.Text, QColor(value))
            pal.setColor(QPalette.ColorRole.ButtonText, QColor(value))
            w.setPalette(pal)
        elif prop == "bg":
            pal = w.palette()
            pal.setColor(QPalette.ColorRole.Window, QColor(value))
            pal.setColor(QPalette.ColorRole.Base, QColor(value))
            w.setAutoFillBackground(True)
            w.setPalette(pal)
        elif prop == "visible":
            w.setVisible(value in ("1", "true", "True", "on"))
        else:
            self.log(f"unknown prop: {prop}")

    def set_pick(self, on: bool) -> None:
        from PyQt6.QtCore import Qt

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
        import locale
        import sys

        # 宿主明确以 UTF-8 写入；对旧版本宿主或系统代码页输入做降级处理，
        # 避免一个坏字节直接杀掉整个命令线程。
        stream = getattr(sys.stdin, "buffer", sys.stdin)
        for raw in stream:
            if isinstance(raw, bytes):
                try:
                    line = raw.decode("utf-8")
                except UnicodeDecodeError:
                    line = raw.decode(locale.getpreferredencoding(False), errors="replace")
            else:
                line = raw
            line = line.strip()
            if line:
                self._cmds.put(line)

    def poll_commands(self) -> None:
        import sys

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
                    self.handle_set(line[4:].strip())
                elif line == "CLEAR":
                    self.clear_highlights()
                elif line == "QUIT":
                    self.log("quit requested")
                    try:
                        self.app.quit()
                    finally:
                        os._exit(0)
                else:
                    self.log(f"unknown cmd: {line}")
            except Exception as e:
                self.log(f"cmd '{line}' error: {e!r}")

    def log(self, msg: str) -> None:
        msg = str(msg).replace("\n", " ")[:300]
        print(f"QSCOPE=log {msg}", flush=True)
