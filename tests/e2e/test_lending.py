import uuid

import pytest
from conftest import wait_until

pytestmark = pytest.mark.api
PDF = {"file": ("акт.pdf", b"%PDF-1.4 x", "application/pdf")}
PLAN = [{"no": 1, "amount": 20_000_000, "month": 0, "purpose": "Станки", "document": "Договор"}, {"no": 2, "amount": 15_000_000, "month": 3, "purpose": "Монтаж", "document": "Акт"}, {"no": 3, "amount": 10_000_000, "month": 6, "purpose": "Пуск", "document": "Акт пуска"}]


@pytest.fixture
def loan(coffee):
    return coffee.issued()


@pytest.mark.smoke
def test_client_pays_on_time_loan_has_no_penalty(coffee, loan, analyst):
    after = analyst.advance(loan, "PAY", months=1)
    assert (after["status"], after["paymentsPaid"], after["penaltyDue"]) == ("ACTIVE", 1, 0)


def test_client_misses_payment_gets_penalty_and_stop_factor(coffee, loan, analyst):
    analyst.advance(loan, "MISS", months=1)
    late = analyst.advance(loan, "MISS", days=10)
    assert late["status"] == "OVERDUE" and late["daysPastDue"] == 10 and late["penaltyDue"] > 0
    sim = coffee.post(f"{coffee.base}/simulations", {"product": "GROWTH", "amount": 1_500_000, "termMonths": 24, "collateral": False, "umbrella": False})
    assert any(loan["number"] in s for s in sim["stopFactors"])


def test_client_pays_twice_with_same_key_is_charged_once(coffee, loan):
    key = uuid.uuid4().hex
    first, again = coffee.pay(loan, 10_000, key), coffee.pay(loan, 10_000, key)
    assert len(first["operations"]) == len(again["operations"])


def test_client_opens_foreign_loan_is_404(coffee, loan, make):
    # verifies: J14-R2
    other = make("coffee")
    assert coffee.inn != other.inn
    assert coffee.get(f"{coffee.base}/loans/{loan['id']}")["loan"]["id"] == loan["id"]
    other.get(f"{other.base}/loans/{loan['id']}", expect=404)


def test_client_moves_time_is_403(coffee, loan, anonymous):
    anonymous.post(f"/demo/loans/{loan['id']}/advance", {"months": 1, "behaviour": "PAY"}, expect=401)
    coffee.post(f"/demo/loans/{loan['id']}/advance", {"months": 1, "behaviour": "PAY"}, expect=403)


def test_client_repays_early_in_full_loan_closes_and_saves(coffee, loan, analyst):
    analyst.advance(loan, "PAY", months=1)
    path = f"{coffee.base}/loans/{loan['id']}/early-repayment"
    quote = coffee.post(path + "/quote", {"mode": "SHORTER_TERM"})
    assert quote["saving"] > 0
    closed = coffee.post(path, {"mode": "SHORTER_TERM", "expectedTotal": quote["total"]}, headers={"Idempotency-Key": uuid.uuid4().hex})
    assert closed["loan"]["status"] == "CLOSED"


def test_client_repays_early_on_stale_quote_is_refused(coffee, loan, analyst):
    path = f"{coffee.base}/loans/{loan['id']}/early-repayment"
    quote = coffee.post(path + "/quote", {"mode": "SHORTER_TERM"})
    analyst.advance(loan, "PAY", days=3)
    coffee.post(path, {"mode": "SHORTER_TERM", "expectedTotal": quote["total"]}, headers={"Idempotency-Key": uuid.uuid4().hex}, expect=422)


# verifies: J3-R14
def test_client_income_drops_signal_comes_before_due_date(coffee, loan, analyst):
    analyst.post("/demo/income", {"inn": coffee.inn, "factor": 0.2})
    card = coffee.get(f"{coffee.base}/loans/{loan['id']}")["loan"]
    signal = next(s for s in card["signals"] if s["code"] == "INCOME_DROP")
    assert signal["raisedOn"] < card["nextStep"]["on"]
    assert any("К-" in n["title"] for n in coffee.get(f"{coffee.base}/notifications")["items"])


# verifies: J3-R14
def test_client_spends_loan_and_income_stops_shortage_signal_comes_before_due_date(coffee, loan, analyst):
    # verifies: J3-R13 J3-R14
    analyst.post("/demo/income", {"inn": coffee.inn, "factor": 0, "spent": loan["approvedAmount"]})
    card = coffee.get(f"{coffee.base}/loans/{loan['id']}")["loan"]
    signal = next(s for s in card["signals"] if s["code"] == "SHORT_FOR_PAYMENT")
    assert signal["level"] == "RED" and signal["raisedOn"] < card["nextStep"]["on"]


def test_client_income_recovers_signal_closes_itself(coffee, loan, analyst):
    analyst.post("/demo/income", {"inn": coffee.inn, "factor": 0.2})
    analyst.post("/demo/income", {"inn": coffee.inn, "factor": 1})
    assert coffee.get(f"{coffee.base}/loans/{loan['id']}")["loan"]["signals"] == []


def test_analyst_approves_new_schedule_for_overdue_loan_payment_falls(coffee, loan, analyst):
    analyst.advance(loan, "MISS", months=1)
    analyst.advance(loan, "MISS", days=5)
    asked = coffee.post(f"{coffee.base}/loans/{loan['id']}/restructurings", {"graceMonths": 2, "extendMonths": 6, "reason": "Спад"})
    rid = asked["restructurings"][0]["id"]
    card = analyst.get(f"/backoffice/loans/{loan['id']}")
    assert card["restructuringDscr"] > 1
    done = analyst.post(f"/backoffice/loans/{loan['id']}/restructurings/{rid}/decision", {"approve": True})
    assert done["details"]["loan"]["status"] == "RESTRUCTURED" and done["discrepancies"] == []


def test_analyst_reverses_payment_balance_returns(coffee, loan, analyst):
    paid = coffee.pay(loan, 50_000)
    back = analyst.post(f"/backoffice/loans/{loan['id']}/operations/{paid['operations'][0]['id']}/reversal", {"reason": "Ошибка"})
    assert back["details"]["loan"]["advanceBalance"] == 0 and back["discrepancies"] == []


def test_client_draws_overdraft_pays_interest_only_for_days_used(coffee, analyst):
    loan = coffee.issued("OVERDRAFT", 200_000, 12)
    coffee.post(f"{coffee.base}/loans/{loan['id']}/draws", {"amount": 100_000}, headers={"Idempotency-Key": uuid.uuid4().hex})
    after = analyst.advance(loan, "MISS", days=10)
    assert after["availableLimit"] == 100_000
    assert after["overdraftDebt"] == pytest.approx(100_000 + 10 * round(100_000 * loan["rate"] / 365, 2), abs=0.01)


def test_client_exports_operations_csv_opens_in_excel(coffee, loan):
    csv = coffee.get(f"{coffee.base}/loans/{loan['id']}/export?kind=operations")
    assert "Выдача" in csv and ";" in csv


def _tranche_loan(make, staff):
    c = make("factory")
    app = c.wait(c.submit("SECURED", 45_000_000, 120, "Модернизация производства", collateral=True, collateralType="REAL_ESTATE", collateralValue=95_000_000, tranches=PLAN), "MANUAL_REVIEW")
    assert staff("analyst").decide(app, "APPROVE")["status"] in ("APPROVED", "MANUAL_REVIEW")
    if c.application(app)["status"] != "APPROVED":
        staff("analyst2").decide(app, "APPROVE")
    c.accept_and_sign(app)
    return c, c.loan(app)["loan"]


@pytest.mark.journey
def test_client_takes_second_tranche_with_documents_interest_grows(make, staff):
    c, loan = _tranche_loan(make, staff)
    assert loan["principalOutstanding"] == 20_000_000 and loan["undrawnAmount"] == 25_000_000
    path = f"{c.base}/loans/{loan['id']}/tranches"
    assert "документ" in c.post(f"{path}/2/request", expect=422)["detail"].lower()
    c.post(f"{path}/1/documents", files=PDF, data={"kind": "USAGE_PROOF"})
    c.post(f"{path}/2/documents", files=PDF, data={"kind": "BASIS"})
    c.post(f"{path}/2/request")
    done = staff("analyst").post(f"/backoffice/loans/{loan['id']}/tranches/2/decision", {"verdict": "APPROVE"})
    assert done["details"]["loan"]["principalOutstanding"] == 35_000_000 and done["discrepancies"] == []


def test_client_gives_up_tranche_fee_is_not_charged_any_more(make, staff):
    c, loan = _tranche_loan(make, staff)
    for no in (2, 3):
        after = c.post(f"{c.base}/loans/{loan['id']}/tranches/{no}/cancel")
    assert after["loan"]["undrawnAmount"] == 0 and all(p["fee"] == 0 for p in after["schedule"])


@pytest.mark.parametrize("purpose,advice", [("Модернизация производства", "PARTS"), ("Покупка недвижимости", "SINGLE")])
def test_client_asks_tranche_advice_depends_on_purpose(make, purpose, advice):
    c = make("factory")
    r = c.post(f"{c.base}/tranche-advice", {"product": "SECURED", "amount": 45_000_000, "termMonths": 60, "purpose": purpose})
    assert r["advice"] == advice and r["isExample"] is True


def test_bank_counts_reason_of_submitted_tranche_choice_once(make, analyst):
    # verifies: J2-R20
    company = make("logistics")
    reason = f"Один платёж по договору {uuid.uuid4().hex}"
    request = {"product": "GROWTH", "amount": 10_000_000, "termMonths": 36, "purpose": "Расширение производства"}
    advice = company.post(f"{company.base}/tranche-advice", request)
    assert advice["advice"] == "PARTS"
    choice = {"advice": advice["advice"], "benefit": advice["benefit"], "choice": "DECLINED", "reason": reason}
    key = uuid.uuid4().hex
    first = company.submit("GROWTH", 10_000_000, 36, purpose=request["purpose"], trancheAdvice=choice, key=key)
    again = company.submit("GROWTH", 10_000_000, 36, expect=200, purpose=request["purpose"], trancheAdvice=choice, key=key)
    assert first["id"] == again["id"]
    stats = analyst.get("/backoffice/metrics")["trancheAdvice"]
    assert {"reason": reason, "count": 1} in stats["declineReasons"]
    assert stats["declined"] >= 1 and stats["averageBenefit"] is not None


@pytest.mark.journey
def test_loan_lives_from_issue_to_close(coffee, loan, analyst):
    app = coffee.application({"id": loan["applicationId"]})
    offer = app["decision"]["offer"]
    assert (loan["status"], loan["principalOutstanding"], loan["nextStep"]["amount"]) == ("ACTIVE", offer["amount"], offer["monthlyPayment"])
    analyst.advance(loan, "PAY", months=1)
    analyst.advance(loan, "MISS", months=1)
    late = analyst.advance(loan, "MISS", days=10)
    def delayed_ids():
        return {item["id"] for item in analyst.get("/backoffice/loans?delay=UP_TO30")["loans"]}

    assert loan["id"] in delayed_ids()
    key = uuid.uuid4().hex
    paid = coffee.pay(loan, late["dueNow"], key)
    repeated = coffee.pay(loan, late["dueNow"], key)
    assert paid["loan"]["status"] == "ACTIVE" and paid["loan"]["dueNow"] == 0
    assert len(repeated["operations"]) == len(paid["operations"])
    assert loan["id"] not in delayed_ids()
    assert analyst.get(f"/backoffice/loans/{loan['id']}")["discrepancies"] == []
    closed = analyst.advance(loan, "PAY", months=24)
    assert closed["status"] == "CLOSED"
    assert analyst.get(f"/backoffice/loans/{loan['id']}")["discrepancies"] == []
