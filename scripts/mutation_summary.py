"""Сводка Stryker по исходникам зафиксированной версии."""
import argparse
from collections import Counter, defaultdict
from hashlib import sha256
import json
from pathlib import Path, PurePosixPath
import subprocess

ROOT = Path(__file__).resolve().parents[1]
DOMAIN = "backend/src/AlfaVovremya.Domain"
CONFIG = "backend/tests/AlfaVovremya.Domain.Tests/stryker-config.json"
FINAL = {"Killed", "Survived", "Timeout", "NoCoverage", "CompileError", "RuntimeError", "Ignored"}


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT, text=True).strip()


def metrics(counts):
    detected = counts["Killed"] + counts["Timeout"]
    valid = detected + counts["Survived"] + counts["NoCoverage"]
    return {"statuses": dict(sorted(counts.items())), "valid": valid,
            "scorePercent": round(100 * detected / valid, 2) if valid else None}


def summarize(path, revision):
    # verifies: J15-R4
    raw = path.read_bytes()
    report = json.loads(raw)
    commit = git("rev-parse", "--verify", revision + "^{commit}")
    patterns = json.loads(git("show", f"{commit}:{CONFIG}"))["stryker-config"]["mutate"]
    sources = git("ls-tree", "-r", "--name-only", commit, DOMAIN).splitlines()
    expected = {Path(s).relative_to(DOMAIN).as_posix() for s in sources if any(Path(s).match(p) for p in patterns)}
    files = {}
    groups = defaultdict(Counter)
    total = Counter()
    prefix = report["projectRoot"].replace("\\", "/").rstrip("/") + "/"
    for name, entry in report["files"].items():
        relative = name.replace("\\", "/").removeprefix(prefix)
        if relative not in expected:
            continue
        if entry["source"].strip().splitlines() != git("show", f"{commit}:{DOMAIN}/{relative}").splitlines():
            raise ValueError(f"Исходник в отчёте отличается от {commit[:8]}: {relative}")
        counts = Counter(m["status"] for m in entry["mutants"])
        if counts.keys() - FINAL:
            raise ValueError(f"Проверка не завершена: {relative} {sorted(counts.keys() - FINAL)}")
        files[relative] = metrics(counts)
        group = PurePosixPath(relative).parts[0]
        groups["Права" if group in ("Agents", "Applications") else group].update(counts)
        total.update(counts)
    if not expected or expected - files.keys():
        raise ValueError(f"Отчёт не содержит всех ожидаемых файлов: {sorted(expected - files.keys())}")
    for group, counts in groups.items():
        if not metrics(counts)["valid"]:
            raise ValueError(f"В группе {group} отсутствуют проверяемые мутации")
    return {"revision": commit, "reportSha256": sha256(raw).hexdigest(), "total": metrics(total),
            "groups": {k: metrics(v) for k, v in sorted(groups.items())}, "files": dict(sorted(files.items()))}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("report", type=Path)
    parser.add_argument("revision", help="коммит исходников, на которых запускали Stryker")
    args = parser.parse_args()
    print(json.dumps(summarize(args.report, args.revision), ensure_ascii=False, indent=2))
