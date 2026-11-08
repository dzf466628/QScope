# -*- coding: utf-8 -*-
# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""版本号一致性：VERSION 文件是唯一来源，csproj / 探针 / MCP 服务端都读它。

为什么要有这条测试：2026-11-03 之前三处各写各的——主壳 1.3.12、MCP 服务端 1.1.0、
探针 0.1.0。用户报 bug 时给的版本号和 MCP 客户端握手看到的版本对不上，等于没有版本号。
光把三处改成同一个数字没用，下次发版还会漂；所以这里把「不许写死」变成断言。
"""
import importlib.util
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
AGENT = os.path.join(ROOT, "agent")
sys.path.insert(0, AGENT)

_ok = 0
_bad = 0


def check(name: str, cond: bool, extra: str = "") -> None:
    global _ok, _bad
    if cond:
        _ok += 1
        print(f"[OK] {name}")
    else:
        _bad += 1
        print(f"[FAIL] {name}" + (f" —— {extra}" if extra else ""))


# ---- 1) VERSION 文件本身 ----
version_path = os.path.join(ROOT, "VERSION")
check("VERSION 文件存在于仓库根", os.path.isfile(version_path), version_path)
raw = ""
if os.path.isfile(version_path):
    with open(version_path, encoding="utf-8") as f:
        raw = f.read().strip()
check("VERSION 是纯数字 x.y.z（FileVersion 要四段，由 csproj 补 .0）",
      bool(re.fullmatch(r"\d+\.\d+\.\d+", raw)), f"实际：{raw!r}")

# ---- 2) 探针读到的版本 ----
import qscope_probe  # noqa: E402  （要先插 sys.path）

check("探针 __version__ 与 VERSION 一致",
      qscope_probe.__version__ == raw,
      f"探针={qscope_probe.__version__!r}，VERSION={raw!r}")

# ---- 3) MCP 服务端读到的版本 ----
mcp_path = os.path.join(AGENT, "mcp_server.py")
spec = importlib.util.spec_from_file_location("qscope_mcp_server_probe", mcp_path)
mcp = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mcp)   # 模块里只有常量与函数定义，main() 受 __main__ 保护
check("MCP 服务端 QSCOPE_VERSION 与 VERSION 一致",
      getattr(mcp, "QSCOPE_VERSION", None) == raw,
      f"MCP={getattr(mcp, 'QSCOPE_VERSION', None)!r}，VERSION={raw!r}")

# ---- 4) csproj 不许再写死版本号 ----
csproj_path = os.path.join(ROOT, "host", "QScope.Host", "QScope.Host.csproj")
with open(csproj_path, encoding="utf-8") as f:
    csproj = f.read()

check("csproj 的 <Version> 从 VERSION 文件读取",
      re.search(r"<Version>\s*\$\(\[System\.IO\.File\]::ReadAllText", csproj) is not None,
      "应为 $([System.IO.File]::ReadAllText(...VERSION...))")
check("csproj 里没有硬编码的 x.y.z 版本号",
      re.search(r"<Version>\s*\d+\.\d+\.\d+\s*</Version>", csproj) is None)
check("csproj 没有硬编码 FileVersion / AssemblyVersion",
      re.search(r"<(FileVersion|AssemblyVersion)>\s*\d", csproj) is None)

# ---- 5) 打包脚本不许绕过 VERSION ----
installer = os.path.join(ROOT, "build", "build_installer.ps1")
with open(installer, encoding="utf-8-sig") as f:
    ps = f.read()
check("build_installer.ps1 从 VERSION 读版本号",
      'Join-Path $Root "VERSION"' in ps,
      "应为 $versionFile = Join-Path $Root \"VERSION\"")
check("build_installer.ps1 不再去 csproj 里正则抓版本号",
      'Select-String -Pattern "<Version>' not in ps,
      "旧写法在 csproj 改成读文件后会直接抛「找不到 <Version>」")

print(f"\n=== 通过 {_ok} 项，失败 {_bad} 项 ===")
print("VERSION_CONSISTENCY " + ("PASS" if _bad == 0 else "FAIL"))
raise SystemExit(1 if _bad else 0)
