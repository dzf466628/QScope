# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""设计系统库的完整性 + MCP 两个工具的行为（随包 83 个 DESIGN.md）。

守两件事：
1. 库与索引一致——index.json 里的每个 slug 都必须有 DESIGN.md，反之目录里的
   每个品牌都必须进索引（剔除名单除外）。库是外部素材，升级时最容易出现
   "索引指向不存在的文件"这种静默坏。
2. MCP 工具真的能读出来——handler 是纯函数（读文件 + 拼文本），可以直接调。
"""
from __future__ import annotations

import importlib.util
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent.parent   # tests/unit/ -> 仓库根
LIB = ROOT / "agent" / "design-md"
checks: dict[str, object] = {}

index_path = LIB / "index.json"
checks["索引存在"] = index_path.exists()
index = json.loads(index_path.read_text(encoding="utf-8")) if index_path.exists() else {}
items = index.get("items", [])
checks["条目数 83（84 目录剔 1 个博彩站）"] = len(items) == 83
checks["分类 10 个"] = len(index.get("categories", [])) == 10
checks["1win 已剔除"] = all(i["slug"] != "1win" for i in items)
checks["来源固定到 commit"] = index.get("source", {}).get("commit", "").startswith("3b60532")

# 索引 → 文件
missing = [i["slug"] for i in items if not (LIB / i["slug"] / "DESIGN.md").exists()]
checks["索引里每个品牌都有 DESIGN.md"] = not missing

# 目录 → 索引（反向：不能有孤儿目录）
in_index = {i["slug"] for i in items}
orphan = [d.name for d in LIB.iterdir()
          if d.is_dir() and d.name not in in_index and d.name != "1win"]
checks["目录里没有漏收录的品牌"] = not orphan

# token 质量：颜色必须都有 3 个；字体覆盖率 ≥ 85%（少数文档没有 fontFamily）
checks["每个品牌至少 3 个色值"] = all(len(i["colors"]) >= 3 for i in items)
font_ok = sum(1 for i in items if i["font"])
checks["字体覆盖率 ≥ 85%"] = font_ok >= int(len(items) * 0.85)
checks["Do's 覆盖率 ≥ 90%"] = sum(1 for i in items if i["dos"]) >= int(len(items) * 0.9)

# ---- MCP 两个 handler ----
spec = importlib.util.spec_from_file_location("mcp_server", ROOT / "agent" / "mcp_server.py")
mcp = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mcp)  # type: ignore[union-attr]

# 断言"清单与注册表一致"，而不是写死一个数字：写死 14 的话，每加一个工具都要改测试，
# 而真正会出事的是"声明了工具却没有处理函数"（客户端调用得到 -32601）。
checks["MCP 工具清单与注册表一致"] = {t["name"] for t in mcp.TOOLS} == set(mcp.HANDLERS)
checks["MCP 工具没被误删（≥14）"] = len(mcp.TOOLS) >= 14
checks["MCP 工具已注册"] = {"list_design_systems", "get_design_system"} <= set(mcp.HANDLERS)

listing = mcp.tool_list_design_systems({"category": "Developer Tools & IDEs"})
checks["list：分类过滤生效"] = "## Developer Tools & IDEs" in listing and "vercel" in listing
checks["list：不含其它分类"] = "## Automotive" not in listing
searched = mcp.tool_list_design_systems({"search": "stripe"})
checks["list：搜索过滤生效"] = "stripe" in searched and "vercel" not in searched

doc = mcp.tool_get_design_system({"name": "vercel"})
checks["get：返回完整文档"] = len(doc) > 5000 and "# Vercel（vercel）" in doc
checks["get：带来源与分类头"] = "3b60532" in doc and "Developer Tools & IDEs" in doc
try:
    mcp.tool_get_design_system({"name": "no-such-brand"})
    checks["get：未知品牌报错"] = False
except ValueError as exc:
    checks["get：未知品牌报错"] = "没有找到" in str(exc)

for k, v in checks.items():
    print(f"  {k}: {'OK' if v else 'FAIL'}")
ok = all(checks.values())
print("DESIGN_LIBRARY_TEST", "PASS" if ok else "FAIL")
raise SystemExit(0 if ok else 1)
