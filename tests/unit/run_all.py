# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""Run the self-contained regression scripts with one command."""
from __future__ import annotations

import os
import re
import subprocess
import sys
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent.parent   # tests/unit/run_all.py → 仓库根
TESTS = sorted(Path(__file__).resolve().parent.glob("test_*.py"))

# 脚本打印的失败标记。\bFAIL\b 不会误命中 "FAILED=0"（FAIL 后面紧跟 E 不是词边界）。
_FAIL_WORD = re.compile(r"\bFAIL\b")


def _run_one(env: dict, path: Path) -> tuple[str, subprocess.CompletedProcess]:
    result = subprocess.run(
        [sys.executable, str(path)], cwd=ROOT, env=env,
        capture_output=True, text=True, encoding="utf-8", errors="replace",
    )
    return path.name, result


def main() -> int:
    env = os.environ.copy()
    env.setdefault("QT_QPA_PLATFORM", "offscreen")
    # 父子两端都钉成 utf-8：否则中文断言名在管道里会按 cp936 解，乱码后连 FAIL 都认不出
    env.setdefault("PYTHONIOENCODING", "utf-8")

    # 并行 4 路：27 个测试是**相互独立的进程**（tempfile 各用各的目录、Qt 各起各的
    # offscreen 实例），瓶颈是每个进程冷启动 import PyQt6 的 1~2 秒——I/O 等待型，
    # 线程池并发子进程正好吃掉它。
    # 计时敏感的（e2e_injection / smoke_windows）不在这里——它们不是 test_*.py。
    started = time.monotonic()
    with ThreadPoolExecutor(max_workers=4) as pool:
        results = dict(pool.map(lambda p: _run_one(env, p), TESTS))
    elapsed = time.monotonic() - started

    failed: list[str] = []
    for path in TESTS:   # 按固定顺序输出，保持可读
        result = results[path.name]
        print(f"=== {path.name} ===")
        sys.stdout.write(result.stdout)
        sys.stderr.write(result.stderr)

        # 判定有两条：退出码非零，**或者**输出里明确打了 FAIL。
        #
        # 为什么不能只看退出码：历史上有 4 个脚本（test_set / test_undo /
        # test_richtext / test_custom_text）只 print("... FAIL") 而没有
        # raise SystemExit，于是断言红了 returncode 仍是 0，run_all 报"全过"。
        # 这和 OPT-006 记下的事故同源：**断言写进代码 ≠ 行为被守住**。
        # 这一道兜底让"新脚本忘了写退出码"也拦得住，不只是修那 4 个文件。
        said_fail = _FAIL_WORD.search(result.stdout) is not None
        if result.returncode != 0 or said_fail:
            failed.append(path.name)
            if said_fail and result.returncode == 0:
                print(f"  !! {path.name} 打了 FAIL 但退出码是 0（脚本缺 raise SystemExit）")
    print(f"\nTOTAL={len(TESTS)} FAILED={len(failed)}  ({elapsed:.1f}s, 并行 4 路)")
    if failed:
        print("Failed: " + ", ".join(failed))
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
