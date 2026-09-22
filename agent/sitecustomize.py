# -*- coding: utf-8 -*-
"""QSCOPE 探针自动入口（sitecustomize 机制）。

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

        agent_dir = os.path.dirname(os.path.abspath(__file__))
        if agent_dir not in sys.path:
            sys.path.insert(0, agent_dir)

        from QSCOPE_probe.bootstrap import install

        install()
    except Exception as e:  # 探针任何异常都不能影响被测程序启动
        import traceback

        print(f"[QSCOPE] sitecustomize boot failed: {e!r}", flush=True)
        traceback.print_exc()


_boot()
