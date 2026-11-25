"""Резервная копия стенда и восстановление: база (pg_dump) и файлы хранилища с хешами (J10-R9).

    python scripts/backup.py save    backup/2026-11-25 [--project alfa-vovremya]
    python scripts/backup.py restore backup/2026-11-25 [--project alfa-vovremya]

save работает на живом стенде. restore заменяет данные стенда: на время останавливает api и worker, спрашивает подтверждение (--yes — без вопроса).
Нужны docker compose и запущенный стенд. Печатает время и размеры — их и записываем в отчёт.
"""

from __future__ import annotations

import os
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def compose(project: str, *args: str, **kw):
    return subprocess.run(["docker", "compose", "-p", project, *args], cwd=ROOT, check=True, **kw)


def documents(project: str, folder: Path, argument: str) -> None:
    compose(project, "run", "--rm", "--no-deps", "--user", f"{os.getuid()}:{os.getgid()}", "-v", f"{folder}:/backup", "migrator", argument, "/backup")


def size(path: Path) -> int:
    return path.stat().st_size if path.is_file() else sum(f.stat().st_size for f in path.rglob("*") if f.is_file())


def save(project: str, folder: Path) -> None:
    (folder / "files").mkdir(parents=True, exist_ok=True)
    started = time.perf_counter()
    # Сначала база: файл без записи в базе безвреден, запись без файла — потеря
    with open(folder / "database.dump", "wb") as out:
        compose(project, "exec", "-T", "postgres", "pg_dump", "-U", "alfa", "-d", "alfa", "-Fc", stdout=out)
    dumped = time.perf_counter()
    documents(project, folder / "files", "--backup-documents")
    print(f"База: {size(folder / 'database.dump'):,} байт за {dumped - started:.1f} с. Файлы: {size(folder / 'files'):,} байт за {time.perf_counter() - dumped:.1f} с")


def restore(project: str, folder: Path) -> None:
    for need in ("database.dump", "files/manifest.json"):
        if not (folder / need).exists():
            sys.exit(f"В {folder} нет {need} — это не полная копия")
    if "--yes" not in sys.argv and input(f"Данные стенда {project} будут заменены копией из {folder}. Продолжить? [да/нет] ").strip().lower() != "да":
        sys.exit("Отменено")
    started = time.perf_counter()
    compose(project, "stop", "api", "worker")
    try:
        with open(folder / "database.dump", "rb") as dump:
            compose(project, "exec", "-T", "postgres", "pg_restore", "-U", "alfa", "-d", "alfa", "--clean", "--if-exists", "--no-owner", "--single-transaction", stdin=dump)
        database = time.perf_counter()
        documents(project, folder / "files", "--restore-documents")
    finally:
        compose(project, "start", "api", "worker")
    print(f"Восстановлено: база за {database - started:.1f} с, всё вместе за {time.perf_counter() - started:.1f} с")


def main() -> None:
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    project = "alfa-vovremya"
    if "--project" in sys.argv:
        project = sys.argv[sys.argv.index("--project") + 1]
        args.remove(project)
    if len(args) != 2 or args[0] not in ("save", "restore"):
        sys.exit(__doc__)
    {"save": save, "restore": restore}[args[0]](project, Path(args[1]).resolve())


if __name__ == "__main__":
    main()
