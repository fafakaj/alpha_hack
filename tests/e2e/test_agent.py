"""У каждого сценария свой клиент. Подтверждения проходят через его кабинет."""
import os

import pytest
from conftest import CONSENTS, Http, wait_until

pytestmark = pytest.mark.api


@pytest.fixture
def agent(anonymous, log):
    login = {"login": os.getenv("AGENT_LOGIN", "sokolova"), "password": os.getenv("AGENT_PASSWORD", "alfa-demo")}
    session = anonymous.post("/agent/login", login)
    return Http(log, session["accessToken"])


@pytest.fixture
def mandate(agent, coffee):
    pending = agent.post("/agent/mandates", {
        "inn": coffee.inn, "termDays": 30, "rights": ["VIEW_APPLICATIONS", "PREPARE_APPLICATIONS"],
    })
    return f"{coffee.base}/mandates/{pending['id']}"


@pytest.fixture
def active_draft(agent, coffee, mandate):
    coffee.post(mandate + "/confirm")
    portfolio = f"/agent/clients/{coffee.inn}/applications"
    draft = agent.post(portfolio, {"product": "EXPRESS", "amount": 450_000, "termMonths": 24,
                                   "purpose": "Кофемашина", "collateral": False, "umbrella": False})
    return draft, f"{portfolio}/{draft['id']}"


def send_checked(agent, draft, path):
    revision = draft["agent"]["revision"]
    checks = wait_until(lambda: agent.get(path + "/checks"),
                        lambda r: r["revision"] == revision and len(r["items"]) == 8
                        and all(item["status"] in {"WARNING", "PASSED"} for item in r["items"]),
                        "проверки текущей редакции")
    return agent.post(f"{path}/send?expectedRevision={revision}&checkToken={checks['token']}&acknowledgeWarnings=true")


def test_agent_logs_in_and_reads_own_profile(agent):
    assert agent.get("/agent/me")["id"]


def test_client_receives_checked_draft_with_selected_amount(agent, coffee, active_draft):
    # verifies: J8-R6
    draft, path = active_draft
    assert send_checked(agent, draft, path)["status"] == "AWAITING_CLIENT"
    received = coffee.application(draft)
    assert (received["id"], received["amount"], received["agent"]["revision"]) == (
        draft["id"], 450_000, draft["agent"]["revision"])


def test_client_revokes_access_to_existing_draft(agent, coffee, active_draft, mandate):
    draft, path = active_draft
    assert agent.get(path)["id"] == draft["id"]
    coffee.post(mandate + "/revoke")
    agent.get(path, expect=404)
    assert all(a["id"] != draft["id"] for a in agent.get("/agent/applications"))


@pytest.mark.journey
def test_agent_receives_one_commission_after_client_signs(agent, coffee, active_draft):
    # verifies: J14-R6
    draft, path = active_draft
    sent = send_checked(agent, draft, path)
    submitted = coffee.post(f"{coffee.base}/applications/{draft['id']}/confirm",
                            {"revision": sent["agent"]["revision"], "consents": CONSENTS})
    assert coffee.decided(submitted)["status"] in {"APPROVED", "COUNTER_OFFER"}
    coffee.accept_and_sign(submitted)
    assert agent.get(path + "/loan")["status"] == "ACTIVE"
    commissions = [c for c in agent.get("/agent/commissions") if c["applicationId"] == draft["id"]]
    assert len(commissions) == 1 and commissions[0]["amount"] > 0


def test_anonymous_opens_agent_methods_is_401(anonymous):
    anonymous.get("/agent/applications", expect=401)


def test_client_opens_agent_methods_is_403(coffee):
    coffee.get("/agent/applications", expect=403)


def test_new_client_has_no_agent_access(coffee):
    assert coffee.get(f"{coffee.base}/mandates") == []


def test_client_confirms_unknown_access_is_404(coffee):
    coffee.post(f"{coffee.base}/mandates/00000000-0000-0000-0000-000000000001/confirm", expect=404)
