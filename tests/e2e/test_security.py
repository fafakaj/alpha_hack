import pytest
import requests
from conftest import API, PASSWORD

pytestmark = pytest.mark.api


@pytest.mark.smoke
def test_anonymous_opens_backoffice_is_401(anonymous):
    anonymous.get("/backoffice/applications", expect=401)


def test_anonymous_logs_in_with_wrong_password_is_401(anonymous):
    anonymous.post("/backoffice/login", {"login": "analyst", "password": "wrong"}, expect=401)


def test_stranger_guesses_cabinet_password_is_401(coffee, anonymous):
    anonymous.post(f"{coffee.base}/session", {"password": "guess-1234"}, expect=401)


def test_stranger_registers_existing_cabinet_is_409(coffee, anonymous):
    anonymous.post(f"{coffee.base}/registration", {"password": "takeover-2026"}, expect=409)


def test_client_opens_foreign_application_is_404(make):
    a, b = make("coffee"), make("coffee")
    app = a.submit("EXPRESS", 800_000, 24)
    b.get(f"{b.base}/applications/{app['id']}", expect=404)
    b.post(f"{b.base}/applications/{app['id']}/cancel", expect=404)


def test_client_uses_own_token_on_foreign_path_is_403(make):
    a, b = make("coffee"), make("coffee")
    app = a.submit("EXPRESS", 800_000, 24)
    for method, suffix in (("GET", ""), ("POST", "/offer/accept"), ("POST", "/sign")):
        b.call(method, f"{a.base}/applications/{app['id']}{suffix}", expect=403)


def test_anonymous_opens_application_is_401(coffee, anonymous):
    app = coffee.submit("EXPRESS", 800_000, 24)
    anonymous.get(f"{coffee.base}/applications/{app['id']}", expect=401)


def test_client_signs_without_approval_is_refused(make):
    c = make("retail")
    app = c.submit("GROWTH", 1_000_000, 12)
    c.wait(app, "NEED_INFO")
    c.post(f"{c.base}/applications/{app['id']}/sign", expect=422)


@pytest.mark.parametrize("kind", ["OTHER", "BANK_STATEMENT"])
def test_client_uploads_exe_named_pdf_is_refused(make, kind):
    c = make("retail")
    app = c.submit("GROWTH", 1_000_000, 12)
    c.wait(app, "NEED_INFO")
    c.post(f"{c.base}/applications/{app['id']}/documents", files={"file": ("statement.pdf", b"MZ\x00\x01", "application/pdf")}, data={"kind": kind}, expect=422)


def test_client_sends_broken_json_is_400(coffee):
    r = requests.post(f"{API}{coffee.base}/applications", data=b"{not json", headers={"Authorization": f"Bearer {coffee.token}", "Content-Type": "application/json"}, timeout=30)
    assert r.status_code == 400 and r.json()["title"]


# verifies: J5-R5
def test_client_opens_bank_and_agent_methods_is_403(coffee):
    for path in ("/backoffice/applications", "/backoffice/loans", "/backoffice/offers", "/backoffice/ai-actions", "/agent/applications"):
        coffee.get(path, expect=403)


@pytest.mark.parametrize("login,allowed", [("manager", {"/backoffice/offers"}), ("marketing", {"/backoffice/offers", "/backoffice/metrics"}), ("analyst", {"/backoffice/applications", "/backoffice/loans", "/backoffice/offers", "/backoffice/metrics"})])
# verifies: J15-R5
def test_staff_opens_screens_of_other_roles_is_403(staff, login, allowed):
    for path in ("/backoffice/applications", "/backoffice/loans", "/backoffice/offers", "/backoffice/metrics"):
        staff(login).get(path, expect=200 if path in allowed else 403)
