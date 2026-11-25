"""J11: матрица «вход × путь». Разрешено только перечисленное, остальное — 404."""
import subprocess

import pytest
import requests
from conftest import BANK_WEB, WEB
from test_chaos import PROJECT

pytestmark = pytest.mark.api

# Путь: код на публичном входе, код на банковском
MATRIX = {
    "/": (200, 308),
    "/app/": (200, 404),
    "/app/applications/42": (200, 404),
    "/agent/": (200, 404),
    "/agent/clients/165552601875": (200, 404),
    "/backoffice/": (404, 200),
    "/backoffice/loans": (404, 200),
    "/api/v1/products": (200, 200),
    "/api/v1/companies": (200, 404),
    "/api/v1/ai/status": (200, 404),
    "/api/v1/agent/me": (401, 404),
    "/api/v1/companies/165552601875/applications": (401, 404),
    "/api/v1/backoffice/applications": (404, 401),
    "/api/v1/backoffice/me": (404, 401),
    "/api/v1/demo/faults": (404, 405),
    "/api/v1/companiesx": (404, 404),
    "/api/": (404, 404),
    "/metrics": (404, 404),
    "/health/ready": (404, 404),
    "/docs": (404, 404),
    "/openapi/v1.json": (404, 404),
    "/.env": (404, 404),
    "/unknown": (404, 404),
}


@pytest.mark.smoke
@pytest.mark.parametrize("path", MATRIX)
def test_gateway_opens_only_listed_paths(path):
    for base, expected in zip((WEB, BANK_WEB), MATRIX[path]):
        assert requests.get(base + path, allow_redirects=False, timeout=10).status_code == expected, base + path


@pytest.mark.parametrize("path", ["/api/v1/demo/reset", "/api/v1/demo/faults", "/api/v1/demo/companies"])
def test_anonymous_calls_demo_method_is_404_on_public_and_401_on_bank(path):
    assert requests.post(WEB + path, json={}, timeout=10).status_code == 404
    assert requests.post(BANK_WEB + path, json={}, timeout=10).status_code == 401


def test_each_application_has_its_own_content_policy():
    policies = [requests.get(url, timeout=10).headers["Content-Security-Policy"] for url in (f"{WEB}/", f"{WEB}/app/", f"{WEB}/agent/", f"{BANK_WEB}/backoffice/")]
    assert len(set(policies)) >= 3 and "connect-src 'none'" in policies[0]
    assert all("frame-ancestors 'none'" in p for p in policies)


def test_outside_request_id_is_replaced_by_gateway():
    """Подменить номер запроса снаружи нельзя: в ответе — номер, который поставил gateway."""
    for base in (WEB, BANK_WEB):
        answer = requests.get(f"{base}/api/v1/products", headers={"X-Request-Id": "forged"}, timeout=10)
        ids = answer.raw.headers.getlist("X-Request-Id")
        assert len(ids) == 1 and len(ids[0]) == 32 and ids[0] != "forged", ids


def test_public_bundle_has_no_backoffice_code():
    import re

    html = requests.get(WEB + "/", timeout=10).text
    code = "".join(requests.get(WEB + src, timeout=10).text for src in re.findall(r'src="(/assets/[^"]+)"', html))
    assert len(code) > 50_000
    for text in ("Очередь заявок", "Метрики пилота", "/backoffice", "/api/v1"):
        assert text not in code, text


def addresses(service):
    out = subprocess.run(["docker", "inspect", f"{PROJECT}-{service}-1", "--format", "{{range .NetworkSettings.Networks}}{{.IPAddress}} {{end}}"],
                         capture_output=True, text=True, check=True, timeout=30).stdout.split()
    assert out, service
    return out


def reaches(source, service, port):
    """По IP, а не по имени: DNS некоторых VPN отвечает поддельным адресом на любое имя, и проверка по имени врёт."""
    return any(subprocess.run(["docker", "exec", f"{PROJECT}-{source}-1", "nc", "-z", "-w", "2", ip, str(port)], capture_output=True, timeout=30).returncode == 0
               for ip in addresses(service))


@pytest.mark.parametrize("gateway", ["gateway-public", "gateway-bank"])
@pytest.mark.parametrize("service, port", [("postgres", 5432), ("storage", 8333), ("mock-external", 5080), ("worker", 8080), ("gateway-integration", 8080)])
def test_gateway_cannot_reach_data_network(gateway, service, port):
    assert not reaches(gateway, service, port), f"{gateway} видит {service}"


@pytest.mark.parametrize("gateway", ["gateway-public", "gateway-bank"])
def test_gateway_reaches_api(gateway):
    """Контроль к проверке выше: тем же способом до API дойти можно."""
    assert reaches(gateway, "api", 8080)


def test_bank_reaches_sources_only_through_integration_gateway():
    assert reaches("postgres", "gateway-integration", 8080)
    assert not reaches("postgres", "mock-external", 5080)


@pytest.mark.parametrize("path, code", [("egrul/165552601875", 200), ("egrul/165552601875/extra", 404), ("secret", 404)])
def test_integration_gateway_passes_only_listed_sources(path, code):
    answer = subprocess.run(
        ["docker", "exec", f"{PROJECT}-postgres-1", "sh", "-c", f"wget -S -q -O /dev/null http://gateway-integration:8080/{path} 2>&1 | head -1"],
        capture_output=True, text=True, timeout=30).stdout
    assert (f" {code} " in answer) or (code == 404 and "404" in answer), answer


def test_gateway_logs_have_no_tax_numbers(coffee):
    requests.get(f"{WEB}/api/v1/companies/{coffee.inn}/applications", timeout=10)
    for gateway in ("gateway-public", "gateway-integration"):
        logs = subprocess.run(["docker", "logs", "--since", "2m", f"{PROJECT}-{gateway}-1"], capture_output=True, text=True, timeout=30)
        assert coffee.inn not in logs.stdout + logs.stderr, gateway
