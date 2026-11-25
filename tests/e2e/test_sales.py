import pytest
from conftest import wait_until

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


def test_client_switches_offers_off_manager_cannot_send(offered, manager):
    coffee, offer = offered
    coffee.call("PUT", f"{coffee.base}/offer-preferences", {"enabled": False, "softBureau": False}, expect=200)
    manager.post(f"/backoffice/offers/{offer['id']}/send", expect=422)


def test_manager_assigns_agent_without_access_is_refused(offered, manager):
    manager.post(f"/backoffice/offers/{offered[1]['id']}/assign", {"agentId": "agent-1"}, expect=422)


def test_analyst_sends_offer_is_403(offered, analyst):
    analyst.post(f"/backoffice/offers/{offered[1]['id']}/send", expect=403)
