import pytest

pytestmark = pytest.mark.api
PLEDGE = {"collateral": True, "collateralType": "REAL_ESTATE", "collateralValue": 95_000_000}


@pytest.fixture
def waiting(make):
    """Заявка завода, которую ждёт аналитик."""
    c = make("factory")
    return c, c.wait(c.submit("SECURED", 50_000_000, 120, "Модернизация производства", **PLEDGE), "MANUAL_REVIEW")


@pytest.mark.smoke
def test_analyst_opens_card_sees_bureau_snapshot(waiting, analyst):
    card = analyst.get(f"/backoffice/applications/{waiting[1]['id']}")
    assert card["snapshot"]["bureau"] is not None and len(card["application"]["checks"]) == 7


def test_analyst_sends_counteroffer_within_policy_client_sees_it(waiting, analyst):
    client, app = waiting
    decided = analyst.decide(app, "COUNTER_OFFER", amount=45_000_000, termMonths=96, rate=0.21)
    assert decided["decision"]["decidedBy"] == "UNDERWRITER" and decided["history"][-1]["actor"].startswith("Андеррайтер")
    offer = client.application(app)["decision"]["offer"]
    assert (decided["status"], offer["amount"], offer["termMonths"]) == ("COUNTER_OFFER", 45_000_000, 96)
    assert len(decided["checks"]) == 7


def test_analyst_sends_counteroffer_with_wild_rate_is_refused(waiting, analyst):
    analyst.decide(waiting[1], "COUNTER_OFFER", expect=422, amount=45_000_000, rate=0.9)


def test_analyst_approves_on_other_terms_is_refused(waiting, analyst):
    analyst.decide(waiting[1], "APPROVE", expect=422, amount=10_000_000, termMonths=24)


def test_analyst_four_eyes_second_employee_confirms(waiting, staff):
    first, second = staff("analyst"), staff("analyst2")
    pending = first.decide(waiting[1], "APPROVE")
    assert pending["status"] == "MANUAL_REVIEW" and pending["pendingDecision"]["verdict"] == "APPROVE"
    assert "другой сотрудник" in first.decide(waiting[1], "APPROVE", expect=422)["detail"]
    approved = second.decide(waiting[1], "APPROVE")
    assert approved["status"] == "APPROVED" and approved.get("pendingDecision") is None
    assert len({h["actor"] for h in approved["history"] if h["actor"].startswith("Андеррайтер")}) == 2


def test_analyst_asks_document_client_uploads_application_returns(waiting, analyst):
    client, app = waiting
    analyst.decide(app, "REQUEST_INFO")
    client.wait(app, "NEED_INFO")
    client.post(f"{client.base}/applications/{app['id']}/documents", files={"file": ("отчёт.pdf", b"%PDF-1.4 x", "application/pdf")}, data={"kind": "OTHER"})
    client.wait(app, "MANUAL_REVIEW")


# verifies: J10-R5
def test_analyst_downloads_client_document_gets_the_same_bytes(waiting, analyst, make):
    import requests
    from conftest import API

    client, app = waiting
    body = client.post(f"{client.base}/applications/{app['id']}/documents", files={"file": ("оценка.pdf", b"%PDF-1.4 valuation", "application/pdf")}, data={"kind": "OTHER"})
    url = f"{API}/backoffice/applications/{app['id']}/documents/{body['documents'][-1]['id']}"
    assert requests.get(url, headers={"Authorization": f"Bearer {analyst.token}"}, timeout=30).content == b"%PDF-1.4 valuation"
    second_client = make("factory")
    second = second_client.submit("SECURED", 50_000_000, 120, "Закупка оборудования", **PLEDGE)
    other_application = f"{API}/backoffice/applications/{second['id']}/documents/{body['documents'][-1]['id']}"
    assert requests.get(other_application, headers={"Authorization": f"Bearer {analyst.token}"}, timeout=30).status_code == 404
