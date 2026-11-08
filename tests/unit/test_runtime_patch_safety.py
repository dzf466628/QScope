# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""纯 Python 回归：SET 负载空白保留与 APPLY 改动集清理。"""
import io
import os
import queue
import sys
import tempfile
import types
import weakref

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path.insert(0, os.path.join(ROOT, "agent"))

# runtime/serializer 只在模块加载时需要 sip；这些用例不构造 Qt 控件。
try:
    from PyQt6 import sip  # noqa: F401
except ImportError:
    pyqt = sys.modules.get("PyQt6") or types.ModuleType("PyQt6")
    pyqt.sip = types.SimpleNamespace(unwrapinstance=id)
    sys.modules["PyQt6"] = pyqt

from qscope_probe.runtime import ProbeRuntime  # noqa: E402


def test_set_payload_whitespace_is_preserved() -> None:
    rt = ProbeRuntime.__new__(ProbeRuntime)
    rt._cmds = queue.Queue()
    set_values, segment_values = [], []
    rt.handle_set = lambda payload: set_values.append(payload.split(":", 2)[2])
    rt.handle_set_segment = lambda payload: segment_values.append(payload.split(":", 3)[3])
    rt.log = lambda _message: None
    rt.request_quit = lambda: None

    commands = ["SET:1:text:", "SET:1:text:   ",
                "SETSEG:1:0:text:", "SETSEG:1:0:text:   "]
    framed = []
    for command in commands[:2]:
        body = command.encode("utf-8")
        framed.append(f"@{len(body)}\n".encode("ascii") + body + b"\n")
    legacy = b"\n".join(command.encode("utf-8") for command in commands[2:]) + b"\n"

    old_stdin = sys.stdin
    try:
        sys.stdin = io.BytesIO(b"".join(framed) + legacy)
        rt._stdin_loop()
    finally:
        sys.stdin = old_stdin
    rt.poll_commands()

    assert set_values == ["", "   "]
    assert segment_values == ["", "   "]


def test_apply_clears_committed_changes_only_on_success() -> None:
    class Widget:
        pass

    with tempfile.TemporaryDirectory(prefix="qscope_apply_test_") as temp_root:
        source = os.path.join(temp_root, "sample.py")
        with open(source, "w", encoding="utf-8") as f:
            f.write("value = 1\n")

        widget = Widget()
        rt = ProbeRuntime.__new__(ProbeRuntime)
        rt._user_changes = weakref.WeakKeyDictionary(
            {widget: {"text": "committed", "h": "40"}})
        # 回写成功会连撤销历史一起作废（见 test_undo.py）；夹具需提供该字段
        rt._undo_history = weakref.WeakKeyDictionary(
            {widget: {"text": ["original"], "h": ["30"]}})
        rt._pending_patch = {
            "file": source,
            "edits": [{"line": 1, "old": "value = 1", "new": "value = 2"}],
            "_encoding": "utf-8",
            "skipped": ["h 需手动处理"],
            "_change_refs": [(widget, ["text"])],
        }
        rt.backup_root = os.path.join(temp_root, "backup")
        rt.history_file = ""
        rt.log = lambda _message: None

        rt.handle_apply_patch()
        remaining = rt._user_changes.get(widget, {})
        assert "text" not in remaining
        assert remaining.get("h") == "40"
        # 已回写的那条：撤销历史也要一起清掉（否则撤销会与源码不一致）
        assert "text" not in (rt._undo_history.get(widget) or {})
        assert "h" in (rt._undo_history.get(widget) or {})

        rt._pending_patch = {
            "file": source,
            "edits": [{"line": 1, "old": "value = 1", "new": "value = 3"}],
            "_encoding": "utf-8",
            "_change_refs": [(widget, ["h"])],
        }
        rt.handle_apply_patch()
        assert rt._user_changes.get(widget, {}).get("h") == "40"


if __name__ == "__main__":
    test_set_payload_whitespace_is_preserved()
    test_apply_clears_committed_changes_only_on_success()
    print("RUNTIME_PATCH_SAFETY_TEST PASS")
