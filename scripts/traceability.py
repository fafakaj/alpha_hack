"""Собирает карту требований жюри и отмеченных тестов. В CI запускается с --check."""
import argparse
import re
from collections import defaultdict
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / "docs/traceability.md"
SPEC = ROOT / "docs/jury-spec.md"
REQUIREMENT = re.compile(r"^- \*\*(J\d+-R\d+)\.\*\* (.+)$", re.MULTILINE)
TAG = re.compile(r"(?<![a-zA-Z0-9])J0*(\d+)[-_]R(\d+(?:_R\d+)*)", re.I)


def test_references():
    references = defaultdict(set)
    for folder, pattern in (("backend/tests", "*.cs"), ("frontend/tests", "*.test.ts"), ("frontend/tests", "*.test.tsx"), ("tests/e2e", "test_*.py"),
                            ("business", "test_*.py"), ("scripts", "*.py"), ("scripts", "*.mjs"), ("frontend/scripts", "*.mjs"), (".github/workflows", "*.yml")):
        for path in sorted((ROOT / folder).rglob(pattern)):
            if {"obj", "bin"} & set(path.parts):
                continue
            for line_number, line in enumerate(path.read_text().splitlines(), 1):
                if not re.search(r"public\s+(?:async\s+)?(?:Task|void|ValueTask)\s|(?:describe|it|test)\(|\bdef test_|(?:#|//) verifies:", line):
                    continue
                for topic, numbers in TAG.findall(line):
                    for n in numbers.split("_R"):
                        relative = path.relative_to(ROOT)
                        references[f"J{topic}-R{n}"].add((str(relative), line_number))
    return references


def render():
    requirements = REQUIREMENT.findall(SPEC.read_text())
    references = test_references()
    unknown = references.keys() - {key for key, _ in requirements}
    if unknown:
        raise ValueError(f"Неизвестные метки требований: {sorted(unknown)}")
    lines = ["# Связь требований с проверками", "",
             "Источник требований — [ТЗ жюри](jury-spec.md). Таблица собирается по меткам в именах тестов "
             "и комментариям `# verifies:`. Ссылка ведёт к проверке. Результаты запусков и ручная приёмка "
             "находятся в карточке соответствующего замечания. Привязка к тесту подтверждает проверяемую им часть требования.", ""]
    missing = []
    for topic in range(1, 19):
        prefix = f"J{topic}-"
        card = f"jury/J{topic:02d}.md"
        card_text = (ROOT / "docs" / card).read_text()
        card_sections = {key for key, body in re.findall(r"^### (J\d+-R\d+)[ \t]*\n(.*?)(?=^#{1,6} |\Z)",
                                                         card_text, re.M | re.S) if body.strip()}
        lines.extend([f"## J{topic}", "", f"[Карточка и результаты](jury/J{topic:02d}.md)", "",
                      "| Требование | Проверки | Документ | Статус проверки |", "|---|---|---|---|"])
        for key, description in requirements:
            if not key.startswith(prefix):
                continue
            links = [f"[{Path(file).stem}, строка {number}](../{file}#L{number})"
                     for file, number in sorted(references[key])]
            description = description.replace("|", "\\|")
            if not links and key not in card_sections:
                missing.append(key)
            evidence = " · ".join(links)
            status = "Есть автоматические проверки" if links else "Нужна сверка"
            if key in card_sections:
                manual = f"[Протокол проверки]({card}#{key.lower()})"
                evidence = f"{evidence} · {manual}" if links else manual
                status = "Автоматическая и ручная проверки" if links else "Есть протокол ручной проверки"
            if key == "J13-R3":
                status = "Важно сделать позже — независимый запуск отложен командой"
            lines.append(f"| {key}. {description} | {evidence} | [Карточка J{topic}](jury/J{topic:02d}.md) | {status} |")
        lines.append("")
    if missing:
        raise ValueError("Нет проверки или протокола: " + ", ".join(missing))
    return "\n".join(lines)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    result = render()
    if args.check:
        if not OUTPUT.exists() or OUTPUT.read_text() != result:
            raise SystemExit("Матрица устарела. Выполните python scripts/traceability.py")
    else:
        OUTPUT.write_text(result)
