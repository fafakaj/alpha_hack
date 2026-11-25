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


def preserve_property_order(value, previous):
    """Порядок ключей JSON свободный. Сохраняем его при выгрузке для читаемого diff."""
    if isinstance(value, dict) and isinstance(previous, dict):
        keys = [key for key in previous if key in value] + [key for key in value if key not in previous]
        return {key: preserve_property_order(value[key], previous.get(key)) for key in keys}
    return value


if __name__ == "__main__":
    base = sys.argv[1] if len(sys.argv) > 1 else "http://localhost:8088"
    for document, name in DOCUMENTS.items():
        doc = canonical(fetch(base, document))
        target = os.path.join(ROOT, "docs", "api", name)
        if os.path.exists(target):
            with open(target, encoding="utf-8") as previous:
                doc = preserve_property_order(doc, json.load(previous))
        with open(target, "w", encoding="utf-8") as f:
            f.write(json.dumps(doc, ensure_ascii=False, indent=2) + "\n")
        print(f"{target}: OpenAPI {doc['openapi']}, {sum(len(ops) for ops in doc['paths'].values())} методов, {len(doc.get('components', {}).get('schemas', {}))} схем")
