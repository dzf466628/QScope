# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""QScope 探针自动入口（sitecustomize 机制）。

Host 启动目标程序时，把本文件所在的 agent 目录追加到 PYTHONPATH，
Python 解释器初始化 site 阶段会自动 import 本模块，实现「零改动目标源码」注入。

仅当环境变量 QSCOPE_AGENT=1 时才激活，避免污染同一环境下的其他 Python 进程。
"""
import os


def _boot() -> None:
    if os.environ.get("QSCOPE_AGENT") != "1":
        return
    try:
        import sys
        import tempfile

        # 目标程序启动的 Python 子进程会继承 QSCOPE_AGENT。每个会话只允许
        # 第一个解释器取得探针，避免子进程抢写同一组 JSON/通知文件。
        sid = os.environ.get("QSCOPE_SESSION", "")
        if sid:
            claim = os.path.join(tempfile.gettempdir(), f"QSCOPE_claim_{sid}")
            try:
                fd = os.open(claim, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                os.write(fd, str(os.getpid()).encode("ascii"))
                os.close(fd)
            except FileExistsError:
                # 固定 session 的手动冒烟测试可能留下旧 claim；只在持有者仍活着时跳过。
                try:
                    with open(claim, "r", encoding="ascii") as f:
                        owner = int(f.read().strip())
                    os.kill(owner, 0)
                    return
                except (OSError, ValueError):
                    try:
                        os.remove(claim)
                    except OSError:
                        return
                    try:
                        fd = os.open(claim, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                        os.write(fd, str(os.getpid()).encode("ascii"))
                        os.close(fd)
                    except OSError:
                        return

        agent_dir = os.path.dirname(os.path.abspath(__file__))
        if agent_dir not in sys.path:
            sys.path.insert(0, agent_dir)

        from qscope_probe.bootstrap import install

        install()
    except Exception as e:  # 探针任何异常都不能影响被测程序启动
        import traceback

        print(f"[QScope] sitecustomize boot failed: {e!r}", flush=True)
        traceback.print_exc()


_boot()
