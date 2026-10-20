# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""Run the self-contained regression scripts with one command."""
from __future__ import annotations

import os
import subprocess
import sys
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
TESTS = sorted(Path(__file__).resolve().parent.glob("test_*.py"))


def main() -> int:
    env = os.environ.copy()
    env.setdefault("QT_QPA_PLATFORM", "offscreen")
    failed: list[str] = []
    for path in TESTS:
        print(f"=== {path.name} ===", flush=True)
        result = subprocess.run([sys.executable, str(path)], cwd=ROOT, env=env)
        if result.returncode != 0:
            failed.append(path.name)
    print(f"\nTOTAL={len(TESTS)} FAILED={len(failed)}")
    if failed:
        print("Failed: " + ", ".join(failed))
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
