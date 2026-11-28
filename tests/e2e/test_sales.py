import json
from decimal import Decimal

import pytest
from conftest import as_staff, wait_until

pytestmark = pytest.mark.api


@pytest.fixture
def offered(coffee, manager):
    coffee.call("PUT", f"{coffee.base}/offer-preferences", {"enabled": True, "softBureau": True}, expect=200)
    manager.post("/backoffice/offers/scan", {"inn": coffee.inn})
    mine = [o for o in manager.get("/backoffice/offers") if o["companyInn"] == coffee.inn]
    return coffee, next(o for o in mine if o["product"] == "OVERDRAFT")


@pytest.mark.smoke
def test_manager_scans_client_with_gap_offer_is_created(offered):
    assert offered[1]["trigger"] == "CASH_GAP" and "pd" not in offered[1]


def test_client_before_sending_sees_no_offer(offered):
    coffee, _ = offered
    assert coffee.get(f"{coffee.base}/offers") == []


@pytest.mark.browser
def test_manager_sees_factors_that_explain_offer_priority(page, offered):
    # verifies: J1-R6
    _, offer = offered
    parts = offer["priorityParts"]
    factors = [Decimal(str(parts[key])) for key in ("chance", "value", "urgency")]
    chance, value, urgency = factors
    assert offer["priority"] == parts["total"] == round(100 * chance * value * urgency)

    as_staff(page, "manager")
    name = offer.get("companyName") or f"ИНН {offer['companyInn']}"
    row = page.get_by_role("row").filter(has_text=name).filter(has_text=offer["productName"])
    row.get_by_text(" × ".join(f"{float(x):g}" for x in factors), exact=True).wait_for()


def test_client_assistant_uses_currently_visible_offers(offered, manager):
    # verifies: J1-R11 J8-R10
    coffee, offer = offered

    def preview():
        stream = coffee.post(f"{coffee.base}/assistant", {"message": "Что банк может мне предложить?"},
                             headers={"Accept": "application/x-ndjson"})
        first, final = [json.loads(line) for line in stream.splitlines()]
        assert first["mode"] == "rules"
        assert final["mode"] in ("rules", "llm")
        assert "get_my_offers" in [step["tool"] for step in first["steps"]]
        return first

    manager.post(f"/backoffice/offers/{offer['id']}/send")
    visible, = coffee.get(f"{coffee.base}/offers")
    assert visible["id"] == offer["id"]
    answer = preview()
    assert "offers" in [action["kind"] for action in answer["actions"]]
    assert visible["productName"] in answer["text"]
    rate = format((Decimal(str(visible["rate"])) * 100).normalize(), "f")
    assert f"{rate}%" in answer["text"].replace(",", ".")

    coffee.post(f"{coffee.base}/offers/{offer['id']}/dismiss", {"reason": "Другое"})
    after = preview()
    assert "offers" not in [action["kind"] for action in after["actions"]]
    assert visible["productName"] not in after["text"]


@pytest.mark.browser
def test_manager_offer_explains_who_can_see_the_risk_estimate(page, offered):
    # verifies: J1-R13 J5-R3
    _, offer = offered
    as_staff(page, "manager")
    name = offer.get("companyName") or f"ИНН {offer['companyInn']}"
    row = page.get_by_role("row").filter(has_text=name).filter(has_text=offer["productName"])
    path = "/api/v1/backoffice/offers/" + offer["id"]
    with page.expect_response(lambda response: response.url.endswith(path)) as loaded:
        row.get_by_role("button").click()
    assert loaded.value.ok
    card = page.get_by_role("region", name="Карточка предложения")
    card.get_by_text("Вероятность дефолта · Видно только кредитному аналитику банка").wait_for()
    card.get_by_role("heading", name="Аргументы").wait_for()


@pytest.mark.journey
def test_client_takes_bank_offer_gets_same_rate_and_money(offered, manager):
    coffee, offer = offered
    manager.post(f"/backoffice/offers/{offer['id']}/send")
    mine = coffee.get(f"{coffee.base}/offers")[0]
    app = coffee.decided(coffee.submit("OVERDRAFT", mine["amount"], mine["termMonths"], "Кассовый разрыв", offerId=mine["id"], source="BANK_OFFER"))
    assert app["status"] == "APPROVED" and app["decision"]["offer"]["rate"] == mine["rate"]
    coffee.accept_and_sign(app)
    wait_until(lambda: manager.get(f"/backoffice/offers/{offer['id']}")["offer"]["status"], lambda s: s == "DISBURSED", "предложение закрыто выдачей")


def test_client_dismisses_offer_with_reason_it_disappears(offered, manager):
    coffee, offer = offered
    manager.post(f"/backoffice/offers/{offer['id']}/send")
    coffee.post(f"{coffee.base}/offers/{offer['id']}/dismiss", {"reason": "Не нужно сейчас"})
    assert coffee.get(f"{coffee.base}/offers") == []


# verifies: J1-R8
def test_client_switches_offers_off_manager_cannot_send(offered, manager):
    coffee, offer = offered
    coffee.call("PUT", f"{coffee.base}/offer-preferences", {"enabled": False, "softBureau": False}, expect=200)
    manager.post(f"/backoffice/offers/{offer['id']}/send", expect=422)


def test_manager_sees_client_dismissal_reason_counted_once(offered, manager):
    # verifies: J1-R15
    coffee, offer = offered
    reason = f"Изменились планы по предложению {offer['id']}"
    manager.post(f"/backoffice/offers/{offer['id']}/send")
    coffee.post(f"{coffee.base}/offers/{offer['id']}/dismiss", {"reason": reason})
    reasons = manager.get("/backoffice/offers/metrics")["dismissReasons"]
    assert [row["count"] for row in reasons if row["reason"] == reason] == [1]


def test_manager_assigns_agent_without_access_is_refused(offered, manager):
    manager.post(f"/backoffice/offers/{offered[1]['id']}/assign", {"agentId": "agent-1"}, expect=422)


def test_analyst_sees_offers_but_launches_no_campaign(offered, analyst):
    assert offered[1]["id"] in {o["id"] for o in analyst.get("/backoffice/offers")}
    analyst.post("/backoffice/campaigns/00000000-0000-0000-0000-000000000001/launch", expect=403)
