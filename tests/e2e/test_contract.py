import json
import os
import pathlib

import pytest
import requests
from conftest import API

pytestmark = pytest.mark.api
ROOT = pathlib.Path(__file__).resolve().parents[2]
METHODS = ("get", "post", "put", "patch", "delete")


def _methods(doc):
    return {(m.upper(), p) for p, ops in doc["paths"].items() for m in ops if m in METHODS}


@pytest.fixture(scope="module")
def live():
    return requests.get(API.removesuffix("/api/v1") + "/openapi/v1.json", timeout=30).json()


# verifies: J6-R4
# verifies: J8-R3
def test_contract_live_openapi_equals_saved_file(live):
    saved = json.loads((ROOT / "docs/api/openapi.json").read_text())
    live, saved = ({k: v for k, v in d.items() if k != "servers"} for d in (live, saved))
    assert live == saved, "перевыгрузите: python scripts/export_openapi.py"


# verifies: J6-R4
# verifies: J8-R3
def test_contract_postman_covers_every_method(live):
    def requests_of(items):
        for item in items:
            yield from requests_of(item["item"]) if "item" in item else [item["request"]]

    collection = json.loads((ROOT / "docs/api/alfa-vovremya.postman_collection.json").read_text())
    covered = {(r["method"], (r["url"] if isinstance(r["url"], str) else r["url"]["raw"]).split("}}", 1)[-1].split("?")[0]) for r in requests_of(collection["item"])}

    def same(path, url):
        a, b = path.split("/"), url.split("/")
        return len(a) == len(b) and all(x == y or x.startswith("{") for x, y in zip(a, b))

    assert not sorted(f"{m} {p}" for m, p in _methods(live) if not any(m == cm and same(p, cu) for cm, cu in covered))
