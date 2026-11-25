import uuid

import pytest
from conftest import PASSWORD, API, new_inn, wait_until
import requests

pytestmark = pytest.mark.api
PLEDGE = {"collateralType": "REAL_ESTATE", "collateralValue": 95_000_000}


@pytest.mark.smoke
def test_client_accepts_radar_offer_on_temporary_gap_gets_money(coffee):
    cash = coffee.get(f"{coffee.base}/cashflow")
    assert cash["gap"] and not cash["gap"]["structural"] and cash["radarOffer"]
    key = uuid.uuid4().hex
    first = coffee.submit("OVERDRAFT", cash["radarOffer"]["amount"], 12, "Кассовый разрыв", source="RADAR", key=key)
    replay = coffee.submit("OVERDRAFT", cash["radarOffer"]["amount"], 12, "Кассовый разрыв", source="RADAR", key=key, expect=200)
    assert replay["id"] == first["id"]
    app = coffee.decided(first)
    assert app["status"] == "APPROVED"
    assert coffee.accept_and_sign(app)["status"] == "DISBURSED"
    after = coffee.get(f"{coffee.base}/cashflow")
    assert after.get("radarOffer") is None and after["activeOverdraft"]["number"].startswith("К-")


def test_client_repeats_submit_with_same_key_gets_same_application(coffee):
    key = uuid.uuid4().hex
    first = coffee.submit("EXPRESS", 800_000, 24, key=key)
    again = coffee.submit("EXPRESS", 800_000, 24, key=key, expect=200)
    assert first["id"] == again["id"]


def test_client_repeats_key_with_other_amount_is_refused(coffee):
    key = uuid.uuid4().hex
    coffee.submit("EXPRESS", 800_000, 24, key=key)
    coffee.submit("EXPRESS", 900_000, 24, key=key, expect=422)


# verifies: J16-R4
def test_client_asks_second_overdraft_while_first_is_active_is_refused(coffee):
    coffee.issued("OVERDRAFT", 200_000, 12)
    problem = coffee.submit("OVERDRAFT", 200_000, 12, expect=422)
    assert "овердрафт" in problem["detail"]
    rec = coffee.post(f"{coffee.base}/recommendations", {"text": "не хватает на зарплату 400 тыс"})
    overdraft = next(p for p in rec["products"] if p["product"] == "OVERDRAFT")
    assert not overdraft["eligible"] and any("уже есть овердрафт" in reason for reason in overdraft["whyNot"])


def test_client_of_other_bank_uploads_1c_statement_gets_approval(make):
    retail = make("retail")
    app = retail.submit("EXPRESS", 1_000_000, 24, "Закупка товара")
    retail.wait(app, "NEED_INFO")
    statement = requests.get(f"{API}{retail.base}/demo-statement", headers={"Authorization": f"Bearer {retail.token}"}, timeout=30).content
    uploaded = retail.post(f"{retail.base}/applications/{app['id']}/documents", files={"file": ("kl_to_1c.txt", statement, "text/plain")}, data={"kind": "BANK_STATEMENT"})
    assert statement.startswith(b"1CClientBankExchange")
    parsed = uploaded["documents"][-1]["statement"]
    assert parsed["format"] == "CLIENT_BANK_EXCHANGE" and parsed["operations"] > 100
    decided = retail.decided(app)
    assert decided["status"] == "APPROVED" and any(check["source"] == "Выписка другого банка" for check in decided["checks"])


def test_client_of_other_bank_uploads_pdf_statement_is_told_the_format(make):
    retail = make("retail")
    app = retail.submit("EXPRESS", 1_000_000, 24)
    retail.wait(app, "NEED_INFO")
    problem = retail.post(f"{retail.base}/applications/{app['id']}/documents", files={"file": ("выписка.pdf", b"%PDF-1.7 demo", "application/pdf")}, data={"kind": "BANK_STATEMENT"}, expect=422)
    assert "1С" in problem["detail"]


def test_client_asks_recommendation_for_salary_gets_overdraft_first(make):
    r = make("logistics")
    r = r.post(f"{r.base}/recommendations", {"text": "не хватает на зарплату 400 тыс"})
    assert r["need"]["purpose"] == "CASH_GAP" and r["need"]["amount"] == 400_000
    assert r["products"][0]["product"] == "OVERDRAFT" and r["products"][0]["outcome"] == "APPROVED"
    scores = [p["score"] for p in r["products"]]
    assert scores == sorted(scores, reverse=True)


def test_client_asks_for_tender_guarantee_is_told_there_is_no_product(make):
    c = make("construction")
    assert "гарантия" in c.post(f"{c.base}/recommendations", {"text": "нужно обеспечение контракта по 44-ФЗ"})["nothingFits"]


# verifies: J14-R3
def test_client_applies_while_bureau_down_waits_and_gets_decision_after(make, analyst):
    c = make("logistics")
    analyst.post("/demo/faults", {"source": "bki", "mode": "DOWN", "inn": c.inn})
    try:
        app = c.submit("GROWTH", 25_000_000, 36, "Покупка транспорта")
        wait_until(lambda: c.application(app), lambda a: a["status"] == "ENRICHMENT" and a["enrichmentAttempts"] >= 1, "повтор запроса в БКИ")
    finally:
        analyst.post("/demo/faults", {"source": "bki", "mode": "OK", "inn": c.inn})
    decided = c.wait(app, "COUNTER_OFFER", timeout=90)
    decision = decided["decision"]
    assert decision["modelVersion"].startswith("scorecard-") and decision["dscr"] < 1
    assert decision["alternatives"] and all(a["dscr"] >= 1.09 and "pd" not in a for a in decision["alternatives"])
    assert not {"score", "pd", "riskClass"} & set(decided["decision"])  # клиенту — без внутренней оценки


def test_client_with_young_business_applies_is_rejected_with_a_plan(make):
    c = make("construction")
    app = c.decided(c.submit("EXPRESS", 3_000_000, 24, "Оборудование"))
    assert app["status"] == "REJECTED" and app["decision"]["stopFactors"] and app["decision"]["advice"]


@pytest.mark.parametrize("kind,value,expected", [("REAL_ESTATE", 95_000_000, 66_500_000), ("EQUIPMENT", 80_000_000, 40_000_000)])
def test_client_calculates_with_collateral_limit_is_ltv(make, kind, value, expected):
    c = make("factory")
    d = c.post(f"{c.base}/simulations", {"product": "SECURED", "amount": 55_000_000, "termMonths": 120, "collateral": True, "umbrella": False, "collateralType": kind, "collateralValue": value})
    assert d["maxAmountByCollateral"] == expected and d["outcome"] == "MANUAL_REVIEW"
    if kind == "EQUIPMENT":
        assert d["offer"]["amount"] <= expected
        assert any(advice.startswith("Сумму ограничивает залог") for advice in d["advice"])


def test_client_calculates_with_collateral_below_minimum_is_rejected(make):
    c = make("factory")
    d = c.post(f"{c.base}/simulations", {"product": "SECURED", "amount": 10_000_000, "termMonths": 120, "collateral": True, "umbrella": False, "collateralType": "EQUIPMENT", "collateralValue": 8_000_000})
    assert d["outcome"] == "REJECTED" and d["stopFactors"][0].startswith("Залога не хватает")


def test_client_applies_with_collateral_without_valuation_is_refused(make):
    problem = make("construction").submit("GROWTH", 5_000_000, 36, collateral=True, expect=422)
    assert "оценочную стоимость залога" in problem["detail"]
    company = make("factory")
    invalid = company.post(f"{company.base}/simulations", {"product": "SECURED", "amount": 55_000_000,
                           "termMonths": 120, "collateral": True, "umbrella": False, "collateralType": "EQUIPMENT"}, expect=422)
    assert invalid["title"]


@pytest.mark.smoke
def test_newcomer_registers_unknown_inn_gets_synthetic_profile(anonymous):
    inn = new_inn(individual=False)
    token = anonymous.post(f"/companies/{inn}/registration", {"password": PASSWORD})["accessToken"]
    profile = anonymous.get(f"/companies/{inn}", headers={"Authorization": f"Bearer {token}"})
    assert profile["bankSeesTurnover"] is False


def test_newcomer_registers_wrong_inn_is_refused(anonymous):
    for action in ("registration", "session"):
        assert anonymous.post(f"/companies/1234567890/{action}", {"password": PASSWORD}, expect=422)["title"]


def test_client_declines_offer_then_applies_again_gets_new_application(coffee):
    app = coffee.decided(coffee.submit("EXPRESS", 800_000, 24))
    coffee.post(f"{coffee.base}/applications/{app['id']}/cancel")
    assert coffee.submit("EXPRESS", 800_000, 24)["id"] != app["id"]
