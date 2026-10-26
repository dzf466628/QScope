# -*- coding: utf-8 -*-
"""QScope 的 MCP 服务端（stdio，纯标准库）。

让 Claude Desktop / Cursor 这类客户端把 QScope 当成一组可调用的工具。
协议：MCP stdio —— 逐行读 JSON-RPC 2.0，逐行写响应；不监听端口。

数据来源：QScope 主壳在每次抓树后把快照写到 %TEMP%\\qscope-mcp\\tree.json
（文件协议，同 skill 家族 B/C 的口径），这里只读文件，不直连主壳进程。

工具（只读闭环）：
    get_tree   整棵树（可按 cls / 关键字过滤）
    get_node   按 id 或 objectName 精确取一个节点的全部属性
    get_meta   快照时间、窗口数、控件数

用法（写进 MCP 客户端配置）：
    {"mcpServers": {"qscope": {"command": "python",
                               "args": ["<QScope目录>\\agent\\mcp_server.py"]}}}
"""
from __future__ import annotations

import json
import os
import sys
from pathlib import Path

SNAPSHOT = Path(os.environ.get("TEMP", os.path.expanduser("~"))) / "qscope-mcp" / "tree.json"

# ---- 工具注册表：单一来源，tools/list 与文档都以它为准 ----
TOOLS = [
    {
        "name": "get_tree",
        "description": "读取 QScope 当前抓到的控件树/元素树。可选 cls 过滤类名、text 包含过滤文字。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "cls": {"type": "string", "description": "只保留该类名，如 QPushButton"},
                "text": {"type": "string", "description": "只保留标题包含该文字的节点"},
            },
        },
    },
    {
        "name": "get_node",
        "description": "按 id 或 objectName 精确取一个节点（含全部属性与源码位置）。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "id": {"type": "string"},
                "objectName": {"type": "string"},
            },
        },
    },
    {
        "name": "get_meta",
        "description": "快照元信息：抓取时间、窗口数、控件总数、来源工程。",
        "inputSchema": {"type": "object", "properties": {}},
    },
]


def _load_snapshot() -> dict | None:
    """读快照；文件不存在或已过脏（.tmp 残留）返回 None。"""
    try:
        return json.loads(SNAPSHOT.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def _walk(node: dict):
    yield node
    for kid in node.get("children") or []:
        yield from _walk(kid)


def _count(node: dict) -> int:
    return 1 + sum(_count(k) for k in node.get("children") or [])


def tool_get_tree(args: dict) -> str:
    snap = _load_snapshot()
    if not snap:
        return "QScope 还没有导出树快照。请打开 QScope → 打开一个工程 → 抓取一次元素树。"

    windows = snap.get("windows") or []
    out = []
    for win in windows:
        keep = []
        for n in _walk(win):
            if args.get("cls") and n.get("cls") != args["cls"]:
                continue
            if args.get("text") and args["text"] not in (n.get("name") or ""):
                continue
            keep.append(n)
        out.append({
            "window": win.get("windowTitle") or win.get("name"),
            "nodes": keep,
        })
    return json.dumps({"snapshotFile": str(SNAPSHOT), "windows": out}, ensure_ascii=False)


def tool_get_node(args: dict) -> str:
    snap = _load_snapshot()
    if not snap:
        return "QScope 还没有导出树快照。"
    node_id = args.get("id")
    obj_name = args.get("objectName")
    if not node_id and not obj_name:
        return "需要提供 id 或 objectName 之一。"
    for win in snap.get("windows") or []:
        for n in _walk(win):
            if node_id and n.get("id") == node_id:
                return json.dumps(n, ensure_ascii=False)
            if obj_name and n.get("objectName") == obj_name:
                return json.dumps(n, ensure_ascii=False)
    return "没找到该节点。注意：树刷新后 id 可能变化，建议先 get_tree 再取 id。"


def tool_get_meta(_args: dict) -> str:
    snap = _load_snapshot()
    if not snap:
        return "QScope 还没有导出树快照。"
    wins = snap.get("windows") or []
    total = sum(_count(w) for w in wins)
    return json.dumps({
        "reason": snap.get("reason"),
        "pid": snap.get("pid"),
        "workdir": snap.get("workdir"),
        "windows": len(wins),
        "nodes": total,
        "snapshotFile": str(SNAPSHOT),
    }, ensure_ascii=False)


HANDLERS = {
    "get_tree": tool_get_tree,
    "get_node": tool_get_node,
    "get_meta": tool_get_meta,
}


def _reply(msg_id: int | str, result: dict | str) -> None:
    """MCP 工具结果统一包成 content[0].text。"""
    if not isinstance(result, str):
        result = json.dumps(result, ensure_ascii=False)
    write(json.dumps({
        "jsonrpc": "2.0", "id": msg_id,
        "result": {"content": [{"type": "text", "text": result}]},
    }, ensure_ascii=False))


def write(text: str) -> None:
    sys.stdout.write(text + "\n")
    sys.stdout.flush()


def main() -> None:
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            req = json.loads(line)
        except ValueError:
            continue
        method = req.get("method", "")
        msg_id = req.get("id")

        if method == "initialize":
            write(json.dumps({
                "jsonrpc": "2.0", "id": msg_id,
                "result": {
                    "protocolVersion": "2024-11-05",
                    "capabilities": {"tools": {}},
                    "serverInfo": {"name": "qscope", "version": "1.1.0"},
                },
            }, ensure_ascii=False))
        elif method == "tools/list":
            write(json.dumps({
                "jsonrpc": "2.0", "id": msg_id,
                "result": {"tools": TOOLS},
            }, ensure_ascii=False))
        elif method == "tools/call":
            name = (req.get("params") or {}).get("name", "")
            args = (req.get("params") or {}).get("arguments") or {}
            handler = HANDLERS.get(name)
            if handler is None:
                write(json.dumps({
                    "jsonrpc": "2.0", "id": msg_id,
                    "error": {"code": -32601, "message": f"未知工具：{name}"},
                }, ensure_ascii=False))
            else:
                _reply(msg_id, handler(args))
        elif method == "ping":
            write(json.dumps({"jsonrpc": "2.0", "id": msg_id, "result": {}}))
        elif msg_id is not None:
            write(json.dumps({
                "jsonrpc": "2.0", "id": msg_id,
                "error": {"code": -32601, "message": f"未知方法：{method}"},
            }, ensure_ascii=False))


if __name__ == "__main__":
    main()
