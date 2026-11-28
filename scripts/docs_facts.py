"""Числа в документах ставит скрипт, а не человек (J6-R3). Только стандартная библиотека.

    python scripts/docs_facts.py            # посчитать и вписать в документы
    python scripts/docs_facts.py --check    # код возврата 1, если в документах другие числа
    python scripts/docs_facts.py --print    # только показать

В тексте число стоит между метками: <!--f:tests-->654<!--/f-->. Тесты бэкенда считает `dotnet test --list-tests`
(нужна сборка, Docker не нужен), фронта — из JSON-отчёта Vitest после раскрытия параметризованных тестов. --no-tests — не считать тесты и не трогать их числа.
"""

from __future__ import annotations

import argparse
import ast
import json
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DOCS = ["README.md", "backend/README.md", "frontend/README.md", "ml/README.md", "docs/architecture.md", "docs/testing.md"]
MARK = re.compile(r"<!--f:(\w+)-->(.*?)<!--/f-->")


def read(path: str) -> str:
    return (ROOT / path).read_text(encoding="utf-8")


def run(args: list[str], cwd: str) -> str:
    env = {**os.environ, "DOTNET_CLI_UI_LANGUAGE": "en", "VSLANG": "1033", "NO_COLOR": "1"}
    done = subprocess.run(args, cwd=ROOT / cwd, env=env, capture_output=True, text=True)
    if done.returncode:
        sys.exit(f"{' '.join(args)}: код {done.returncode}\n{done.stdout[-1500:]}{done.stderr[-1500:]}")
    return done.stdout


def backend_tests(project: str) -> int:
    out = run(["dotnet", "test", "--project", f"tests/AlfaVovremya.{project}.Tests", "--no-build", "--list-tests"], "backend")
    # Считаем строки с именами тестов: итоговая фраза зависит от языка системы
    count = len(re.findall(r"^\s+AlfaVovremya\.", out, re.M))
    if count == 0:
        sys.exit(f"Не удалось перечислить тесты {project}:\n{out[-1500:]}")
    return count


def facts(with_tests: bool) -> dict[str, str]:
    api = json.loads(read("docs/api/openapi.json"))
    compose = read("docker-compose.yml")
    services = re.findall(r"^  ([\w-]+):\s*$", re.search(r"^services:\n(.*?)(?=^\w)", compose, re.S | re.M).group(1), re.M)
    ai = len(re.findall(r"profiles:\s*\[\"ai\"\]", compose))
    snapshot = read("backend/src/AlfaVovremya.Infrastructure/Persistence/Migrations/AppDbContextModelSnapshot.cs")
    domain = "backend/src/AlfaVovremya.Domain"
    status = re.search(r"enum ApplicationStatus\s*\{(.*?)\n\}", read(f"{domain}/Applications/ApplicationStatus.cs"), re.S).group(1)
    postman = read("docs/api/alfa-vovremya.postman_collection.json")
    packages = json.loads(read("frontend/package.json"))["dependencies"]
    folder = ROOT / "backend/src/AlfaVovremya.Infrastructure/Persistence/Migrations"
    migrations = sorted(path for path in folder.glob("[0-9]*_*.cs") if not path.name.endswith(".Designer.cs"))
    result = {
        "api_methods": len([m for ops in api["paths"].values() for m in ops]),
        "api_schemas": len(api["components"]["schemas"]),
        "openapi": api["openapi"],
        "agent_methods": sum(len(ops) for path, ops in api["paths"].items() if path.startswith("/api/v1/agent/")),
        "postman_requests": postman.count('"request":'),
        "tables": len(set(re.findall(r'ToTable\("(\w+)"', snapshot))),
        "migrations": len(migrations),
        "last_migration": migrations[-1].name.split("_", 1)[1].removesuffix(".cs"),
        "containers": len(services) - ai,
        "containers_ai": ai,
        "statuses": len(re.findall(r"^\s*([A-Z]\w+),", status, re.M)),
        "stop_rules": len(re.findall(r":\s*IStopRule\b", read(f"{domain}/Scoring/DecisionEngine.cs"))),
        "features": len(re.findall(r":\s*IScoringFeature\b", read(f"{domain}/Scoring/ScoringFeatures.cs"))),
        "e2e": sum(isinstance(node, ast.FunctionDef) and node.name.startswith("test_")
                   for path in (ROOT / "tests/e2e").glob("test_*.py") for node in ast.parse(path.read_text()).body),
        "policy": re.search(r'Version = "([^"]+)"', read(f"{domain}/Scoring/CreditPolicy.cs")).group(1),
        "dotnet": json.loads(read("backend/global.json"))["sdk"]["version"],
        "postgres": re.search(r"image: postgres:([\d.]+)", read("deploy/compose.import-postgres.yml")).group(1),
        "react": packages["react"],
        "core_components": packages["@alfalab/core-components"],
    }
    if with_tests:
        parts = {p: backend_tests(p) for p in ("Domain", "Application", "Integration")}
        with tempfile.TemporaryDirectory() as directory:
            report = Path(directory) / "vitest.json"
            run(["npx", "vitest", "run", "--reporter=json", f"--outputFile={report}"], "frontend")
            count_frontend = json.loads(report.read_text())["numTotalTests"]
        result |= {f"tests_{p.lower()}": n for p, n in parts.items()}
        result["tests"] = sum(parts.values())
        result["tests_frontend"] = count_frontend
    return {k: str(v) for k, v in result.items()}


BLOCK = re.compile(r"(<!--b:(\w+)-->\n).*?(<!--/b-->)", re.S)


def api_table() -> str:
    """Таблица методов из контракта: путь, вход, что делает."""
    def who(path: str, op: dict) -> str:
        if not op.get("security"):
            return "без входа"
        if path.startswith('/agent/'):
            return 'агент, действующий доступ'
        return "сотрудник банка" if path.startswith(("/backoffice", "/demo")) else "клиент, своя компания"

    rows = []
    for path, ops in json.loads(read("docs/api/openapi.json"))["paths"].items():
        short = path.removeprefix("/api/v1")
        rows += [(short, m.upper(), who(short, op), op.get("summary", "").replace("|", "\\|")) for m, op in ops.items()]
    lines = [f"| {m} | `{p}` | {w} | {text} |" for p, m, w, text in sorted(rows)]
    return "\n".join(["| Метод | Путь | Вход | Что делает |", "|---|---|---|---|", *lines]) + "\n"


# verifies: J6-R3
def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true")
    parser.add_argument("--print", action="store_true", dest="show")
    parser.add_argument("--no-tests", action="store_true")
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    values = facts(not args.no_tests)
    if args.show:
        print("\n".join(f"{k} = {v}" for k, v in sorted(values.items())))
        return 0
    stale = []
    for doc in DOCS:
        text = read(doc)

        def put(match: re.Match) -> str:
            name, old = match.group(1), match.group(2)
            if name not in values:
                if not (args.no_tests and name.startswith("tests")):
                    stale.append(f"{doc}: неизвестный факт {name}")
                return match.group(0)
            if old != values[name]:
                stale.append(f"{doc}: {name} — в документе «{old}», на самом деле «{values[name]}»")
            return f"<!--f:{name}-->{values[name]}<!--/f-->"

        def block(match: re.Match) -> str:
            fresh = match.group(1) + {"api": api_table}[match.group(2)]() + match.group(3)
            if fresh != match.group(0):
                stale.append(f"{doc}: таблица {match.group(2)} устарела")
            return fresh

        updated = BLOCK.sub(block, MARK.sub(put, text))
        if not args.check and updated != text:
            (ROOT / doc).write_text(updated, encoding="utf-8")
    print("\n".join(stale) if stale else "Числа в документах верны")
    return 1 if args.check and stale else 0


if __name__ == "__main__":
    sys.exit(main())
