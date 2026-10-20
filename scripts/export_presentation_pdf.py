"""Экспорт презентации docs/presentation/index.html в PDF (16:9, слайд = страница) через headless Chrome/Edge.

Запуск:  python scripts/export_presentation_pdf.py
Результат: docs/presentation/alfa-vovremya.pdf
"""

import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
HTML = ROOT / "docs" / "presentation" / "index.html"
PDF = ROOT / "docs" / "presentation" / "alfa-vovremya.pdf"

CANDIDATES = [
    r"C:\Program Files\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    "google-chrome",
    "chromium",
]


def find_browser() -> str:
    for c in CANDIDATES:
        if Path(c).exists() or shutil.which(c):
            return c
    sys.exit("Не найден Chrome/Edge для печати в PDF")


def main() -> None:
    browser = find_browser()
    subprocess.run(
        [
            browser,
            "--headless=new",
            "--disable-gpu",
            "--no-pdf-header-footer",
            "--virtual-time-budget=4000",
            f"--print-to-pdf={PDF}",
            HTML.as_uri(),
        ],
        check=True,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
    )
    print(f"PDF: {PDF} ({PDF.stat().st_size // 1024} КБ)")


if __name__ == "__main__":
    main()
