"""Падения контейнеров. Отдельно и последовательно: pytest -m chaos -p no:randomly."""
from concurrent.futures import ThreadPoolExecutor, wait
import os
import subprocess

import pytest
import requests
from conftest import API, BANK_WEB, WEB, wait_until

pytestmark = pytest.mark.chaos
PROJECT = os.environ.get("COMPOSE_PROJECT")


def container(action, service):
    if not PROJECT:
        pytest.skip("Укажите COMPOSE_PROJECT изолированного тестового стенда")
    subprocess.run(["docker", action, f"{PROJECT}-{service}-1"], check=True, capture_output=True, timeout=60)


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


def test_J7_R4_client_api_stopped_bank_and_worker_finish(coffee, analyst):
    app = coffee.submit("EXPRESS", 800_000, 24)
    bank_url = f"{BANK_WEB}/api/v1/backoffice/applications/{app['id']}"
    auth = {"Authorization": f"Bearer {analyst.token}"}
    container("stop", "api-client")
    try:
        assert requests.get(WEB + "/api/v1/products", timeout=8).status_code in (502, 503, 504)
        card = wait_until(lambda: requests.get(bank_url, headers=auth, timeout=8).json(),
                          lambda c: c.get("application", {}).get("status") == "APPROVED", "банк получил решение при остановленном клиентском API", 90)
        assert card["application"]["id"] == app["id"]
    finally:
        container("start", "api-client")
    wait_until(lambda: requests.get(WEB + "/api/v1/products", timeout=8).status_code, lambda s: s == 200, "клиентский API поднялся", 90)
    assert coffee.application(app)["status"] == "APPROVED"


# verifies: J10-R4 J10-R7 J15-R5
def test_storage_stopped_upload_is_503_and_application_unchanged(make):
    c = make("retail")
    app = c.submit("EXPRESS", 1_000_000, 24)
    before = c.wait(app, "NEED_INFO")
    other = make("coffee")
    if not PROJECT:
        pytest.skip("Укажите изолированный стенд")
    boundary = "j10-document-drill"

    def multipart():
        yield (f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"s.pdf\"\r\n"
               "Content-Type: application/pdf\r\n\r\n%PDF-1.4 ").encode()
        # Requests has written the first chunk; the file and multipart boundary are still incomplete.
        with ThreadPoolExecutor(max_workers=1) as executor:
            stopping = executor.submit(container, "stop", "storage")
            # Keep sending the file while SeaweedFS shuts down gracefully.
            while not wait([stopping], timeout=0.2).done:
                yield b" " * 2048
            stopping.result()
        yield b"demo" + f"\r\n--{boundary}--\r\n".encode()

    try:
        response = requests.post(f"{API}{c.base}/applications/{app['id']}/documents", data=multipart(),
                                 headers={"Authorization": f"Bearer {c.token}",
                                          "Content-Type": f"multipart/form-data; boundary={boundary}"}, timeout=90)
        assert response.status_code == 503, response.status_code
        after = c.application(app)
        assert (after["status"], after["documents"]) == (before["status"], before["documents"])
        accepted = other.submit("EXPRESS", 800_000, 24)
        assert other.decided(accepted)["status"] == "APPROVED"
    finally:
        container("start", "storage")


def test_database_restarted_service_recovers(coffee):
    container("restart", "postgres")
    wait_until(ready, bool, "готовность после перезапуска БД", 90)
    assert coffee.decided(coffee.submit("EXPRESS", 800_000, 24))["status"] == "APPROVED"
