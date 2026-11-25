"""Выгружает живой контракт API в docs/api: openapi.json (OpenAPI 3.1) и openapi-3.0.json — для инструментов, которые 3.1 не читают.
С этими файлами контрактный тест OpenApiContractTests и e2e «Контракт» сверяют схему целиком.

    python scripts/export_openapi.py [http://localhost:8088]

`servers` не сохраняется: адрес зависит от стенда, с которого выгружали.
"""
import json
import os
import sys
import urllib.request

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DOCUMENTS = {"v1": "openapi.json", "v1-3.0": "openapi-3.0.json"}


def canonical(doc: dict) -> dict:
    return {k: v for k, v in doc.items() if k != "servers"}


def fetch(base: str, document: str = "v1") -> dict:
    with urllib.request.urlopen(f"{base.rstrip('/')}/openapi/{document}.json") as r:
        return json.load(r)


if __name__ == "__main__":
    base = sys.argv[1] if len(sys.argv) > 1 else "http://localhost:8088"
    for document, name in DOCUMENTS.items():
        doc = canonical(fetch(base, document))
        target = os.path.join(ROOT, "docs", "api", name)
        with open(target, "w", encoding="utf-8") as f:
            f.write(json.dumps(doc, ensure_ascii=False, indent=2) + "\n")
        print(f"{target}: OpenAPI {doc['openapi']}, {sum(len(ops) for ops in doc['paths'].values())} методов, {len(doc.get('components', {}).get('schemas', {}))} схем")
