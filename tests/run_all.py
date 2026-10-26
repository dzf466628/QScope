# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""Run the self-contained regression scripts with one command."""
from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
TESTS = sorted(Path(__file__).resolve().parent.glob("test_*.py"))

# 脚本打印的失败标记。\bFAIL\b 不会误命中 "FAILED=0"（FAIL 后面紧跟 E 不是词边界）。
_FAIL_WORD = re.compile(r"\bFAIL\b")


def main() -> int:
    env = os.environ.copy()
    env.setdefault("QT_QPA_PLATFORM", "offscreen")
    # 父子两端都钉成 utf-8：否则中文断言名在管道里会按 cp936 解，乱码后连 FAIL 都认不出
    env.setdefault("PYTHONIOENCODING", "utf-8")
    failed: list[str] = []
    for path in TESTS:
        print(f"=== {path.name} ===", flush=True)
        result = subprocess.run(
            [sys.executable, str(path)], cwd=ROOT, env=env,
            capture_output=True, text=True, encoding="utf-8", errors="replace",
        )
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
    print(f"\nTOTAL={len(TESTS)} FAILED={len(failed)}")
    if failed:
        print("Failed: " + ", ".join(failed))
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
