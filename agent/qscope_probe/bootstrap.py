# -*- coding: utf-8 -*-
"""探针安装器：在用户代码创建任何 Qt 控件之前打好补丁。

补丁 1：QWidget.__init__ —— 每个控件诞生瞬间抓调用栈，定位到用户工程源码 file:line。
补丁 2：QApplication.__init__ —— App 就绪后启动 ProbeRuntime（全局事件过滤器、
        stdin 命令线程、多窗口对账定时器、拾取 overlay）。

所有补丁只在调用栈来自用户工程时记录；探针自身与 Qt 库内部创建的控件标记为无源。
"""
from __future__ import annotations

import os
import sys
import traceback
import weakref


def _workdirs() -> list[str]:
    raw = os.environ.get("QSCOPE_WORKDIR", "")
    dirs = []
    for part in raw.split(os.pathsep):
        if part.strip():
            dirs.append(os.path.normcase(os.path.abspath(part.strip())))
    return dirs


def install() -> None:
    try:
        from PyQt6.QtWidgets import QApplication, QWidget
    except Exception as e:  # 目标不是 PyQt 程序或 PyQt6 缺失
        print(f"[QScope] PyQt6 not available, probe disabled: {e!r}", flush=True)
        return

    workdirs = _workdirs()
    agent_dir = os.path.normcase(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

    # 源码创建位置登记表：widget -> (file, line)。
    # 用 WeakKeyDictionary：控件被 GC 后条目自动摘除，既不泄漏，也避免
    # CPython 复用 id() 地址导致新控件被错挂旧控件的源码位置。
    source_records: weakref.WeakKeyDictionary = weakref.WeakKeyDictionary()

    def user_frame() -> tuple[str | None, int | None]:
        frames = traceback.extract_stack()
        for fr in reversed(frames):
            fn = os.path.normcase(os.path.abspath(fr.filename))
            if agent_dir in fn:
                continue  # 探针自己创建的
            if any(fn.startswith(wd) for wd in workdirs):
                return fr.filename, int(fr.lineno)
        return None, None

    orig_widget_init = QWidget.__init__

    def patched_widget_init(self, *args, **kwargs):
        orig_widget_init(self, *args, **kwargs)
        try:
            rec = user_frame()
            if rec[0] is not None:
                source_records[self] = rec
        except Exception:
            pass

    QWidget.__init__ = patched_widget_init  # type: ignore[assignment]

    runtime_holder: dict = {"started": False}
    orig_app_init = QApplication.__init__

    def patched_app_init(app_self, *args, **kwargs):
        orig_app_init(app_self, *args, **kwargs)
        if runtime_holder["started"]:
            return
        runtime_holder["started"] = True
        try:
            from .runtime import ProbeRuntime

            rt = ProbeRuntime(app_self, source_records, workdirs)
            rt.start()
            # 挂到 app 上防 GC，同时方便外部调试
            app_self._QSCOPE_runtime = rt  # type: ignore[attr-defined]
            print("[QScope] runtime attached", flush=True)
        except Exception as e:
            print(f"[QScope] runtime start failed: {e!r}", flush=True)
            traceback.print_exc()

    QApplication.__init__ = patched_app_init  # type: ignore[assignment]
    print(f"[QScope] hooks installed (workdirs={workdirs})", flush=True)
