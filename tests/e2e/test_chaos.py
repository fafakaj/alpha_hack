"""Падения контейнеров. Отдельно и последовательно: pytest -m chaos -p no:randomly."""
import os
import subprocess

import pytest
import requests
from conftest import API, wait_until

pytestmark = pytest.mark.chaos
PROJECT = os.environ.get("COMPOSE_PROJECT", "alfa-vovremya")


def container(action, service):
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
    finally:
        container("start", "storage")
    wait_until(ready, bool, "готовность после возврата S3", 90)
    after = c.application(app)
    assert (after["status"], after["documents"]) == (before["status"], before["documents"])


def test_object_storage_restarted_service_recovers(coffee):
    container("restart", "storage")
    wait_until(ready, bool, "готовность после перезапуска S3", 90)
    assert coffee.decided(coffee.submit("EXPRESS", 800_000, 24))["status"] == "APPROVED"
