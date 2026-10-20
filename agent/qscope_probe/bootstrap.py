# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""探针安装器：在用户代码创建任何 Qt 控件之前打好补丁。

补丁 1：QWidget.__init__ —— 每个控件诞生瞬间抓调用栈，定位到用户工程源码 file:line。
补丁 2：QApplication.__init__ —— App 就绪后启动 ProbeRuntime（全局事件过滤器、
        stdin 命令线程、多窗口对账定时器、拾取 overlay）。

所有补丁只在调用栈来自用户工程时记录；探针自身与 Qt 库内部创建的控件标记为无源。
"""
from __future__ import annotations

import linecache
import os
from PyQt6 import sip
import sys
import traceback
import weakref

# 本模块是否已经打过补丁。sitecustomize 与「目标工程自己 import bootstrap 并调用
# install()」是一对常见的双路径；没有这道守卫时会二次包裹 QWidget.__init__ /
# QApplication.__init__，同一个 QApplication 上会挂两个 ProbeRuntime（各一套定时器
# 与 stdin 线程，共用同一组 %TEMP% JSON）。表现为 SET 落在一个 runtime、PATCH_ALL
# 落在另一个，补丁静默漏掉用户改动——所以必须幂等。
_installed = False


def _workdirs() -> list[str]:
    raw = os.environ.get("QSCOPE_WORKDIR", "")
    dirs = []
    for part in raw.split(os.pathsep):
        if part.strip():
            dirs.append(os.path.normcase(os.path.abspath(part.strip())))
    return dirs


def _ptr(obj):
    """获取 C++ 对象指针，比 id() 稳定（同一 C++ 对象的 Python wrapper 可能不同）。"""
    try:
        return sip.unwrapinstance(obj)
    except Exception:
        return id(obj)


# id()/指针 -> 路径映射的容量上限：QPixmap/QIcon 是值类型，没有可用的弱引用，
# 无法用 WeakKeyDictionary 自动清理；映射只做容量裁剪，防止长跑应用无限增长。
_MAP_CAP = 8192


def _remember(d: dict, key, value) -> None:
    """写入键值并在超限时裁掉最早写入的条目（dict 保持插入序）。"""
    d[key] = value
    if len(d) > _MAP_CAP:
        for k in list(d.keys())[:len(d) - _MAP_CAP + 256]:
            d.pop(k, None)


def install() -> None:
    global _installed
    if _installed:
        print("[QScope] hooks already installed, duplicate install skipped", flush=True)
        return

    try:
        from PyQt6.QtWidgets import QApplication, QWidget
    except Exception as e:  # 目标不是 PyQt 程序或 PyQt6 缺失
        print(f"[QScope] PyQt6 not available, probe disabled: {e!r}", flush=True)
        return

    # PyQt6 可用才置位：环境不满足时保持可重试，不影响后续再 install。
    _installed = True

    workdirs = _workdirs()
    agent_dir = os.path.normcase(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

    # 事件循环入口帧识别：Qt 在事件循环内部自建控件（下拉弹层 / 菜单内部件 /
    # tooltip 等）时，Python 栈上唯一的「用户帧」就是停在 app.exec() 那一行的帧
    # ——它显然不是创建位置。不排除它的话，这些内部窗口会被挂上假源码位置：
    # 属性面板显示「创建位置 = app.exec() 行」，保存时还可能把改动写到那一行去。
    #
    # 判定方式用「该帧当前停在的源码行是否为 exec 调用」——不拦截 Qt 的 exec
    # 方法：PyQt6 里 QApplication.exec/QDialog.exec/QMenu.exec 是 sip 的
    # methoddescriptor（非 Python staticmethod），包装起来极易多传/少传 self。
    # 事件循环里由用户回调（信号/定时器）创建的控件不受影响：栈上会先命中
    # 更内层的用户帧，根本走不到这个边界帧。
    _exec_line_cache: dict[tuple[str, int], bool] = {}

    def is_event_loop_frame(fr) -> bool:
        key = (fr.f_code.co_filename, fr.f_lineno)
        hit = _exec_line_cache.get(key)
        if hit is None:
            try:
                line = linecache.getline(key[0], key[1]) or ""
            except Exception:
                line = ""
            hit = ".exec(" in line or ".exec_(" in line or "app.exec(" in line
            _exec_line_cache[key] = hit
        return hit

    # 源码创建位置登记表：widget -> (file, line)。
    # 用 WeakKeyDictionary：控件被 GC 后条目自动摘除，既不泄漏，也避免
    # CPython 复用 id() 地址导致新控件被错挂旧控件的源码位置。
    source_records: weakref.WeakKeyDictionary = weakref.WeakKeyDictionary()
    # QPixmap 源路径记录：id(pixmap) -> 文件路径。
    # QPixmap 不是 QObject，不能用 WeakKeyDictionary，用 id() 映射。
    # QPixmap 通常被 QLabel 持有，生命周期与控件一致，id 复用风险可接受。
    pixmap_paths_direct: dict[int, str] = {}   # 直接 QPixmap("path") 加载
    pixmap_paths_from_icon: dict[int, str] = {} # 从 QIcon.pixmap() 生成
    # QIcon 源路径记录：id(icon) -> 文件路径。
    icon_paths: dict[int, str] = {}
    # 控件 -> 图片路径映射（在 setPixmap 调用时记录，避免 QLabel 内部复制 pixmap 导致指针查不到）
    widget_pixmap_paths: dict[int, str] = {}
    # 控件 -> 图片来源（direct / from_icon）
    widget_pixmap_source: dict[int, str] = {}
    # 控件 -> 图标路径映射（在 setIcon 调用时记录，避免 w.icon() 返回副本导致指针查不到）
    widget_icon_paths: dict[int, str] = {}

    def user_frame() -> tuple[str | None, int | None]:
        # 语义等价于 traceback.extract_stack + reversed：从最内层帧往外找
        # 第一个落在用户工程内的调用点。每个控件创建都会走到这里，
        # 逐帧回溯比构建完整 StackSummary 快一个数量级，大 UI 启动不再卡顿。
        fr = sys._getframe(2)  # 0=user_frame 1=patched_widget_init 2=其调用者
        while fr is not None:
            fn = os.path.normcase(os.path.abspath(fr.f_code.co_filename))
            try:
                if os.path.commonpath([fn, agent_dir]) == agent_dir:
                    fr = fr.f_back
                    continue  # 探针自己创建的
            except ValueError:
                pass
            # 事件循环入口帧（停在 app.exec() / dialog.exec() 那一行的用户帧）：
            # 它是 Qt 内部控件的「栈底」，不是创建位置，就此放弃归因。
            if is_event_loop_frame(fr):
                return None, None
            for wd in workdirs:
                try:
                    if os.path.commonpath([fn, wd]) == wd:
                        return fr.f_code.co_filename, int(fr.f_lineno)
                except ValueError:
                    continue
            fr = fr.f_back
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

    # Patch QPixmap.__init__：记录从文件加载的图片路径
    try:
        from PyQt6.QtGui import QPixmap
        orig_pixmap_init = QPixmap.__init__

        def patched_pixmap_init(self, *args, **kwargs):
            orig_pixmap_init(self, *args, **kwargs)
            try:
                if args and isinstance(args[0], str):
                    # 从文件加载
                    _remember(pixmap_paths_direct, _ptr(self), args[0])
                    _remember(pixmap_paths_direct, id(self), args[0])
                    try:
                        self._qscope_path = args[0]
                    except Exception:
                        pass
                elif args and hasattr(args[0], "isNull") and hasattr(args[0], "width"):
                    # copy 构造：从另一个 QPixmap 复制，继承原始路径
                    src = args[0]
                    p = (pixmap_paths_direct.get(_ptr(src))
                         or pixmap_paths_direct.get(id(src))
                         or pixmap_paths_from_icon.get(_ptr(src))
                         or pixmap_paths_from_icon.get(id(src))
                         or getattr(src, "_qscope_path", None))
                    if p:
                        _remember(pixmap_paths_direct, _ptr(self), p)
                        _remember(pixmap_paths_direct, id(self), p)
                        try:
                            self._qscope_path = p
                        except Exception:
                            pass
            except Exception:
                pass

        QPixmap.__init__ = patched_pixmap_init  # type: ignore[assignment]

        # Patch QIcon.__init__：记录从文件加载的图标路径
        from PyQt6.QtGui import QIcon
        orig_icon_init = QIcon.__init__

        def patched_icon_init(self, *args, **kwargs):
            orig_icon_init(self, *args, **kwargs)
            try:
                if args and isinstance(args[0], str):
                    _remember(icon_paths, _ptr(self), args[0])
                    _remember(icon_paths, id(self), args[0])
                    # 烧到 Python 属性上（值类型拷贝后可能丢，但 setPixmap 调用瞬间还在）
                    try:
                        self._qscope_path = args[0]
                    except Exception:
                        pass
            except Exception:
                pass

        QIcon.__init__ = patched_icon_init  # type: ignore[assignment]

        # Patch QIcon.pixmap()：把 icon 的路径传递给生成的 pixmap，
        # 这样 setPixmap(icon.pixmap(40,40)) 也能追溯到原始图片路径。
        orig_icon_pixmap = QIcon.pixmap

        def patched_icon_pixmap(self, *args, **kwargs):
            pm = orig_icon_pixmap(self, *args, **kwargs)
            try:
                # 鲁棒查询：_ptr -> id -> Python属性 -> 遍历取最近创建的
                p = icon_paths.get(_ptr(self)) or icon_paths.get(id(self))
                if not p:
                    p = getattr(self, "_qscope_path", None)
                if p and pm is not None and not pm.isNull():
                    _remember(pixmap_paths_from_icon, _ptr(pm), p)
                    _remember(pixmap_paths_from_icon, id(pm), p)
                    try:
                        pm._qscope_path = p
                    except Exception:
                        pass
            except Exception:
                pass
            return pm

        QIcon.pixmap = patched_icon_pixmap  # type: ignore[assignment]

        # Patch QPixmap.scaled / copy / transformed：返回新 QPixmap 时传递原始路径。
        # 用户代码常见：label.setPixmap(QPixmap("a.png").scaled(40,30))，
        # scaled 返回的新 pixmap 如果不传递路径，setPixmap 时就查不到原始文件。
        def _propagate_pixmap_path(result, source):
            try:
                if result is not None and not result.isNull():
                    p = (pixmap_paths_direct.get(_ptr(source))
                         or pixmap_paths_direct.get(id(source))
                         or pixmap_paths_from_icon.get(_ptr(source))
                         or pixmap_paths_from_icon.get(id(source))
                         or getattr(source, "_qscope_path", None))
                    if p:
                        _remember(pixmap_paths_direct, _ptr(result), p)
                        _remember(pixmap_paths_direct, id(result), p)
                        try:
                            result._qscope_path = p
                        except Exception:
                            pass
            except Exception:
                pass
            return result

        orig_pixmap_scaled = QPixmap.scaled
        def patched_pixmap_scaled(self, *args, **kwargs):
            result = orig_pixmap_scaled(self, *args, **kwargs)
            return _propagate_pixmap_path(result, self)
        QPixmap.scaled = patched_pixmap_scaled  # type: ignore[assignment]

        orig_pixmap_copy = QPixmap.copy
        def patched_pixmap_copy(self, *args, **kwargs):
            result = orig_pixmap_copy(self, *args, **kwargs)
            return _propagate_pixmap_path(result, self)
        QPixmap.copy = patched_pixmap_copy  # type: ignore[assignment]

        # Patch QLabel.setPixmap：在调用瞬间把控件和图片路径关联起来。
        # QLabel 内部可能复制 pixmap，导致后续 label.pixmap() 返回的对象指针不同，
        # 所以在 setPixmap 时直接记录控件 -> 路径映射。
        try:
            from PyQt6.QtWidgets import QLabel
            orig_label_set_pixmap = QLabel.setPixmap

            def patched_label_set_pixmap(self, pm):
                orig_label_set_pixmap(self, pm)
                try:
                    if pm is not None and not pm.isNull():
                        # 鲁棒查询：_ptr -> id -> Python属性
                        p = (pixmap_paths_direct.get(_ptr(pm))
                             or pixmap_paths_from_icon.get(_ptr(pm))
                             or pixmap_paths_direct.get(id(pm))
                             or pixmap_paths_from_icon.get(id(pm))
                             or getattr(pm, "_qscope_path", None))
                        if p:
                            _remember(widget_pixmap_paths, _ptr(self), p)
                            _remember(widget_pixmap_paths, id(self), p)
                            src = "from_icon" if any(p == pixmap_paths_from_icon.get(k) for k in (_ptr(pm), id(pm))) else "direct"
                            _remember(widget_pixmap_source, _ptr(self), src)
                            _remember(widget_pixmap_source, id(self), src)
                except Exception:
                    pass

            QLabel.setPixmap = patched_label_set_pixmap  # type: ignore[assignment]
        except Exception:
            pass

        # Patch QAbstractButton.setIcon：QPushButton/QToolButton 等按钮图标的路径追踪。
        # QIcon 是值类型，w.icon() 返回的是内部副本，指针跟创建时不同，
        # 所以在 setIcon 调用瞬间把控件和图标路径关联起来（同 widget_pixmap_paths 的思路）。
        try:
            from PyQt6.QtWidgets import QAbstractButton
            orig_button_set_icon = QAbstractButton.setIcon

            def patched_button_set_icon(self, icon):
                orig_button_set_icon(self, icon)
                try:
                    if icon is not None and not icon.isNull():
                        p = (icon_paths.get(_ptr(icon))
                             or icon_paths.get(id(icon))
                             or getattr(icon, "_qscope_path", None))
                        if p:
                            _remember(widget_icon_paths, _ptr(self), p)
                            _remember(widget_icon_paths, id(self), p)
                except Exception:
                    pass

            QAbstractButton.setIcon = patched_button_set_icon  # type: ignore[assignment]
        except Exception:
            pass
    except Exception:
        pass  # PyQt6 无 QPixmap/QIcon 时跳过

    runtime_holder: dict = {"started": False}
    orig_app_init = QApplication.__init__

    def patched_app_init(app_self, *args, **kwargs):
        orig_app_init(app_self, *args, **kwargs)
        if runtime_holder["started"]:
            return
        runtime_holder["started"] = True
        try:
            from .runtime import ProbeRuntime

            rt = ProbeRuntime(app_self, source_records, workdirs, pixmap_paths_direct, pixmap_paths_from_icon, icon_paths, widget_pixmap_paths, widget_pixmap_source, widget_icon_paths)
            rt.start()
            # 挂到 app 上防 GC，同时方便外部调试
            app_self._QSCOPE_runtime = rt  # type: ignore[attr-defined]
            print("[QScope] runtime attached", flush=True)
        except Exception as e:
            print(f"[QScope] runtime start failed: {e!r}", flush=True)
            traceback.print_exc()

    QApplication.__init__ = patched_app_init  # type: ignore[assignment]
    print(f"[QScope] hooks installed (workdirs={workdirs})", flush=True)
