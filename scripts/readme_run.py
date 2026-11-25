"""Выполняет сценарий из README на живом стенде: блоки ```bash под меткой <!-- run expect="…" --> (J6-R4).

    python scripts/readme_run.py [--readme README.md]

Стенд — на http://localhost:8088 (другой — API_URL) с чистыми демо-данными (README проверяют после «Сбросить данные»).
expect — строки через « | », которые должны появиться в выводе по порядку. Нужны bash, curl, python3.
"""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path

BLOCK = re.compile(r"<!-- run expect=\"([^\"]*)\" -->\n+```bash\n(.*?)^```", re.S | re.M)


# verifies: J6-R4
def main() -> int:
    readme = Path(sys.argv[sys.argv.index("--readme") + 1]) if "--readme" in sys.argv else Path(__file__).resolve().parent.parent / "README.md"
    blocks = BLOCK.findall(readme.read_text(encoding="utf-8"))
    if not blocks:
        print("В README нет блоков с меткой run")
        return 1
    for expect, script in blocks:
        script = script.replace("http://localhost:8088", os.environ.get("API_URL", "http://localhost:8088"))
        done = subprocess.run(["bash", "-euo", "pipefail", "-c", script], capture_output=True, text=True)
        print(done.stdout, done.stderr, sep="")
        if done.returncode:
            print(f"Код возврата {done.returncode}")
            return 1
        position = 0
        for want in expect.split(" | "):
            found = done.stdout.find(want, position)
            if found < 0:
                print(f"В выводе нет «{want}» (по порядку)")
                return 1
            position = found + len(want)
    print(f"Блоков выполнено: {len(blocks)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
