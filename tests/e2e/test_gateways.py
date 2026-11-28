"""J4/J11. Матрица маршрутов проверяет nginx на обоих входах."""
import re
import subprocess

import pytest
import requests

from conftest import BANK_WEB, WEB
from test_chaos import PROJECT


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


def addresses(service):
    if not PROJECT:
        pytest.skip("Укажите COMPOSE_PROJECT изолированного тестового стенда")
    out = subprocess.run(["docker", "inspect", f"{PROJECT}-{service}-1", "--format", "{{range .NetworkSettings.Networks}}{{.IPAddress}} {{end}}"],
                         capture_output=True, text=True, check=True, timeout=30).stdout.split()
    assert out, service
    return out


def reaches(source, service, port):
    """По IP, а не по имени: DNS некоторых VPN отвечает поддельным адресом на любое имя, и проверка по имени врёт."""
    return any(subprocess.run(["docker", "exec", f"{PROJECT}-{source}-1", "nc", "-z", "-w", "2", ip, str(port)], capture_output=True, timeout=30).returncode == 0
               for ip in addresses(service))


@pytest.mark.parametrize("gateway", ["gateway-public", "gateway-bank"])
@pytest.mark.parametrize("service, port", [("postgres", 5432), ("storage", 8333), ("mock-external", 5080), ("worker", 8080), ("jobs", 8080), ("gateway-integration", 8080)])
# verifies: J11-R2
def test_gateway_cannot_reach_data_network(gateway, service, port):
    assert not reaches(gateway, service, port), f"{gateway} видит {service}"


@pytest.mark.parametrize("gateway, own, foreign", [("gateway-public", ("api-client", "api-agent"), ("api-bank", "api")), ("gateway-bank", ("api-bank",), ("api-client", "api-agent", "api"))])
# verifies: J11-R2
def test_gateway_reaches_only_its_own_api(gateway, own, foreign):
    """Контроль к проверке выше: тем же способом до своего API дойти можно."""
    assert all(reaches(gateway, service, 8080) for service in own)
    assert not any(reaches(gateway, service, 8080) for service in foreign)


# verifies: J11-R5
def test_sources_are_reachable_only_through_integration_gateway():
    assert not reaches("postgres", "mock-external", 5080)
    assert not reaches("gateway-public", "mock-external", 5080)
    assert reaches("gateway-integration", "mock-external", 5080)


@pytest.mark.parametrize("path, code", [("egrul/165552601875", 200), ("egrul/165552601875/extra", 404), ("secret", 404)])
# verifies: J11-R5
def test_integration_gateway_passes_only_listed_sources(path, code):
    if not PROJECT:
        pytest.skip("Укажите COMPOSE_PROJECT изолированного тестового стенда")
    answer = subprocess.run(["docker", "exec", f"{PROJECT}-gateway-integration-1", "sh", "-c", f"wget -S -q -O /dev/null http://127.0.0.1:8080/{path} 2>&1 | head -1"],
                            capture_output=True, text=True, timeout=30).stdout
    assert f" {code} " in answer, answer


# verifies: J11-R3 J12-R3
def test_gateway_logs_have_no_tax_numbers(coffee):
    if not PROJECT:
        pytest.skip("Укажите COMPOSE_PROJECT изолированного тестового стенда")
    requests.get(f"{WEB}/api/v1/companies/{coffee.inn}/applications", timeout=10)
    for gateway in ("gateway-public", "gateway-bank", "gateway-integration"):
        logs = subprocess.run(["docker", "logs", "--since", "2m", f"{PROJECT}-{gateway}-1"], capture_output=True, text=True, timeout=30)
        assert coffee.inn not in logs.stdout + logs.stderr, gateway
