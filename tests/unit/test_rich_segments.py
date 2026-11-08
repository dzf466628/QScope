# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""富文本片段解析、独立样式更新和源码回写回归测试。"""
import os
import sys
import tempfile

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path.insert(0, os.path.join(ROOT, "agent"))

from qscope_probe.serializer import rich_segments, update_rich_segment
from qscope_probe.source_patch import build_patch


HTML = (
    "<span style='color:#FF0000; font-size:30px;'>A</span>"
    "<span style='color:#0000FF; font-family:Consolas;'>BC</span>"
)


def main() -> None:
    segments = rich_segments(HTML)
    assert len(segments) == 2
    assert segments[0]["text"] == "A"
    assert segments[0]["color"] == "#FF0000"
    assert segments[0]["fontSize"] == 30
    assert segments[1]["text"] == "BC"
    assert segments[1]["color"] == "#0000FF"
    assert segments[1]["fontFamily"] == "Consolas"

    updated = update_rich_segment(HTML, 1, "fontSize", "18")
    assert "font-size: 18px;" in updated
    assert "color:#FF0000; font-size:30px;" in updated
    updated = update_rich_segment(updated, 0, "color", "#00FF00")
    parsed = rich_segments(updated)
    assert parsed[0]["color"] == "#00FF00"
    assert parsed[1]["fontSize"] == 18

    decorated = "<span style='text-decoration: underline line-through;'>X</span>"
    decorated = update_rich_segment(decorated, 0, "underline", "0")
    assert rich_segments(decorated)[0]["strikeout"] is True

    src = """from PyQt6.QtWidgets import QLabel
logo = QLabel(
    \"<span style='color:#FF0000;'>A</span><span style='color:#0000FF;'>BC</span>\"
)
"""
    with tempfile.NamedTemporaryFile("w", suffix=".py", delete=False, encoding="utf-8") as f:
        f.write(src)
        path = f.name
    try:
        class Dummy:
            pass

        current = {
            "text": "ABC",
            "richText": update_rich_segment(
                "<span style='color:#FF0000;'>A</span><span style='color:#0000FF;'>BC</span>",
                1,
                "fontSize",
                "18",
            ),
            "userChanges": {"richSegment:1:fontSize": "18"},
        }
        patch = build_patch(Dummy(), path, 2, current)
        assert patch["edits"]
        assert "font-size: 18px" in patch["edits"][0]["new"]
    finally:
        try:
            os.remove(path)
        except OSError:
            pass

    print("RICH_SEGMENTS_TEST PASS")


if __name__ == "__main__":
    main()
