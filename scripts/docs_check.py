"""Проверяет, что документация не расходится с кодом (J6-R4). Только стандартная библиотека.

    python scripts/docs_check.py                 # этот репозиторий; код возврата 1 — есть расхождения
    python scripts/docs_check.py --root <папка>  # другая копия, например git worktree тега v3.0
    python scripts/docs_check.py --summary       # только число расхождений по видам

Что проверяется в документах, которые описывают код (DESCRIBES):
  имена     — имена типов и членов в `обратных кавычках` объявлены в коде; нет кода на языках, которых в проекте нет
  файлы     — пути к файлам и папкам существуют
  маршруты  — пути API есть в OpenAPI, пути экранов — во фронте
  статусы   — диаграмма состояний = таблица StatusTransitions
  таблицы   — таблицы и колонки ER-диаграммы есть в модели EF
  контейнеры— таблица контейнеров = сервисы docker-compose.yml
  числа     — число тестов, методов, сценариев стоит между метками docs_facts.py, а не вписано руками
  Postman   — коллекция покрывает каждый метод OpenAPI
  команды   — скрипты, решения, npm-команды и профили из примеров запуска существуют
И во всех документах: ссылки внутри репозитория живы.

Планы, ТЗ и разбор пометок жюри не проверяются на имена: они называют то, чего ещё нет. Имена сторонних библиотек и
протоколов, которых нет среди объявлений проекта, — в scripts/docs_check_allow.txt с пояснением.
"""

from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
from collections import Counter
from datetime import date
from pathlib import Path

DESCRIBES = ["README.md", "backend/README.md", "frontend/README.md", "ml/README.md", "docs/architecture.md", "docs/business-model.md"]
FOREIGN_LANGUAGES = {"java", "kotlin", "scala", "go", "ruby", "php", "groovy"}
CODE = {".cs", ".ts", ".tsx", ".py", ".mjs", ".css", ".yml", ".yaml", ".json", ".conf", ".props", ".csproj", ".html", ".example", ".slnx"}
FENCE = re.compile(r"^```(\w*)[^\n]*\n(.*?)^```", re.S | re.M)


class Report:
    def __init__(self):
        self.items: list[tuple[str, str, str]] = []

    def add(self, kind: str, where: str, text: str):
        self.items.append((kind, where, text))


class Repo:
    def __init__(self, root: Path):
        self.root = root
        out = subprocess.run(["git", "-C", str(root), "ls-files", "--cached", "--others", "--exclude-standard"], capture_output=True, text=True, check=True).stdout
        # Без core.quotepath имена с кириллицей пришли бы экранированными; на проверку это не влияет: таких файлов в коде нет
        self.files = [f for f in out.splitlines() if (root / f).is_file()]
        self.dirs = {str(p) for f in self.files for p in Path(f).parents if str(p) != "."}
        self.source = {f: self.read(f) for f in self.files
                       if (Path(f).suffix in CODE or Path(f).name in ("Dockerfile", ".env.example"))
                       and not f.startswith(("docs/", "marketing/")) and "package-lock" not in f and "packages.lock" not in f}

    def read(self, path: str) -> str:
        return (self.root / path).read_text(encoding="utf-8", errors="replace")

    def has(self, path: str) -> bool:
        return (self.root / path).is_file()


def line_of(text: str, position: int) -> int:
    return text.count("\n", 0, position) + 1


# ---------- имена ----------

# Слово с большой буквы без точки — тип; с точкой или скобками — член типа
NAME = re.compile(r"^(?:[A-Z][A-Za-z0-9]*)(?:\.[A-Za-z]\w*)*(?:\(.*\))?$")
METHOD = re.compile(r"^([a-z][A-Za-z0-9]*)\(.*\)$")


def declared(repo: Repo) -> tuple[set[str], set[str]]:
    """Объявленные типы и все слова кода."""
    types: set[str] = set()
    words: set[str] = set()
    for path, text in repo.source.items():
        words.update(re.findall(r"[A-Za-z_]\w*", text))
        types.add(Path(path).stem)
        # Папки и проекты: `Domain` — это проект AlfaVovremya.Domain
        types.update(part.split(".")[-1] for part in Path(path).parts[:-1])
        if path.endswith(".cs"):
            types.update(re.findall(r"\b(?:class|record|struct|interface|enum)\s+(?:struct\s+)?([A-Z]\w*)", text))
            for body in re.findall(r"\benum\s+\w+[^{]*\{(.*?)\}", text, re.S):
                types.update(re.findall(r"^\s*([A-Z]\w*)", body, re.M))
            # Свойства и методы типов: `DraftRevision`, `LimitFeePerYear` (без одиночных слов — иначе `Money` сошёл бы за тип)
            types.update(n for n in re.findall(r"\b([A-Z][a-z0-9]+(?:[A-Z][A-Za-z0-9]*)+)\b", text))
            # Одиночные слова как члены: параметр record или свойство
            types.update(re.findall(r"\bpublic\s+(?:static\s+|required\s+)?[\w<>?\[\], .]+?\s([A-Z]\w*)\s*(?:\{\s*get|=>|\()", text))
        elif path.endswith((".ts", ".tsx")):
            types.update(re.findall(r"\b(?:class|interface|type|function|const)\s+([A-Z]\w*)", text))
            for imports in re.findall(r"import\s+(?:type\s+)?\{([^}]*)\}", text):
                types.update(re.findall(r"[A-Z]\w*", imports))
        elif path.endswith(".py"):
            types.update(re.findall(r"\bclass\s+([A-Z]\w*)", text))
    return types, words


def allowed(repo: Repo) -> set[str]:
    path = Path(__file__).with_name("docs_check_allow.txt")
    lines = path.read_text(encoding="utf-8").splitlines() if path.is_file() else []
    return {line.split("—")[0].strip() for line in lines if line.strip() and not line.startswith("#")}


# verifies: J6-R1
def check_names(repo: Repo, report: Report):
    types, words = declared(repo)
    allow = allowed(repo)
    for doc in filter(repo.has, DESCRIBES):
        text = repo.read(doc)
        for fence in FENCE.finditer(text):
            if fence.group(1).lower() in FOREIGN_LANGUAGES:
                report.add("имена", f"{doc}:{line_of(text, fence.start())}", f"код на языке {fence.group(1)}, которого в проекте нет")
            if "classDiagram" in fence.group(2):
                for cls, body in re.findall(r"^\s*class (\w+) \{(.*?)^\s*\}", fence.group(2), re.S | re.M):
                    for name in (cls, *re.findall(r"\+(\w+)", body)):
                        if name not in words:
                            report.add("имена", f"{doc}:{line_of(text, fence.start())}", f"диаграмма классов: {cls} — нет {name}")
        prose = FENCE.sub(lambda m: "\n" * m.group(0).count("\n"), text)
        for match in re.finditer(r"`([^`\n]+)`", prose):
            token = match.group(1).strip()
            where = f"{doc}:{line_of(prose, match.start())}"
            if token in allow:
                continue
            if method := METHOD.match(token):
                if method.group(1) not in words:
                    report.add("имена", where, f"`{token}` — такого метода в коде нет")
                continue
            if not NAME.match(token) or token.isupper():
                continue
            head, *members = re.sub(r"\(.*\)$", "", token).split(".")
            if head in allow:
                continue
            if members or token.endswith(")"):
                missing = [p for p in (head, *members) if p not in words]
            else:
                missing = [] if head in types else [head]
            if missing:
                report.add("имена", where, f"`{token}` — нет в коде: {', '.join(missing)}")


# ---------- файлы ----------

FILE = re.compile(r"^[\w.@-]+(?:/[\w.@-]+)*/?$")
SUFFIXES = {".cs", ".ts", ".tsx", ".py", ".md", ".json", ".yml", ".css", ".conf", ".props", ".slnx", ".mjs", ".csproj", ".txt", ".example"}


def check_files(repo: Repo, report: Report):
    for doc in filter(repo.has, DESCRIBES):
        prose = FENCE.sub(lambda m: "\n" * m.group(0).count("\n"), repo.read(doc))
        for match in re.finditer(r"`([^`\n]+)`", prose):
            token = match.group(1).strip()
            if not FILE.match(token) or token.startswith("."):
                continue
            path = token.rstrip("/")
            looks = Path(path).suffix in SUFFIXES or (token.endswith("/") and "/" in token)
            if not looks:
                continue
            candidates = (path, f"{Path(doc).parent}/{path}".removeprefix("./"))
            if any((repo.root / c).exists() for c in candidates):
                continue
            # Короткая запись внутри своего раздела: `ApplicationStatus.cs`, `Domain/Agents`
            if any(f.endswith("/" + path) or f == path for f in repo.files) or any(d.endswith("/" + path) or d.endswith("." + path) for d in repo.dirs):
                continue
            report.add("файлы", f"{doc}:{line_of(prose, match.start())}", f"`{token}` не найден")


# ---------- ссылки ----------

def slug(title: str) -> str:
    title = re.sub(r"[`*_]", "", title.strip().lower())
    return re.sub(r"\s", "-", re.sub(r"[^\w\s-]", "", title))


# verifies: J13-R1
def check_links(repo: Repo, report: Report):
    for doc in (f for f in repo.files if f.endswith(".md")):
        text = repo.read(doc)
        prose = FENCE.sub(lambda m: "\n" * m.group(0).count("\n"), text)
        prose = re.sub(r"`[^`\n]*`", lambda m: " " * len(m.group(0)), prose)
        for match in re.finditer(r"!?\[[^\]]*\]\(([^)\s]+)(?:\s+\"[^\"]*\")?\)|(?:src|href)=\"([^\"]+)\"", prose):
            target = match.group(1) or match.group(2)
            if re.match(r"^[a-z]+:", target) or target.startswith("../../"):  # внешние и ссылки GitHub (релизы)
                continue
            path, _, anchor = target.partition("#")
            base = repo.root / doc if not path else (repo.root / doc).parent / path
            where = f"{doc}:{line_of(prose, match.start())}"
            if not base.exists():
                report.add("ссылки", where, target)
            elif anchor and base.suffix == ".md":
                titles = {slug(t) for t in re.findall(r"^#+\s+(.+)$", base.read_text(encoding="utf-8"), re.M)}
                if anchor.lower() not in titles:
                    report.add("ссылки", where, f"{target}: нет такого раздела")


# ---------- маршруты ----------

INFRA = {"/docs", "/metrics", "/health", "/health/ready", "/health/live", "/openapi/v1.json", "/openapi/v1-3.0.json", "/api", "/api/v1"}


def openapi(repo: Repo) -> dict | None:
    return json.loads(repo.read("docs/api/openapi.json")) if repo.has("docs/api/openapi.json") else None


def shape(path: str) -> list[str]:
    return ["{}" if part.startswith("{") else part for part in path.strip("/").split("/")]


def check_routes(repo: Repo, report: Report):
    spec = openapi(repo)
    if spec is None:
        report.add("маршруты", "docs/api/openapi.json", "файла нет")
        return
    known = [shape(p.removeprefix("/api/v1")) for p in spec["paths"]]
    # Заглушки агента в OpenAPI не публикуются, mock-external — отдельный сервис: их маршруты берём из кода
    for path, text in repo.source.items():
        if path.endswith(".cs"):
            known += [shape(p) for p in re.findall(r"Map(?:Get|Post|Put|Group)\(\"(/[^\"]*)\"", re.sub(r":guid|:int", "", text))]
        elif path.endswith(".tsx"):
            # Вложенные маршруты экрана: path="apply/:productId" внутри /app
            nested = [re.sub(r":\w+", "{x}", p) for p in re.findall(r"\bpath=\"([^\"*]+)\"", text)]
            known += [shape(f"{parent}/{p}") for p in nested for parent in ("", "app", "backoffice")]
            known += [shape(re.sub(r"\$\{[^}]*\}|:\w+", "{x}", p)) for p in re.findall(r"\bto=\"(/[^\"?]*)", text)]
    if any("/agent" in t for t in repo.source.values()):
        known.append(["agent"])
    for doc in filter(repo.has, DESCRIBES):
        prose = FENCE.sub(lambda m: "\n" * m.group(0).count("\n"), repo.read(doc))
        for match in re.finditer(r"`(?:(?:GET|POST|PUT|DELETE) )?(/[^`\s?]*)[^`\n]*`", prose):
            path = match.group(1).rstrip("/") or "/"
            if path in INFRA or path == "/" or "*" in path:
                continue
            want = shape(re.sub(r"…|:\w+", "{x}", path.removeprefix("/api/v1")))
            if want and want[-1] == "{}" and "…" in path:
                want = want[:-1]
                if any(k[: len(want)] == want for k in known):
                    continue
            if any(len(k) >= len(want) and (k[-len(want):] == want or k[: len(want)] == want) for k in known):
                continue
            report.add("маршруты", f"{doc}:{line_of(prose, match.start())}", f"`{path}` — нет ни в OpenAPI, ни в маршрутах кода")


def check_postman(repo: Repo, report: Report):
    spec, file = openapi(repo), "docs/api/alfa-vovremya.postman_collection.json"
    if spec is None or not repo.has(file):
        report.add("Postman", file, "нет коллекции или OpenAPI")
        return

    def requests(items):
        for item in items:
            yield from requests(item["item"]) if "item" in item else [item["request"]]

    covered = set()
    for r in requests(json.loads(repo.read(file))["item"]):
        url = "/" + "/".join(r["url"]["path"]) if isinstance(r["url"], dict) else r["url"].split("}}", 1)[-1]
        if re.search(r"(?<!\{)\{\w+\}(?!\})", url):
            report.add("Postman", file, f"не подставлен параметр пути: {r['method']} {url}")
        covered.add((r["method"], tuple(url.split("?")[0].split("/"))))
    for path, ops in spec["paths"].items():
        for method in ops:
            parts = path.split("/")
            if not any(m == method.upper() and len(u) == len(parts) and all(a == b or a.startswith("{") for a, b in zip(parts, u)) for m, u in covered):
                report.add("Postman", file, f"нет запроса {method.upper()} {path}")


# ---------- диаграммы ----------

def upper_snake(name: str) -> str:
    return re.sub(r"(?<!^)(?=[A-Z])", "_", name).upper()


def check_statuses(repo: Repo, report: Report):
    doc, code = "docs/architecture.md", next((f for f in repo.files if f.endswith("ApplicationStatus.cs")), None)
    if code is None or not repo.has(doc):
        return
    want = set()
    for source, targets in re.findall(r"\[ApplicationStatus\.(\w+)\]\s*=\s*\[([^\]]*)\]", repo.read(code)):
        want |= {(upper_snake(source), upper_snake(t)) for t in re.findall(r"ApplicationStatus\.(\w+)", targets)}
    text = repo.read(doc)
    diagram = next((f for f in FENCE.finditer(text) if "stateDiagram" in f.group(2) and "SUBMITTED" in f.group(2)), None)
    if diagram is None:
        report.add("статусы", doc, "нет диаграммы состояний")
        return
    # Переход в себя — повтор шага с паузой, в таблице переходов его нет
    got = {(a, b) for a, b in re.findall(r"^\s*(\w+)\s*-->\s*(\w+)", diagram.group(2), re.M) if a != b}
    where = f"{doc}:{line_of(text, diagram.start())}"
    for a, b in sorted(want - got):
        report.add("статусы", where, f"нет перехода {a} → {b}")
    for a, b in sorted(got - want):
        report.add("статусы", where, f"лишний переход {a} → {b}")


def check_tables(repo: Repo, report: Report):
    doc = "docs/architecture.md"
    snapshot = next((f for f in repo.files if f.endswith("ModelSnapshot.cs")), None)
    if snapshot is None or not repo.has(doc):
        return
    model: dict[str, set[str]] = {}
    code = repo.read(snapshot)
    for block in re.split(r"(?=\bb\d*\.(?:OwnsOne|OwnsMany)\(|modelBuilder\.Entity\()", code):
        table = re.search(r"ToTable\(\"(\w+)\"", block)
        if table:
            model.setdefault(table.group(1), set()).update(re.findall(r"Property<[^>]+>\(\"(\w+)\"\)", block))
            model[table.group(1)].update(re.findall(r"HasColumnName\(\"(\w+)\"\)", block))
    columns = {c for t in model.values() for c in t} | set(re.findall(r"\"(\w+)\"", code)) | {"xmin"}
    text = repo.read(doc)
    for fence in FENCE.finditer(text):
        if "erDiagram" not in fence.group(2):
            continue
        where = f"{doc}:{line_of(text, fence.start())}"
        shown = set()
        for table, body in re.findall(r"^\s*(\w+)\s*\{\n(.*?)^\s*\}", fence.group(2), re.S | re.M):
            shown.add(table)
            if table not in model:
                report.add("таблицы", where, f"таблицы {table} нет в модели")
                continue
            for column in re.findall(r"^\s*\w+\s+(\w+)", body, re.M):
                # Вложенные объекты EF пишет как Consents_CreditBureau: в снимке — имя части
                if column not in model[table] and not all(part in columns for part in column.split("_")):
                    report.add("таблицы", where, f"колонки {table}.{column} нет в модели")
        for table in sorted(set(model) - shown):
            report.add("таблицы", where, f"таблицы {table} нет на диаграмме")


def services(repo: Repo) -> set[str]:
    body = re.search(r"^services:\n(.*?)(?=^\w)", repo.read("docker-compose.yml") + "\nend:\n", re.S | re.M)
    return set(re.findall(r"^  ([\w-]+):\s*$", body.group(1), re.M)) if body else set()


# verifies: J9-R5
def check_containers(repo: Repo, report: Report):
    doc = "docs/architecture.md"
    if not repo.has(doc) or not repo.has("docker-compose.yml"):
        return
    text = repo.read(doc)
    table = re.search(r"^\| Контейнер \|.*?\n\|[-| ]+\n((?:\|.*\n)+)", text, re.M)
    if not table:
        report.add("контейнеры", doc, "нет таблицы контейнеров")
        return
    shown = set(re.findall(r"^\| `([\w-]+)`", table.group(1), re.M))
    for name in sorted(services(repo) - shown):
        report.add("контейнеры", f"{doc}:{line_of(text, table.start())}", f"в таблице нет сервиса {name}")
    for name in sorted(shown - services(repo)):
        report.add("контейнеры", f"{doc}:{line_of(text, table.start())}", f"сервиса {name} нет в docker-compose.yml")

    c4 = "docs/c4.md"
    diagram = re.search(r"^## C2\. Развёртывание прототипа$.*?^```mermaid\n(.*?)^```",
                        repo.read(c4) if repo.has(c4) else "", re.M | re.S)
    if diagram is None:
        report.add("контейнеры", c4, "нет диаграммы развёртывания прототипа")
        return
    nodes = set(re.findall(r'^\s*\w+\["([\w-]+)"\]$', diagram.group(1), re.M))
    for name in sorted(nodes ^ services(repo)):
        report.add("контейнеры", c4, f"сервис {name} указан только в одном из двух мест: Compose и C2")


# ---------- команды ----------

def check_commands(repo: Repo, report: Report):
    npm = set(json.loads(repo.read("frontend/package.json"))["scripts"]) | {"ci", "install"} if repo.has("frontend/package.json") else set()
    profiles = set(re.findall(r"profiles:\s*\[\"(\w+)\"\]", repo.read("docker-compose.yml"))) if repo.has("docker-compose.yml") else set()
    for doc in (f for f in repo.files if f in DESCRIBES):
        text = repo.read(doc)
        for fence in FENCE.finditer(text):
            if fence.group(1) not in ("bash", "sh", ""):
                continue
            where = f"{doc}:{line_of(text, fence.start())}"
            for line in fence.group(2).splitlines():
                line = line.split("#")[0]
                base = Path(doc).parent
                inside = re.match(r"\s*cd (\S+)\s*&&", line)
                for script in re.findall(r"python3?\s+((?:[\w.-]+/)*[\w.-]+\.py)", line):
                    if not repo.has(script) and not repo.has(f"{base}/{script}"):
                        report.add("команды", where, f"нет скрипта {script}")
                for target in re.findall(r"--(?:solution|project)\s+([\w./-]+)", line):
                    roots = ("backend", str(base), inside.group(1) if inside else ".")
                    if not any((repo.root / r / target).exists() for r in roots):
                        report.add("команды", where, f"нет {target}")
                for name in re.findall(r"\bnpm (?:run )?([\w:-]+)", line):
                    if name not in npm:
                        report.add("команды", where, f"нет npm-команды {name}")
                for name in re.findall(r"--profile (\w+)", line):
                    if name not in profiles:
                        report.add("команды", where, f"нет профиля compose {name}")


# ---------- числа ----------

COUNTED = re.compile(r"(?<![\w,.–-])(\d{2,})\s+(?:интеграционн\w+|тест(?:ов|а|ы)?\b|метод(?:ов|а)\b|e2e|сквозн\w+ сценари\w+|сценари(?:ев|я)\b|запрос(?:ов|а)\b|таблиц\w*\b)")


# verifies: J6-R2
def check_numbers(repo: Repo, report: Report):
    """Число тестов, методов, сценариев и таблиц устаревает первым: его ставит scripts/docs_facts.py между метками."""
    # testing.md — только числа: в его разделе результатов они устаревали раньше всего (P12)
    for doc in filter(repo.has, [*DESCRIBES, "docs/testing.md"]):
        text = re.sub(r"<!--f:\w+-->.*?<!--/f-->", "", repo.read(doc))
        for match in COUNTED.finditer(text):
            report.add("числа", f"{doc}:{line_of(text, match.start())}", f"«{match.group(0)}» вписано руками")


def check_jury_document_owners(repo: Repo, report: Report):
    # verifies: J15-R7
    card = "docs/jury/J13.md"
    header = "| Материал | Владелец | Дата сверки | Что сверено | Следующая проверка |"
    lines = repo.read(card).splitlines() if repo.has(card) else []
    if header not in lines:
        report.add("документы", card, "Нет списка документов с владельцами и датами сверки")
        return
    first_row = lines.index(header) + 2
    checked = 0
    for number, row in enumerate(lines[first_row:], first_row + 1):
        if not row.startswith("|"):
            break
        fields = [part.strip() for part in row.strip("|").split("|")]
        if len(fields) != 5 or not all(fields) or "](" not in fields[0]:
            report.add("документы", f"{card}:{number}", "Укажите материал, владельца, дату, результат и следующую проверку")
            continue
        try:
            date.fromisoformat(fields[2])
        except ValueError:
            report.add("документы", f"{card}:{number}", "Дата сверки должна быть в формате ГГГГ-ММ-ДД")
        checked += 1
    if not checked:
        report.add("документы", card, "В списке нет ни одного проверенного документа")


CHECKS = [check_numbers, check_names, check_files, check_links, check_routes, check_postman, check_statuses, check_tables, check_containers, check_commands, check_jury_document_owners]


# verifies: J6-R4
def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", default=str(Path(__file__).resolve().parent.parent))
    parser.add_argument("--summary", action="store_true")
    args = parser.parse_args()
    sys.stdout.reconfigure(encoding="utf-8")
    repo, report = Repo(Path(args.root).resolve()), Report()
    for check in CHECKS:
        check(repo, report)
    if not args.summary:
        for kind, where, text in report.items:
            print(f"[{kind}] {where}: {text}")
    counts = Counter(kind for kind, _, _ in report.items)
    print("Расхождений: " + (f"{len(report.items)} — " + ", ".join(f"{k}: {n}" for k, n in counts.most_common()) if report.items else "0"))
    return 1 if report.items else 0


if __name__ == "__main__":
    sys.exit(main())
