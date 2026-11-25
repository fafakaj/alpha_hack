"""Проверка покрытия бэкенда по строкам Cobertura. --base включает порог для изменений."""
import argparse
import re
import subprocess
from collections import defaultdict
from pathlib import Path
from xml.etree import ElementTree

ROOT = Path(__file__).resolve().parents[1]
THRESHOLDS = {"AlfaVovremya.Domain": 90, "AlfaVovremya.Application": 80}


def source_lines(report):
    result = defaultdict(dict)
    for package in ElementTree.parse(report).findall(".//package"):
        name = package.get("name")
        for cls in package.findall("classes/class"):
            filename = cls.attrib["filename"].replace("\\", "/")
            # Локальный, детерминированный (/ _ /) и CI-путь ведут к одному исходнику.
            match = re.search(r"(?:^|/)(?:backend/)?(src/AlfaVovremya\.[^/]+/.+)$", filename)
            if not match:
                continue
            file = "backend/" + match.group(1)
            if "/obj/" in file:
                continue  # Исходники генераторов SDK находятся в каталоге сборки.
            for line in cls.findall("lines/line"):
                key = (file, int(line.attrib["number"]))
                result[name][key] = result[name].get(key, False) or int(line.attrib["hits"]) > 0
    return result


def changed_lines(base):
    diff = subprocess.check_output(["git", "diff", "--no-color", "--unified=0", "--diff-filter=AMR",
                                   base + "...HEAD", "--", "backend/src"], cwd=ROOT, text=True)
    changes = set()
    file = None
    for line in diff.splitlines():
        if line.startswith("+++ b/"):
            file = line[6:]
        elif file and (hunk := re.match(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@", line)):
            start = int(hunk[1])
            changes.update((file, n) for n in range(start, start + int(hunk[2] or 1)))
    return changes


def meets(label, hits, target):
    covered, total = sum(hits), len(hits)
    print(f"{label}: {covered}/{total} строк, {100 * covered / total:.2f}% (порог {target}%)")
    return covered * 100 >= target * total


# verifies: J15-R2
def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=Path)
    parser.add_argument("--base")
    args = parser.parse_args()
    modules = source_lines(args.report)
    failed = False
    for name, target in THRESHOLDS.items():
        if not modules[name]:
            raise SystemExit(f"В отчёте нет строк {name}")
        if not meets(name, list(modules[name].values()), target):
            failed = True
    if args.base:
        changed = changed_lines(args.base)
        hits = [hit for module in modules.values() for key, hit in module.items() if key in changed]
        if hits:
            if not meets("Изменённый код", hits, 80):
                failed = True
        else:
            print("Изменённых исполняемых строк в отчёте нет.")
    return int(failed)


if __name__ == "__main__":
    raise SystemExit(main())
