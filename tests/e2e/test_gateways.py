"""J4/J11. Матрица маршрутов проверяет nginx на обоих входах."""
import re

import pytest
import requests

from conftest import BANK_WEB, WEB


@pytest.mark.parametrize("path, public, bank", [
    ("/", 200, 404),
    ("/app/loans", 200, 404),
    ("/agent/clients", 200, 404),
    ("/backoffice/loans", 404, 200),
    ("/api/v1/products", 200, 404),
    ("/api/v1/backoffice/products", 404, 401),
    ("/api/v1/agent/me", 401, 404),
    ("/api/v1/backoffice/applications", 404, 401),
    ("/api/v1/companies/165552601875/demo-statement", 401, 404),
    ("/api/v1/demo/reset", 404, 405),
    ("/docs", 404, 404),
    ("/metrics", 404, 404),
    ("/health", 404, 404),
    ("/unknown", 404, 404),
])
# verifies: J4-R2 J11-R1
def test_route_matrix(path, public, bank):
    for origin, expected in ((WEB, public), (BANK_WEB, bank)):
        assert requests.get(origin + path, timeout=10).status_code == expected


def test_bank_demo_requires_analyst():
    # verifies: J11-R6
    for path in ("/demo/reset", "/demo/faults", "/demo/companies"):
        url = "/api/v1" + path
        assert requests.post(WEB + url, json={}, timeout=10).status_code == 404
        assert requests.post(BANK_WEB + url, json={}, timeout=10).status_code == 401


def test_gateway_assigns_request_id():
    # verifies: J11-R3
    response = requests.get(WEB + "/api/v1/products", headers={"X-Request-Id": "visitor"}, timeout=10)
    request_id = response.headers["X-Request-Id"]
    assert len(request_id) == 32 and int(request_id, 16) > 0


def test_legacy_client_link_preserves_query():
    # verifies: J4-R2
    response = requests.get(WEB + "/start?from=demo", allow_redirects=False, timeout=10)
    assert response.status_code == 308
    assert response.headers["Location"] == "/app/start?from=demo"


def test_each_gateway_serves_only_its_entry_scripts():
    # verifies: J4-R2
    for origin, path, other in ((WEB, "/", BANK_WEB), (BANK_WEB, "/backoffice/", WEB)):
        html = requests.get(origin + path, timeout=10)
        html.raise_for_status()
        entry = re.search(r'<script type="module"[^>]* src="([^"]+)"', html.text)[1]
        assert requests.get(origin + entry, timeout=10).status_code == 200
        assert requests.get(other + entry, timeout=10).status_code == 404


@pytest.mark.parametrize(("origin", "path", "connections", "forms", "workers"), [
    (WEB, "/", "'none'", "'none'", None),
    (WEB, "/app/loans", "'self'", "'self'", None),
    (WEB, "/agent/clients", "'self'", "'none'", None),
    (BANK_WEB, "/backoffice/loans", "'self'", "'self'", "'self' blob:"),
])
def test_html_has_the_policy_of_its_application(origin, path, connections, forms, workers):
    # verifies: J4-R8 J11-R3
    response = requests.get(origin + path, timeout=10)
    response.raise_for_status()
    policies = dict(i.strip().split(" ", 1) for i in response.headers["Content-Security-Policy"].split(";") if i.strip())
    assert policies["connect-src"] == connections
    assert policies["form-action"] == forms
    assert policies.get("worker-src") == workers
    assert policies["frame-ancestors"] == policies["object-src"] == "'none'"
