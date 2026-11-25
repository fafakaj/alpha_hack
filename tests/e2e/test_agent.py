"""Агентский канал через API: границы ролей и полный путь «запрос доступа → выдача → отзыв». Компания у каждого теста своя."""
import uuid

import pytest
from conftest import CONSENTS, wait_until

pytestmark = pytest.mark.api
RIGHTS = ["VIEW_APPLICATIONS", "PREPARE_APPLICATIONS", "UPLOAD_DOCUMENTS"]
TERMS = {"product": "EXPRESS", "amount": 500_000, "termMonths": 24, "purpose": "Кофемашина для второй стойки", "collateral": False, "umbrella": False}


def mandate(agent, company):
    asked = agent.post("/agent/mandates", {"inn": company.inn, "termDays": 30, "rights": RIGHTS})
    assert asked["status"] == "PENDING"
    assert company.post(f"{company.base}/mandates/{asked['id']}/confirm")["status"] == "ACTIVE"
    return asked


def portfolio(company):
    return f"/agent/clients/{company.inn}/applications"


def checked(agent, draft_path, revision):
    """Восемь фоновых проверок этой редакции."""
    done = wait_until(
        lambda: agent.get(f"{draft_path}/checks"),
        lambda c: c["revision"] == revision and len(c["items"]) == 8 and all(i["status"] not in ("QUEUED", "RUNNING", "SUPERSEDED") for i in c["items"]),
        "проверки черновика", 60)
    assert all(i["status"] in ("PASSED", "WARNING") for i in done["items"]), done["items"]
    return done


def send(agent, draft_path, checks, acknowledge=True, expect=200):
    return agent.post(f"{draft_path}/send?expectedRevision={checks['revision']}&checkToken={checks['token']}&acknowledgeWarnings={str(acknowledge).lower()}", expect=expect)


def docs_status(checks):
    return next(i["status"] for i in checks["items"] if i["gate"] == "DOCS_READY")


def test_anonymous_opens_agent_methods_is_401(anonymous):
    anonymous.get("/agent/applications", expect=401)


def test_client_opens_agent_methods_is_403(coffee):
    coffee.get("/agent/applications", expect=403)


def test_agent_opens_client_and_bank_methods_is_403(agent, coffee):
    agent.get(f"{coffee.base}/applications", expect=403)
    agent.get("/backoffice/applications", expect=403)


def test_agents_have_different_identities(agent, other_agent):
    assert agent.get("/agent/me")["id"] != other_agent.get("/agent/me")["id"]


def test_new_client_has_no_agent_access(coffee):
    assert coffee.get(f"{coffee.base}/mandates") == []


def test_client_confirms_unknown_access_is_404(coffee):
    coffee.post(f"{coffee.base}/mandates/00000000-0000-0000-0000-000000000001/confirm", expect=404)


def test_agent_prepares_application_before_client_consent_is_404(agent, coffee):
    agent.post("/agent/mandates", {"inn": coffee.inn, "termDays": 30, "rights": RIGHTS})
    agent.post(portfolio(coffee), TERMS, expect=404)


def test_agent_repeats_draft_with_same_key_creates_one(agent, coffee):
    mandate(agent, coffee)
    key = {"Idempotency-Key": str(uuid.uuid4())}
    first = agent.post(portfolio(coffee), TERMS, headers=key)
    assert agent.post(portfolio(coffee), TERMS, headers=key)["id"] == first["id"]


def test_draft_is_hidden_from_client_and_other_agent(agent, other_agent, coffee):
    mandate(agent, coffee)
    draft = agent.post(portfolio(coffee), TERMS, headers={"Idempotency-Key": str(uuid.uuid4())})
    other_agent.get(f"{portfolio(coffee)}/{draft['id']}", expect=404)
    coffee.get(f"{coffee.base}/applications/{draft['id']}", expect=404)
    assert all(a["id"] != draft["id"] for a in coffee.get(f"{coffee.base}/applications"))


def test_agent_attaches_document_old_checks_do_not_send(agent, coffee):
    mandate(agent, coffee)
    draft = agent.post(portfolio(coffee), TERMS, headers={"Idempotency-Key": str(uuid.uuid4())})
    path = f"{portfolio(coffee)}/{draft['id']}"
    before = checked(agent, path, draft["agent"]["revision"])
    assert docs_status(before) == "WARNING"
    send(agent, path, before, acknowledge=False, expect=422)
    uploaded = agent.post(f"{path}/documents", files={"file": ("invoice.pdf", b"%PDF-1.7 invoice", "application/pdf")}, data={"kind": "OTHER"})
    after = checked(agent, path, uploaded["agent"]["revision"])
    assert docs_status(after) == "PASSED"
    send(agent, path, before, expect=409)
    assert send(agent, path, after)["status"] == "AWAITING_CLIENT"


def test_client_confirms_only_current_revision_with_all_consents(agent, coffee):
    mandate(agent, coffee)
    draft = agent.post(portfolio(coffee), TERMS, headers={"Idempotency-Key": str(uuid.uuid4())})
    path, mine = f"{portfolio(coffee)}/{draft['id']}", f"{coffee.base}/applications/{draft['id']}"
    old = draft["agent"]["revision"]
    send(agent, path, checked(agent, path, old))
    coffee.post(f"{mine}/return", {"revision": old, "comment": "Уменьшите сумму до 450 тыс. ₽"})
    latest = agent.call("PUT", path, {**TERMS, "amount": 450_000}, expect=200)["agent"]["revision"]
    assert latest > old
    send(agent, path, checked(agent, path, latest))
    coffee.post(f"{mine}/confirm", {"revision": old, "consents": CONSENTS}, expect=409)
    coffee.post(f"{mine}/confirm", {"revision": latest, "consents": {**CONSENTS, "taxData": False}}, expect=422)
    confirmed = coffee.post(f"{mine}/confirm", {"revision": latest, "consents": CONSENTS})
    assert confirmed["status"] == "SUBMITTED" and confirmed["amount"] == 450_000


@pytest.mark.journey
def test_agent_channel_from_access_request_to_commission_and_revocation(agent, coffee):
    access = mandate(agent, coffee)
    draft = agent.post(portfolio(coffee), TERMS, headers={"Idempotency-Key": str(uuid.uuid4())})
    path, mine = f"{portfolio(coffee)}/{draft['id']}", f"{coffee.base}/applications/{draft['id']}"
    send(agent, path, checked(agent, path, draft["agent"]["revision"]))
    coffee.post(f"{mine}/confirm", {"revision": draft["agent"]["revision"], "consents": CONSENTS})
    assert coffee.decided(draft)["status"] in ("APPROVED", "COUNTER_OFFER")
    agent.post(f"{mine}/offer/accept", expect=403)
    coffee.accept_and_sign(draft)
    assert agent.get(f"{path}/loan")["status"] == "ACTIVE"
    paid = [c for c in agent.get("/agent/commissions") if c["applicationId"] == draft["id"]]
    assert len(paid) == 1 and paid[0]["amount"] > 0
    assert {"AGENT", "CLIENT", "SYSTEM"} <= {e["role"] for e in agent.get(path)["history"]}
    assert coffee.post(f"{coffee.base}/mandates/{access['id']}/revoke")["status"] == "REVOKED"
    agent.get(path, expect=404)
    assert all(a["id"] != draft["id"] for a in agent.get("/agent/applications"))
