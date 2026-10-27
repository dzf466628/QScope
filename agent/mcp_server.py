# -*- coding: utf-8 -*-
"""QScope 的 MCP 服务端（stdio，纯标准库）。

让 Claude Desktop / Cursor 这类客户端把 QScope 当成一组可调用的工具。
协议：MCP stdio —— 逐行读 JSON-RPC 2.0，逐行写响应；不监听端口。

数据来源：QScope 主壳在每次抓树后把快照写到 %TEMP%\\qscope-mcp\\tree.json
（文件协议，同 skill 家族 B/C 的口径），这里只读文件，不直连主壳进程。
写回类工具走反向通道：命令写进 commands\\cmd-*.json，主壳 1 秒一轮取走执行，
结果写回 result-*.json。命令必须带快照里的会话令牌，否则主壳拒绝执行
（防"随便哪个本机程序丢个 JSON 就能让 QScope 停掉目标程序"）。

工具（只读闭环）：
    get_tree   整棵树。默认返回**摘要**（depth=2、最多 80 个节点），full=true 才全量
    get_node   按 id 或 objectName 精确取一个节点的全部属性
    get_meta   快照元信息（含 exportedAt，可判断快照新旧）

设计上两条硬规矩：
    1. 任何 handler 抛异常都必须转成 result.isError=true 的人话返回——
       stdio 服务端崩了，客户端会认为这个工具彻底坏了（实测踩过）。
    2. get_tree 默认给摘要而不是全量 JSON——六百个节点的树直接塞给 AI
       是在炸客户端的上下文，先看摘要再精确取，才是正常用法。
"""
from __future__ import annotations

import json
import os
import sys
import time
import uuid
from datetime import datetime
from pathlib import Path

SNAPSHOT = Path(os.environ.get("TEMP", os.path.expanduser("~"))) / "qscope-mcp" / "tree.json"

INSTRUCTIONS = (
    "这是 QScope（界面探测器）：它能把运行中的 PyQt 程序 / 网页的控件树读出来。"
    "使用流程：①让用户在 QScope 里打开工程并抓一次元素树；"
    "②get_meta 看 exportedAt 判断快照新旧；③get_tree 浏览结构（默认是摘要，别急着 full=true）；"
    "④get_node 取某个控件的详情。注意：节点 id 在每次抓树后都可能变化，"
    "改属性（set_property）前先用最新的 get_tree 确认 id。"
)

# ---- 工具注册表：单一来源，tools/list 与文档都以它为准 ----
TOOLS = [
    {
        "name": "get_tree",
        "description": "读取控件树/元素树。默认返回摘要（depth=2、最多 80 个节点，树形文本），"
                       "full=true 才返回全量 JSON。先用摘要浏览，再按需深入。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "cls": {"type": "string", "description": "只保留该类名，如 QPushButton"},
                "text": {"type": "string", "description": "只保留标题包含该文字的节点"},
                "depth": {"type": "integer", "description": "展开层级，默认 2"},
                "limit": {"type": "integer", "description": "最多返回的节点数，默认 80"},
                "full": {"type": "boolean", "description": "true = 返回全量 JSON（节点很多时会很长）"},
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
        "description": "快照元信息：exportedAt（导出时间）、窗口数、控件总数、来源工程。",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "set_property",
        "description": "改一个控件的属性（仅 PyQt 模式，走实时修改通道；改动会记入 QScope 的改动历史，源码回写仍需在 QScope 里确认）。参数：nodeId / prop / value。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "nodeId": {"type": "string", "description": "get_tree 返回的节点 id，如 q2"},
                "prop": {"type": "string", "description": "属性名，如 text / fontSize / fg"},
                "value": {"type": "string", "description": "新值（字符串）"},
            },
            "required": ["nodeId", "prop", "value"],
        },
    },
    {
        "name": "screenshot",
        "description": "对某个控件截屏（PNG，仅 PyQt 模式）。返回图片。nodeId 可选，缺省截当前选中的控件。",
        "inputSchema": {
            "type": "object",
            "properties": {"nodeId": {"type": "string", "description": "get_tree 里的节点 id"}},
        },
    },
    {
        "name": "find_nodes",
        "description": "按类名 / 标题文字 / objectName 搜索节点，返回匹配列表（id + 源码位置）。四个条件至少给一个。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "cls": {"type": "string"},
                "text": {"type": "string"},
                "objectName": {"type": "string"},
                "limit": {"type": "integer"},
            },
        },
    },
    {
        "name": "undo",
        "description": "让 QScope 撤销上一条改动（界面层）。",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "reload",
        "description": "重新抓取元素树（PyQt）/ 刷新网页（网页模式）。",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "start_app",
        "description": "让 QScope 启动并注入目标程序（PyQt 模式）。",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "stop_app",
        "description": "让 QScope 停止目标程序。",
        "inputSchema": {"type": "object", "properties": {}},
    },
    {
        "name": "open_in_editor",
        "description": "在 VSCode 中打开某个节点的源码位置。参数：nodeId。",
        "inputSchema": {
            "type": "object",
            "properties": {"nodeId": {"type": "string"}},
        },
    },
    {
        "name": "save_patch",
        "description": "触发 QScope 的保存流程，把累积改动回写源码。PyQt 模式需先在 QScope 里选中一个控件；网页模式直接生效。如弹出确认窗，需要用户在 QScope 里点确认。",
        "inputSchema": {"type": "object", "properties": {}},
    },
]


def _exported_at() -> str:
    """快照文件的修改时间——AI 判断新旧唯一的依据。"""
    try:
        return datetime.fromtimestamp(SNAPSHOT.stat().st_mtime).strftime("%Y-%m-%d %H:%M:%S")
    except OSError:
        return ""


def _load_snapshot() -> dict | None:
    try:
        return json.loads(SNAPSHOT.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def _walk(node: dict):
    if not isinstance(node, dict):
        return
    yield node
    for kid in node.get("children") or []:
        yield from _walk(kid)


def _count(node: dict) -> int:
    if not isinstance(node, dict):
        return 0
    return 1 + sum(_count(k) for k in node.get("children") or [])


def _render_summary(windows, depth: int, limit: int,
                    cls: str | None = None, text: str | None = None) -> str:
    """树形文本摘要：AI 看结构用的，比全量 JSON 省一个数量级的上下文。"""
    if not isinstance(windows, list):
        return ("快照结构异常（windows 不是列表）。建议让用户重新抓一次元素树；"
                f"快照时间 {_exported_at()}")
    lines: list[str] = []
    total = 0
    filtered = 0
    truncated = False

    for win in windows:
        if not isinstance(win, dict):
            continue
        # 过滤模式下子节点计数也按过滤后的来，否则"子节点 N"会误导
        matched = [n for n in _walk(win)
                   if isinstance(n, dict)
                   and (not cls or n.get("cls") == cls)
                   and (not text or text in (n.get("name") or ""))]
        if cls or text:
            filtered = max(filtered, len(matched) - 1)
        kids = _count(win) - 1 if not (cls or text) else max(0, len(matched) - 1)
        lines.append(f"[窗口] {win.get('name') or win.get('windowTitle') or '?'} "
                     f"({win.get('id')}, {win.get('cls')}) — 匹配 {kids} 个节点"
                     if (cls or text) else
                     f"[窗口] {win.get('name') or win.get('windowTitle') or '?'} "
                     f"({win.get('id')}, {win.get('cls')}) — 子节点 {kids}")

        def render(node: dict, level: int) -> None:
            nonlocal total, truncated
            for kid in node.get("children") or []:
                if not isinstance(kid, dict):
                    continue
                if cls and kid.get("cls") != cls:
                    continue
                if text and text not in (kid.get("name") or ""):
                    continue
                if total >= limit:
                    truncated = True
                    return
                if level <= depth:
                    name = (kid.get("name") or "").strip()
                    obj = kid.get("objectName") or ""
                    item = "数据项 " if kid.get("isItem") else ""
                    extra = f" objectName={obj}" if obj else ""
                    lines.append("  " * level + f"├ {item}{kid.get('cls')} {name}"
                                 f" ({kid.get('id')}){extra}")
                    total += 1
                    render(kid, level + 1)

        render(win, 1)

    lines.append(f"— 共显示 {total} 个节点")
    if (cls or text) and not truncated:
        lines.append(f"— 匹配 {filtered + total} 个，超出部分可用 get_node 精确取")
    if truncated:
        lines.append("— ⚠ 超过 limit，已截断。可用 cls/text 过滤缩小范围，"
                     "或 get_node 精确取，或 full=true 强制全量")
    return "\n".join(lines)


def tool_get_tree(args: dict) -> str:
    snap = _load_snapshot()
    if not snap:
        return "QScope 还没有导出树快照。请让用户：打开 QScope → 打开一个工程 → 抓一次元素树。"
    windows = snap.get("windows") or []

    if args.get("full"):
        return json.dumps({"exportedAt": _exported_at(), "windows": windows}, ensure_ascii=False)

    depth = int(args.get("depth") or 2)
    limit = int(args.get("limit") or 80)
    return _render_summary(windows, depth, limit, args.get("cls"), args.get("text"))


def tool_get_node(args: dict) -> str:
    snap = _load_snapshot()
    if not snap:
        return "QScope 还没有导出树快照。"
    node_id = str(args.get("id")) if args.get("id") is not None else None
    obj_name = str(args.get("objectName")) if args.get("objectName") is not None else None
    if not node_id and not obj_name:
        return "需要提供 id 或 objectName 之一。"
    for win in snap.get("windows") or []:
        for n in _walk(win):
            if node_id and n.get("id") == node_id:
                return json.dumps(n, ensure_ascii=False)
            if obj_name and n.get("objectName") == obj_name:
                return json.dumps(n, ensure_ascii=False)
    return ("没找到该节点。注意：树刷新后 id 可能变化，建议先 get_tree 取最新 id。"
            + (f" 快照时间 {_exported_at()}" if _exported_at() else ""))


def tool_get_meta(_args: dict) -> str:
    snap = _load_snapshot()
    if not snap:
        return "QScope 还没有导出树快照。请让用户：打开 QScope → 打开一个工程 → 抓一次元素树。"
    wins = snap.get("windows") or []
    total = sum(_count(w) for w in wins)
    return json.dumps({
        "exportedAt": _exported_at(),
        "mode": snap.get("mode"),
        "reason": snap.get("reason"),
        "pid": snap.get("pid"),
        "workdir": snap.get("workdir"),
        "windows": len(wins),
        "nodes": total,
        "snapshotFile": str(SNAPSHOT),
    }, ensure_ascii=False)


def tool_set_property(args: dict) -> str:
    return _send_command("set_property", args)


def tool_save_patch(args: dict) -> str:
    return _send_command("save_patch", args)


def _snapshot_token() -> str:
    """从快照里取当前 QScope 会话的令牌。

    命令目录（%TEMP%\\qscope-mcp\\commands）是本机任何进程都能写的，只靠"文件出现
    就执行"的话，别的程序丢一个 JSON 进来就能让 QScope 停掉用户正在跑的目标程序
    （未保存的数据直接没了）。令牌把它抬到"得知道本次会话的令牌"。

    说清楚它挡不住什么：本机进程只要能读 tree.json 就能读到令牌——这是文件协议的
    固有上限。真正的安全边界是 save_patch 的确认弹窗（写源码必须人手点一次）。
    """
    snap = _load_snapshot()
    if isinstance(snap, dict):
        return str(snap.get("token") or "")
    return ""


def _send_command(tool: str, args: dict) -> str:
    """写回类工具：命令文件 + 轮询结果文件（主壳 1 秒一轮，最多等 12 秒）。"""
    if not SNAPSHOT.exists():
        return "QScope 还没有导出树快照——先让用户打开工程并抓一次元素树。"
    token = _snapshot_token()
    if not token:
        return ("快照里没有会话令牌：这个 QScope 版本太旧或快照已损坏。"
                "请重启 QScope（用与 agent/mcp_server.py 同一次发布里的版本）后重新抓树。")
    cmd_dir = SNAPSHOT.parent / "commands"
    cmd_dir.mkdir(exist_ok=True)
    cid = uuid.uuid4().hex
    (cmd_dir / f"cmd-{cid}.json").write_text(
        json.dumps({"id": cid, "tool": tool, "token": token, "args": args}, ensure_ascii=False),
        encoding="utf-8")
    result_file = cmd_dir / f"result-{cid}.json"
    for _ in range(60):
        if result_file.exists():
            try:
                return json.loads(result_file.read_text(encoding="utf-8")).get("result", "")
            finally:
                result_file.unlink(missing_ok=True)
        time.sleep(0.2)
    return "超时：主壳 12 秒内没有响应。请确认 QScope 正在运行、MCP 开关已打开、且已打开一个工程。"


def tool_screenshot(args: dict) -> dict | str:
    result = _send_command("screenshot", args)
    if result.endswith(".png") and os.path.exists(result):
        import base64
        with open(result, "rb") as f:
            return {"__image__": base64.b64encode(f.read()).decode()}
    return result


HANDLERS = {
    "get_tree": tool_get_tree,
    "get_node": tool_get_node,
    "get_meta": tool_get_meta,
    "set_property": tool_set_property,
    "save_patch": tool_save_patch,
    "screenshot": tool_screenshot,
    "find_nodes": lambda a: _send_command("find_nodes", a),
    "undo": lambda a: _send_command("undo", a),
    "reload": lambda a: _send_command("reload", a),
    "start_app": lambda a: _send_command("start_app", a),
    "stop_app": lambda a: _send_command("stop_app", a),
    "open_in_editor": lambda a: _send_command("open_in_editor", a),
}


def _reply(msg_id: int | str, result: dict | str) -> None:
    """工具结果：字符串走 text；dict 带 __image__ 走 image content（base64 PNG）。"""
    if isinstance(result, dict) and "__image__" in result:
        write(json.dumps({
            "jsonrpc": "2.0", "id": msg_id,
            "result": {"content": [{"type": "image", "data": result["__image__"],
                                     "mimeType": "image/png"}]},
        }, ensure_ascii=False))
        return
    if not isinstance(result, str):
        result = json.dumps(result, ensure_ascii=False)
    write(json.dumps({
        "jsonrpc": "2.0", "id": msg_id,
        "result": {"content": [{"type": "text", "text": result}]},
    }, ensure_ascii=False))


def _reply_error(msg_id: int | str, text: str) -> None:
    """工具执行出错按 MCP 规范走 result.isError——JSON-RPC error 是给协议层错误的。"""
    write(json.dumps({
        "jsonrpc": "2.0", "id": msg_id,
        "result": {"content": [{"type": "text", "text": text}], "isError": True},
    }, ensure_ascii=False))


def write(text: str) -> None:
    sys.stdout.write(text + "\n")
    sys.stdout.flush()


def main() -> None:
    # Windows 管道默认编码可能是 GBK：中文工具描述/树摘要会直接 UnicodeEncodeError。
    # MCP stdio 约定 UTF-8，显式重配，绝不依赖运行环境的默认值。
    for stream in (sys.stdout, sys.stdin):
        try:
            stream.reconfigure(encoding="utf-8")
        except (AttributeError, OSError):
            pass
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
                    "instructions": INSTRUCTIONS,
                },
            }, ensure_ascii=False))
        elif method == "tools/list":
            write(json.dumps({
                "jsonrpc": "2.0", "id": msg_id,
                "result": {"tools": TOOLS},
            }, ensure_ascii=False))
        elif method == "tools/call":
            params = req.get("params") or {}
            name = params.get("name", "")
            args = params.get("arguments") or {}
            handler = HANDLERS.get(name)
            if handler is None:
                write(json.dumps({
                    "jsonrpc": "2.0", "id": msg_id,
                    "error": {"code": -32601, "message": f"未知工具：{name}"},
                }, ensure_ascii=False))
            else:
                # 快照结构不可信（用户侧文件），handler 抛异常必须接住转 isError——
                # 这里崩了整条 stdio 就断了，客户端会把 QScope 标记成坏掉的 server
                try:
                    _reply(msg_id, handler(args))
                except Exception as ex:  # noqa: BLE001
                    _reply_error(msg_id, f"快照读取异常：{ex!r}。建议重新抓一次元素树。")
        elif method == "ping":
            write(json.dumps({"jsonrpc": "2.0", "id": msg_id, "result": {}}))
        elif msg_id is not None:
            write(json.dumps({
                "jsonrpc": "2.0", "id": msg_id,
                "error": {"code": -32601, "message": f"未知方法：{method}"},
            }, ensure_ascii=False))


if __name__ == "__main__":
    main()
