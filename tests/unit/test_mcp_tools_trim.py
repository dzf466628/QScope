# -*- coding: utf-8 -*-
"""MCP 工具按已安装功能包裁剪。

服务端与主壳读同一份 `plugins/*/arch.json`：安卓包不在时，`android_grab` /
`get_android_tree` 不应出现在 tools/list 里，直接调用也要给出"未安装"的人话错误。
用 QSCOPE_PLUGINS_DIR 指向临时目录，避免依赖开发机当前装了什么。
"""
from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent.parent   # tests/unit/ -> 仓库根
SERVER = ROOT / "agent" / "mcp_server.py"

PASS: list[str] = []
FAIL: list[str] = []


def check(name: str, ok: bool, detail: str = "") -> None:
    (PASS if ok else FAIL).append(name)
    print(f"  [{'OK' if ok else 'FAIL'}] {name}" + ("" if ok else f"：{detail}"))


def run_server(plugins_dir: Path, temp_home: Path) -> tuple[dict, str]:
    env = os.environ.copy()
    env["QSCOPE_PLUGINS_DIR"] = str(plugins_dir)
    # 隔离 TEMP：避免读到开发机上真实的快照，导致命令通道真的去等主壳
    env["TEMP"] = str(temp_home)
    env["TMP"] = str(temp_home)
    env["PYTHONIOENCODING"] = "utf-8"
    requests = [
        {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {}},
        {"jsonrpc": "2.0", "id": 2, "method": "tools/list"},
        {"jsonrpc": "2.0", "id": 3, "method": "tools/call",
         "params": {"name": "android_grab", "arguments": {}}},
        {"jsonrpc": "2.0", "id": 4, "method": "tools/call",
         "params": {"name": "android_tap", "arguments": {"id": "0/1"}}},
    ]
    payload = "\n".join(json.dumps(r, ensure_ascii=False) for r in requests) + "\n"
    proc = subprocess.run(
        [sys.executable, str(SERVER)], input=payload, capture_output=True,
        text=True, encoding="utf-8", env=env, timeout=60,
    )
    replies = {}
    for line in proc.stdout.splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except ValueError:
            continue
        replies[msg.get("id")] = msg
    return replies, proc.stderr


def tool_names(replies: dict) -> list[str]:
    result = (replies.get(2) or {}).get("result") or {}
    return [t.get("name", "") for t in result.get("tools", [])]


def main() -> int:
    with tempfile.TemporaryDirectory(prefix="qscope_mcp_plugins_") as tmp:
        empty = Path(tmp) / "empty"
        empty.mkdir()

        replies, err = run_server(empty, Path(tmp))
        names = tool_names(replies)
        check("空 plugins：服务端仍能握手并列出工具", len(names) >= 10, str(err)[:200])
        check("空 plugins：不暴露 android_grab", "android_grab" not in names)
        check("空 plugins：不暴露 get_android_tree", "get_android_tree" not in names)
        check("空 plugins：基础工具仍在（get_tree）", "get_tree" in names)

        call = (replies.get(3) or {}).get("result") or {}
        text = "".join(c.get("text", "") for c in call.get("content", []))
        check("空 plugins：调用被裁剪的工具给出 isError",
              bool(call.get("isError")) and "未安装" in text, text[:200])

        with_android = Path(tmp) / "with_android" / "qscope.arch.android"
        with_android.mkdir(parents=True)
        (with_android / "arch.json").write_text(
            json.dumps({"id": "qscope.arch.android", "name": "安卓", "version": "1.0.0"}),
            encoding="utf-8")
        (with_android / "mcp.json").write_text(
            json.dumps({"tools": [{
                "name": "android_tap",
                "description": "点击控件",
                "inputSchema": {"type": "object", "properties": {"id": {"type": "string"}}},
            }]}),
            encoding="utf-8")

        replies2, err2 = run_server(Path(tmp) / "with_android", Path(tmp))
        names2 = tool_names(replies2)
        check("装安卓包后：android_grab 出现", "android_grab" in names2, str(err2)[:200])
        check("装安卓包后：get_android_tree 出现", "get_android_tree" in names2)
        check("装安卓包后：包自带工具 android_tap 出现", "android_tap" in names2)
        check("装安卓包后：基础工具不受影响", "get_tree" in names2)

        call4 = (replies2.get(4) or {}).get("result") or {}
        text4 = "".join(c.get("text", "") for c in call4.get("content", []))
        check("包自带工具：走命令通道（无快照时给出提示，而不是未知工具）",
              "还没有导出任何快照" in text4, text4[:200])

    print(f"\n=== 通过 {len(PASS)} 项，失败 {len(FAIL)} 项 ===")
    if FAIL:
        print("失败：")
        for name in FAIL:
            print("  -", name)
        print("\nMCP_TOOLS_TRIM FAIL")
        return 1
    print("MCP_TOOLS_TRIM PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
