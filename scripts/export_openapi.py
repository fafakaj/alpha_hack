"""Выгружает живой контракт API в docs/api/openapi.json — тот файл, с которым e2e «Контракт» сверяет схему целиком.

    python scripts/export_openapi.py [http://localhost:8088]

`servers` не сохраняется: адрес зависит от стенда, с которого выгружали.
"""
import json
import os
import sys
import urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TARGET = os.path.join(ROOT, "docs", "api", "openapi.json")


def canonical(doc: dict) -> dict:
    return {k: v for k, v in doc.items() if k != "servers"}


def fetch(base: str) -> dict:
    with urllib.request.urlopen(base.rstrip("/") + "/openapi/v1.json") as r:
        return json.load(r)


if __name__ == "__main__":
    doc = canonical(fetch(sys.argv[1] if len(sys.argv) > 1 else "http://localhost:8088"))
    with open(TARGET, "w", encoding="utf-8") as f:
        f.write(json.dumps(doc, ensure_ascii=False, indent=2) + "\n")
    print(f"{TARGET}: {sum(len(ops) for ops in doc['paths'].values())} методов, {len(doc.get('components', {}).get('schemas', {}))} схем")
