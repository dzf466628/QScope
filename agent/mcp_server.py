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

try:
    # 版本号与主壳同源（仓库根 / 发布目录的 VERSION 文件，csproj 也读它）。
    # 探针已随 PyQt 包发布，host 的 agent/ 里不再有 qscope_probe，所以这里不能只靠导入。
    from qscope_probe import __version__ as QSCOPE_VERSION
except Exception:
    try:
        QSCOPE_VERSION = (Path(__file__).resolve().parent.parent / "VERSION").read_text(
            encoding="utf-8").strip() or "0.0.0-dev"
    except Exception:  # 单独拷走 mcp_server.py 时也能跑，只是版本号退化
        QSCOPE_VERSION = "0.0.0-dev"

SNAPSHOT = Path(os.environ.get("TEMP", os.path.expanduser("~"))) / "qscope-mcp" / "tree.json"
# 安卓界面快照：宿主抓一次 uiautomator dump 后落一份扁平节点表，这里只读。
ANDROID_SNAPSHOT = SNAPSHOT.parent / "android.json"

# ---- 功能包感知：哪些工具随包出现 ----
# 主壳从 plugins/<id>/arch.json 加载架构；服务端与主壳同目录，直接读同一份清单，
# 不另外维护"装了哪些包"的状态（两份状态必然漂）。
# 测试/便携布局可以用 QSCOPE_PLUGINS_DIR 指定别的目录。
ROOT_DIR = Path(__file__).resolve().parent.parent


def _plugins_dir() -> Path:
    """插件目录：环境变量优先；其次服务端同级的 plugins/；最后当前目录的 plugins/。

    单独拷走 `mcp_server.py` 时前两者都不存在，此时按"没装任何包"处理——
    基础工具仍可用，只是 android_* 不出现（比崩掉或误报可用更合理）。
    """
    override = os.environ.get("QSCOPE_PLUGINS_DIR")
    if override:
        return Path(override)
    for candidate in (ROOT_DIR / "plugins", Path.cwd() / "plugins"):
        if candidate.is_dir():
            return candidate
    return ROOT_DIR / "plugins"


PLUGINS_DIR = _plugins_dir()

# 工具 → 依赖的功能包 id。没登记的工具始终可用（PyQt 探针是主壳基础能力）。
TOOL_REQUIRES = {
    "android_grab": "qscope.arch.android",
    "get_android_tree": "qscope.arch.android",
}


def installed_arch_ids() -> set[str]:
    """扫 plugins/*/arch.json 的 id。读不到就当没装——工具少一个比服务端崩了强。"""
    ids: set[str] = set()
    try:
        for manifest in PLUGINS_DIR.glob("*/arch.json"):
            try:
                data = json.loads(manifest.read_text(encoding="utf-8-sig"))
                pid = data.get("id")
                if isinstance(pid, str) and pid:
                    ids.add(pid)
            except (OSError, ValueError):
                continue
    except OSError:
        pass
    return ids


def pack_tool_defs() -> list[dict]:
    """扫 plugins/*/mcp.json 的工具声明：包自带工具的**唯一来源**。"""
    tools: list[dict] = []
    seen: set[str] = set()
    try:
        for manifest in PLUGINS_DIR.glob("*/mcp.json"):
            try:
                data = json.loads(manifest.read_text(encoding="utf-8-sig"))
            except (OSError, ValueError):
                continue
            for tool in data.get("tools") or []:
                name = tool.get("name") if isinstance(tool, dict) else None
                if isinstance(name, str) and name and name not in seen:
                    seen.add(name)
                    tools.append(tool)
    except OSError:
        pass
    return tools


def available_tools() -> list[dict]:
    """内置工具（按已安装包过滤）+ 包自带工具。"""
    ids = installed_arch_ids()
    tools = [t for t in TOOLS
             if TOOL_REQUIRES.get(t["name"]) is None or TOOL_REQUIRES.get(t["name"]) in ids]
    names = {t["name"] for t in tools}
    for tool in pack_tool_defs():
        if tool["name"] not in names:
            tools.append(tool)
            names.add(tool["name"])
    return tools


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
    {
        "name": "list_design_systems",
        "description": "列出随包的设计系统库（83 个知名产品的 DESIGN.md：Apple/Stripe/Linear/"
                       "Vercel 等，10 个分类）。用于'把界面做成某种风格'前先挑风格。"
                       "返回分类 + 每个品牌的 slug、一句话风格、主色。选定后用 "
                       "get_design_system 取该品牌的完整设计规则。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "category": {"type": "string",
                             "description": "只列该分类（如 'Developer Tools & IDEs'）；缺省列全部"},
                "search": {"type": "string", "description": "按品牌名或风格词过滤"},
            },
        },
    },
    {
        "name": "get_design_system",
        "description": "取一个品牌的完整 DESIGN.md（设计令牌 + 组件样式 + 布局原则 + "
                       "Do's & Don'ts + Agent 提示指南；文档较长，约 10-40KB）。"
                       "拿到后按它的规则改界面："
                       "先用 get_tree 找节点，再用 set_property 逐项改；"
                       "遵守其中的 Do's & Don'ts，不要只抄颜色。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "name": {"type": "string",
                         "description": "品牌 slug 或名称，如 linear / linear.app / Stripe"},
            },
            "required": ["name"],
        },
    },
    {
        "name": "android_grab",
        "description": "抓一次安卓设备的当前屏幕界面（让 QScope 宿主跑 uiautomator dump 并落快照）。"
                       "每次要看最新界面时先调它，再用 get_android_tree 读。"
                       "抓取由宿主执行，一般 1~2 秒；期间 QScope 界面会短暂停顿。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "serial": {"type": "string",
                           "description": "设备序列号（USB 形如 R58M12ABCDE，无线形如 192.168.0.5:41234）。"
                                          "只有一台设备时留空即可"},
                "package": {"type": "string", "description": "被测应用包名，仅用于标注，可留空"},
            },
        },
    },
    {
        "name": "get_android_tree",
        "description": "读安卓界面树（只读）。返回缩进树形文本，每个节点带类名、resource-id、文字、"
                       "尺寸与可点状态。注意：这是无障碍树，没有字号/颜色/padding——"
                       "想改样式只能改布局 XML 并重新构建，不能运行时改。",
        "inputSchema": {
            "type": "object",
            "properties": {
                "filter": {"type": "string",
                           "description": "按类名 / resource-id / 文字 / content-desc 过滤（大小写不敏感）"},
                "clickable_only": {"type": "boolean", "description": "只看可点控件"},
                "limit": {"type": "integer", "description": "最多返回多少行，默认 120，上限 400"},
            },
        },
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
    # 安卓模式下可能只有 android.json（用户没打开过 PyQt 工程），
    # 令牌是同一份，从那边取即可——否则安卓工具会被误判成"上一会话的残留"。
    android = _load_android()
    if isinstance(android, dict):
        return str(android.get("token") or "")
    return ""


def _send_command(tool: str, args: dict) -> str:
    """写回类工具：命令文件 + 轮询结果文件（主壳 1 秒一轮，最多等 15 秒）。

    15 秒的来历：android_tree 要跑 uiautomator dump（宿主侧超时 10 秒），
    加上轮询间隔最多 1 秒，最坏 11 秒——原来只等 12 秒只剩 1 秒余量，
    慢一点的机器就会"其实成功了但 AI 收到超时"。
    """
    if not SNAPSHOT.exists() and not ANDROID_SNAPSHOT.exists():
        return "QScope 还没有导出任何快照——先打开工程抓一次元素树，或用安卓模式抓一次界面。"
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
    for _ in range(75):
        if result_file.exists():
            try:
                return json.loads(result_file.read_text(encoding="utf-8")).get("result", "")
            finally:
                result_file.unlink(missing_ok=True)
        time.sleep(0.2)
    return "超时：主壳 15 秒内没有响应。请确认 QScope 正在运行、MCP 开关已打开、且已打开一个工程。"


def tool_screenshot(args: dict) -> dict | str:
    result = _send_command("screenshot", args)
    if result.endswith(".png") and os.path.exists(result):
        import base64
        with open(result, "rb") as f:
            return {"__image__": base64.b64encode(f.read()).decode()}
    return result


def _find_design_lib() -> Path:
    """设计库位置：可选资源包 plugins/*/design-md 优先，退回 agent/design-md。"""
    root = Path(__file__).resolve().parent.parent
    for candidate in sorted((root / "plugins").glob("*/design-md/index.json")):
        return candidate.parent
    return Path(__file__).resolve().parent / "design-md"


DESIGN_LIB = _find_design_lib()


def _design_index() -> dict:
    path = DESIGN_LIB / "index.json"
    if not path.exists():
        raise RuntimeError("设计库未安装（index.json 不存在）——可在「支持的架构」安装设计库资源包")
    return json.loads(path.read_text(encoding="utf-8"))


def tool_list_design_systems(args: dict) -> str:
    """按分类列出设计系统（紧凑文本，不炸上下文）。"""
    index = _design_index()
    cat = (args.get("category") or "").strip()
    search = (args.get("search") or "").strip().lower()
    lines: list[str] = []
    current = ""
    shown = 0
    for item in index["items"]:
        if cat and item["category"] != cat:
            continue
        if search and search not in item["name"].lower() \
                and search not in item["tagline"].lower() \
                and search not in item["slug"].lower():
            continue
        if item["category"] != current:
            current = item["category"]
            lines.append(f"\n## {current}")
        colors = " ".join(item["colors"][:3]) or "—"
        lines.append(f"- {item['slug']}（{item['name']}）— {item['tagline']}　[{colors}]")
        shown += 1
    src = index["source"]
    head = (f"设计系统库：{shown} 个（共 {len(index['items'])} 个，" 
            f"来源 {src['repo']} @ {src['commit'][:7]}，{src['license']}）")
    tail = "\n\n用 get_design_system(name='<slug>') 取完整规则。"
    return head + "\n" + "\n".join(lines) + tail


def tool_get_design_system(args: dict) -> str:
    """取一个品牌的 DESIGN.md 全文。"""
    index = _design_index()
    raw = (args.get("name") or "").strip()
    if not raw:
        raise ValueError("name 不能为空：传品牌 slug 或名称，如 linear")
    key = raw.lower()
    hit = next((x for x in index["items"]
                if x["slug"].lower() == key or x["name"].lower() == key), None)
    if hit is None:
        hit = next((x for x in index["items"]
                    if key in x["slug"].lower() or key in x["name"].lower()), None)
    if hit is None:
        names = "、".join(x["slug"] for x in index["items"][:12])
        raise ValueError(f"没有找到「{raw}」。可用 slug 例如：{names}……"
                         "（完整清单用 list_design_systems）")
    md = DESIGN_LIB / hit["slug"] / "DESIGN.md"
    if not md.exists():
        raise RuntimeError(f"设计文档缺失：{hit['slug']}/DESIGN.md")
    src = index["source"]
    head = (f"# {hit['name']}（{hit['slug']}）\n"
            f"> 分类：{hit['category']}　一句话风格：{hit['tagline']}\n"
            f"> 来源：{src['repo']} @ {src['commit'][:7]}（{src['license']}）\n\n")
    return head + md.read_text(encoding="utf-8", errors="replace")


def _load_android() -> dict | None:
    """读安卓快照；不存在或坏掉都返回 None（由工具层给出可执行的下一步）。"""
    try:
        return json.loads(ANDROID_SNAPSHOT.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def tool_get_android_tree(args: dict) -> str:
    """读安卓界面快照：扁平节点表 + parent 指针，按缩进还原成树形文本。

    为什么扁平存储：AI 按 id 引用节点比在嵌套 JSON 里逐层下钻省 token，
    也方便过滤后仍保留层级感（缩进由 id 里斜杠数量算出来）。
    """
    snap = _load_android()
    if not isinstance(snap, dict):
        return ("还没有安卓界面快照。调用 android_grab 让宿主抓一次当前屏幕，"
                "或让用户在 QScope 的「连接 Android 设备」里点「抓取界面」。")

    nodes = snap.get("nodes") or []
    if not nodes:
        return "快照里没有节点：屏幕可能是空的，或这台设备的 ROM 限制了 uiautomator。"

    keyword = str(args.get("filter") or "").strip().lower()
    clickable_only = bool(args.get("clickable_only"))
    try:
        limit = max(1, min(int(args.get("limit") or 120), 400))
    except (TypeError, ValueError):
        limit = 120

    def matches(node: dict) -> bool:
        if clickable_only and not node.get("clickable"):
            return False
        if not keyword:
            return True
        hay = " ".join(str(node.get(k) or "") for k in ("cls", "text", "resourceId", "desc")).lower()
        return keyword in hay

    lines: list[str] = []
    shown = 0
    for node in nodes:
        if shown >= limit:
            break
        if not matches(node):
            continue
        depth = str(node.get("id") or "").count("/")
        label = str(node.get("cls") or "?")
        if node.get("resourceId"):
            label += " #" + str(node["resourceId"])
        if node.get("text"):
            label += f" “{node['text']}”"
        elif node.get("desc"):
            label += f" [{node['desc']}]"
        if node.get("size"):
            label += " " + str(node["size"])
        flags = []
        if node.get("clickable"):
            flags.append("可点")
        if not node.get("enabled", True):
            flags.append("禁用")
        if node.get("scrollable"):
            flags.append("可滚动")
        if flags:
            label += " · " + "/".join(flags)
        lines.append("  " * depth + "- " + label)
        shown += 1

    header = (f"设备 {snap.get('serial') or '默认'} · {snap.get('nodeCount')} 个节点 · "
              f"抓取于 {snap.get('exportedAt')}")
    if keyword or clickable_only:
        header += f"（过滤：{keyword or '仅可点'}，命中 {shown} 条）"
    elif shown < int(snap.get("nodeCount") or shown):
        header += f"（只显示前 {shown} 条，limit 可调）"
    return header + "\n" + "\n".join(lines)


def tool_android_grab(args: dict) -> str:
    """让宿主（有 adb 路径和设备上下文的一方）抓一次当前屏幕并落快照。"""
    payload: dict = {}
    if args.get("serial"):
        payload["serial"] = str(args["serial"])
    if args.get("package"):
        payload["package"] = str(args["package"])
    return _send_command("android_tree", payload)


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
    "list_design_systems": tool_list_design_systems,
    "get_design_system": tool_get_design_system,
    "get_android_tree": tool_get_android_tree,
    "android_grab": tool_android_grab,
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
                    "serverInfo": {"name": "qscope", "version": QSCOPE_VERSION},
                    "instructions": INSTRUCTIONS,
                },
            }, ensure_ascii=False))
        elif method == "tools/list":
            write(json.dumps({
                "jsonrpc": "2.0", "id": msg_id,
                "result": {"tools": available_tools()},
            }, ensure_ascii=False))
        elif method == "tools/call":
            params = req.get("params") or {}
            name = params.get("name", "")
            args = params.get("arguments") or {}
            handler = HANDLERS.get(name)
            required = TOOL_REQUIRES.get(name)
            if required is not None and required not in installed_arch_ids():
                _reply_error(msg_id,
                             f"工具 {name} 需要功能包 {required}，当前未安装。"
                             "可在 QScope「工具 → 支持的架构…」安装后重启 QScope 与 MCP 客户端。")
                continue
            if handler is None:
                # 包自带工具：声明在包的 mcp.json 里，执行走同一条命令通道，
                # 由主壳转给实现 IMcpCommandHandler 的包。
                if any(t.get("name") == name for t in pack_tool_defs()):
                    try:
                        _reply(msg_id, _send_command(name, args))
                    except Exception as ex:  # noqa: BLE001
                        _reply_error(msg_id, f"工具执行异常：{ex!r}")
                    continue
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
