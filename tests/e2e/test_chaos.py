"""Падения контейнеров. Отдельно и последовательно: pytest -m chaos -p no:randomly."""
import os
import subprocess

import pytest
import requests
from conftest import API, BANK_WEB, WEB, wait_until

pytestmark = pytest.mark.chaos
PROJECT = os.environ.get("COMPOSE_PROJECT", "alfa-vovremya")


def container(action, service):
    subprocess.run(["docker", action, f"{PROJECT}-{service}-1"], check=True, capture_output=True, timeout=60)


def healthy(service):
    """Контейнер снова готов: следующий тест не должен зависеть от того, успел ли он подняться."""
    return subprocess.run(["docker", "inspect", f"{PROJECT}-{service}-1", "--format", "{{.State.Health.Status}}"], capture_output=True, text=True, timeout=30).stdout.strip() == "healthy"


def ready():
    try:
        return requests.get(API.removesuffix("/api/v1") + "/health/ready", timeout=3).ok
    except requests.RequestException:
        return False


def test_worker_killed_during_pipeline_application_still_decided(coffee):
    app = coffee.submit("EXPRESS", 800_000, 24)
    container("kill", "worker")
    container("start", "worker")
    assert coffee.wait(app, "APPROVED", timeout=120)["status"] == "APPROVED"


def test_api_stopped_after_submit_worker_decides_without_it(coffee):
    app = coffee.submit("EXPRESS", 800_000, 24)
    container("stop", "api")
    try:
        subprocess.run(["sleep", "12"], check=True)
    finally:
        container("start", "api")
    wait_until(ready, bool, "API поднялся", 90)
    assert coffee.application(app)["status"] == "APPROVED"


def test_storage_stopped_upload_is_503_and_application_unchanged(make):
    c = make("retail")
    app = c.submit("EXPRESS", 1_000_000, 24)
    before = c.wait(app, "NEED_INFO")
    container("stop", "storage")
    try:
        c.post(f"{c.base}/applications/{app['id']}/documents", files={"file": ("s.pdf", b"%PDF-1.4 x", "application/pdf")}, data={"kind": "OTHER"}, expect=503)
        after = c.application(app)
        assert (after["status"], after["documents"]) == (before["status"], before["documents"])
    finally:
        container("start", "storage")
        wait_until(lambda: healthy("storage"), bool, "хранилище поднялось", 90)


def test_database_restarted_service_recovers(coffee):
    container("restart", "postgres")
    wait_until(ready, bool, "готовность после перезапуска БД", 90)
    assert coffee.decided(coffee.submit("EXPRESS", 800_000, 24))["status"] == "APPROVED"


def test_api_recreated_with_new_address_both_gateways_find_it():
    """Обновление на сервере пересоздаёт контейнер: адрес API другой, а входы не перезапускали."""
    import json

    name, taken = f"{PROJECT}-api-1", []
    networks = json.loads(subprocess.run(["docker", "inspect", name, "--format", "{{json .NetworkSettings.Networks}}"], check=True, capture_output=True, text=True, timeout=30).stdout)
    try:
        for net in (f"{PROJECT}_public", f"{PROJECT}_bank"):
            # Прежний адрес занимает другой контейнер — API в сети получает новый
            subprocess.run(["docker", "network", "disconnect", net, name], check=True, capture_output=True, timeout=30)
            squatter = f"squatter-{net}"
            subprocess.run(["docker", "run", "-d", "--rm", "--name", squatter, "--network", net, "--ip", networks[net]["IPAddress"], "--entrypoint", "sleep", "nginxinc/nginx-unprivileged:1.30.6-alpine", "300"],
                           check=True, capture_output=True, timeout=60)
            taken.append(squatter)
            subprocess.run(["docker", "network", "connect", "--alias", "api", net, name], check=True, capture_output=True, timeout=30)
        for base in (WEB, BANK_WEB):
            wait_until(lambda: requests.get(f"{base}/api/v1/products", timeout=10).status_code, lambda code: code == 200, f"{base} нашёл API", 30)
    finally:
        for squatter in taken:
            subprocess.run(["docker", "kill", squatter], capture_output=True, timeout=30)
        # Порт API на хосте привязан к отключённой сети: пока контейнер не перезапущен, он рвёт соединения
        container("restart", "api")
        wait_until(ready, bool, "API доступен и напрямую", 90)
