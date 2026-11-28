"""У каждого сценария свой клиент. Подтверждения проходят через его кабинет."""
import json
import os
import uuid

import pytest
from playwright.sync_api import expect
from conftest import CONSENTS, PASSWORD, WEB, Http, wait_until

pytestmark = pytest.mark.api


@pytest.fixture
def agent(anonymous, log):
    login = {"login": os.getenv("AGENT_LOGIN", "sokolova"), "password": os.getenv("AGENT_PASSWORD", "alfa-demo")}
    session = anonymous.post("/agent/login", login)
    return Http(log, session["accessToken"])


@pytest.fixture
def mandate(agent, coffee):
    pending = agent.post("/agent/mandates", {
        "inn": coffee.inn, "termDays": 30, "rights": ["VIEW_APPLICATIONS", "PREPARE_APPLICATIONS", "UPLOAD_DOCUMENTS"],
    })
    assert pending["status"] == "PENDING"
    return f"{coffee.base}/mandates/{pending['id']}"


@pytest.fixture
def active_draft(agent, coffee, mandate):
    coffee.post(mandate + "/confirm")
    portfolio = f"/agent/clients/{coffee.inn}/applications"
    draft = agent.post(portfolio, {"product": "EXPRESS", "amount": 450_000, "termMonths": 24,
                                   "purpose": "Кофемашина", "collateral": False, "umbrella": False})
    return draft, f"{portfolio}/{draft['id']}"


def completed_checks(agent, path, revision):
    return wait_until(lambda: agent.get(path + "/checks"),
                        lambda r: r["revision"] == revision and len(r["items"]) == 8
                        and all(item["status"] in {"WARNING", "PASSED"} for item in r["items"]),
                        "проверки текущей редакции")


def send_path(path, checks, acknowledge=True):
    return f"{path}/send?expectedRevision={checks['revision']}&checkToken={checks['token']}&acknowledgeWarnings={str(acknowledge).lower()}"


def send_checked(agent, draft, path):
    return agent.post(send_path(path, completed_checks(agent, path, draft["agent"]["revision"])))


# verifies: J8-R1
@pytest.mark.browser
def test_unsaved_draft_survives_failed_portfolio_poll(page, agent, coffee, mandate):
    coffee.post(mandate + "/confirm")
    page.goto(WEB + "/agent/")
    page.evaluate("t => sessionStorage.setItem('alfa-vovremya-agent-token', t)", agent.token)
    page.clock.install()
    page.goto(f"{WEB}/agent/clients/{coffee.inn}/new")
    purpose = page.get_by_label("Цель кредита")
    amount = page.get_by_label("Сумма, ₽", exact=True)
    purpose.fill("Холодильное оборудование")
    amount.fill("675000")
    page.route("**/api/v1/agent/me", lambda route: route.abort("failed"), times=1)
    page.clock.fast_forward(30_100)
    retry = page.get_by_role("button", name="Повторить", exact=True)
    expect(retry).to_be_visible()
    expect(amount).to_have_value("675000")
    retry.click()
    expect(retry).to_have_count(0)
    expect(purpose).to_have_value("Холодильное оборудование")
    expect(amount).to_have_value("675000")


@pytest.mark.browser
def test_send_reason_tracks_pending_checks_and_then_unacknowledged_warnings(page, agent, coffee, active_draft):
    draft, path = active_draft
    completed = completed_checks(agent, path, draft["agent"]["revision"])
    finished = False

    def checks_response(route):
        status = "WARNING" if finished else "RUNNING"
        items = [{**item, "status": status} for item in completed["items"]]
        route.fulfill(json={**completed, "items": items})

    page.goto(WEB + "/agent/")
    page.evaluate("t => sessionStorage.setItem('alfa-vovremya-agent-token', t)", agent.token)
    page.route("**" + path + "/checks", checks_response)
    page.goto(f"{WEB}/agent/clients/{coffee.inn}/applications/{draft['id']}")
    send = page.get_by_role("button", name="Отправить клиенту", exact=True)
    expect(send).to_have_accessible_description("Отправка откроется после проверки текущей редакции.")
    finished = True
    expect(send).to_have_accessible_description("Для отправки подтвердите предупреждения.", timeout=15_000)
    expect(send).to_be_disabled()


def test_agent_logs_in_and_reads_own_profile(agent):
    assert agent.get("/agent/me")["id"]


def test_client_receives_checked_draft_with_selected_amount(agent, coffee, active_draft):
    # verifies: J8-R6 J14-R4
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
# verifies: J14-R1
def test_agent_receives_one_commission_after_client_signs(agent, coffee, active_draft, analyst):
    # verifies: J14-R6
    draft, path = active_draft
    sent = send_checked(agent, draft, path)
    submitted = coffee.post(f"{coffee.base}/applications/{draft['id']}/confirm",
                            {"revision": sent["agent"]["revision"], "consents": CONSENTS})
    decided = coffee.decided(submitted)
    assert decided["status"] in {"APPROVED", "COUNTER_OFFER"}
    bank_card = analyst.get(f"/backoffice/applications/{draft['id']}")["application"]
    issued = coffee.accept_and_sign(submitted)
    for step in (sent, submitted, decided, bank_card, issued, agent.get(path)):
        assert (step["id"], step["number"], step["companyInn"]) == (draft["id"], draft["number"], coffee.inn)
    commissions = [c for c in agent.get("/agent/commissions") if c["applicationId"] == draft["id"]]
    assert len(commissions) == 1 and commissions[0]["amount"] > 0


@pytest.mark.browser
@pytest.mark.parametrize("model", ["loading", "slow", "offline", "oom"])
def test_agent_can_send_while_hint_is_unavailable(page, agent, coffee, active_draft, model):
    # verifies: J8-R9
    draft, path = active_draft
    completed_checks(agent, path, draft["agent"]["revision"])
    page.goto(WEB + "/agent/")
    page.evaluate("token => sessionStorage.setItem('alfa-vovremya-agent-token', token)", agent.token)
    slow_requests = []
    errors = {"loading": "Модель загружается", "oom": "Модели не хватило памяти", "offline": "Нет связи с сервером."}

    def simulate_hint(route):
        if model == "slow":
            slow_requests.append(route)  # Оставляем запрос открытым во время отправки заявки.
        elif model == "offline":
            route.abort("failed")
        else:
            route.fulfill(status=503, json={"detail": errors[model]})

    page.route("**/hint", simulate_hint)
    page.goto(WEB + path)
    with page.expect_request("**/hint"):
        page.get_by_role("button", name="Что подготовить").click()
    if model == "slow":
        expect(page.get_by_role("button", name="Остановить подсказку")).to_be_visible()
    else:
        expect(page.get_by_text(errors[model], exact=False)).to_be_visible()
    page.get_by_role("checkbox", name="Я ознакомился с предупреждениями").check()
    with page.expect_response(lambda response: response.request.method == "POST"
                              and response.url.split("?")[0].endswith(path + "/send")) as sent:
        page.get_by_role("button", name="Отправить клиенту", exact=True).click()
    assert sent.value.ok
    received = coffee.application(draft)
    assert (received["id"], received["status"]) == (draft["id"], "AWAITING_CLIENT")
    submitted = coffee.post(f"{coffee.base}/applications/{draft['id']}/confirm",
                            {"revision": received["agent"]["revision"], "consents": CONSENTS})
    assert (submitted["id"], submitted["status"]) == (draft["id"], "SUBMITTED")


def test_agent_sees_only_status_before_and_after_loan_closure(agent, coffee, active_draft):
    # verifies: J3-R20
    draft, path = active_draft
    sent = send_checked(agent, draft, path)
    app = coffee.post(f"{coffee.base}/applications/{draft['id']}/confirm",
                      {"revision": sent["agent"]["revision"], "consents": CONSENTS})
    coffee.accept_and_sign(coffee.decided(app))
    assert agent.get(path + "/loan") == {"status": "ACTIVE"}
    loan = coffee.loan(app)["loan"]
    repayment = f"{coffee.base}/loans/{loan['id']}/early-repayment"
    quote = coffee.post(repayment + "/quote", {"mode": "SHORTER_TERM"})
    coffee.post(repayment, {"mode": "SHORTER_TERM", "expectedTotal": quote["total"]},
                headers={"Idempotency-Key": uuid.uuid4().hex})
    assert agent.get(path + "/loan") == {"status": "CLOSED"}


def test_anonymous_opens_agent_methods_is_401(anonymous):
    anonymous.get("/agent/applications", expect=401)


def test_agent_can_record_tranche_impression_only_with_active_mandate(agent, coffee, mandate):
    # verifies: J2-R20
    path = f"/agent/clients/{coffee.inn}/tranche-advice/impressions"
    display = {"impressionId": str(uuid.uuid4())}
    agent.post(path, display, expect=404)
    coffee.post(mandate + "/confirm")
    agent.post(path, display, expect=204)
    coffee.post(mandate + "/revoke")
    agent.post(path, display, expect=404)


def test_client_opens_agent_methods_is_403(coffee):
    coffee.get("/agent/applications", expect=403)


def test_new_client_has_no_agent_access(coffee):
    assert coffee.get(f"{coffee.base}/mandates") == []


def test_client_confirms_unknown_access_is_404(coffee):
    coffee.post(f"{coffee.base}/mandates/00000000-0000-0000-0000-000000000001/confirm", expect=404)

def test_client_must_approve_a_mandate_extension(agent, coffee, mandate, anonymous, log):
    # verifies: J17-R8
    coffee.post(mandate + "/confirm")
    original = next(m for m in coffee.get(coffee.base + "/mandates") if mandate.endswith(m["id"]))
    path = f"/agent/mandates/{original['id']}/renewals"
    request = agent.post(path, {"days": 14})
    assert (request["validUntil"], request["rights"]) == (original["validUntil"], original["rights"])
    decision = mandate + "/renewals/" + request["renewal"]["id"]
    agent.post(decision, {"approve": True}, expect=403)
    another = anonymous.post("/agent/login", {"login": "demin", "password": "alfa-demo"})
    Http(log, another["accessToken"]).post(path, {"days": 5}, expect=404)
    confirmed = coffee.post(decision, {"approve": True})
    assert confirmed["validUntil"] == request["renewal"]["proposedUntil"]
    assert confirmed["rights"] == original["rights"] and not confirmed.get("renewal")
    coffee.post(decision, {"approve": True}, expect=409)

@pytest.mark.browser
def test_agent_and_client_see_and_confirm_a_renewal_in_their_cabinets(page, agent, coffee, mandate):
    # verifies: J17-R7, J17-R8
    coffee.post(mandate + "/confirm")
    page.goto(WEB + "/agent/")
    page.evaluate("token => sessionStorage.setItem('alfa-vovremya-agent-token', token)", agent.token)
    page.goto(f"{WEB}/agent/clients/{coffee.inn}")
    page.get_by_label("Продлить на сколько дней").fill("14")
    page.get_by_role("button", name="Запросить продление").click()
    page.get_by_text("ждёт ответа клиента", exact=False).wait_for()

    client = page.context.new_page()
    # Кабинет демо-персоны открывает её отдельную тестовую копию через настоящий API.
    def use_copy(route):
        url = route.request.url.replace("/companies/165552601875/", coffee.base + "/")
        if url.endswith("/session") and route.request.method == "POST":
            route.continue_(url=url, post_data=json.dumps({"password": PASSWORD}))
        else:
            route.continue_(url=url)

    client.route("**/companies/165552601875/**", use_copy)
    client.goto(WEB + "/start")
    client.evaluate("s => localStorage.setItem('alfa-vovremya-session', JSON.stringify(s))",
                    {"personaId": "coffee", "userName": "Анна", "role": "Владелец"})
    client.goto(WEB + "/app/agents")
    expected = next(m["renewal"]["proposedUntil"] for m in coffee.get(coffee.base + "/mandates") if m.get("renewal"))
    confirm = client.get_by_role("button", name="Подтвердить продление")
    confirm.click()
    confirm.wait_for(state="detached")
    assert next(m for m in coffee.get(coffee.base + "/mandates") if mandate.endswith(m["id"]))["validUntil"] == expected


@pytest.mark.browser
def test_agent_can_open_superseded_checks_for_the_previous_revision(page, agent, active_draft):
    # verifies: J5-R3 J17-R7
    draft, path = active_draft
    revision = draft["agent"]["revision"]
    agent.call("PUT", path + f"?expectedRevision={revision}", {
        "product": "EXPRESS", "amount": 500_000, "termMonths": 24,
        "purpose": "Кофемашина", "collateral": False, "umbrella": False,
    }, expect=200)
    page.goto(WEB + "/agent/")
    page.evaluate("token => sessionStorage.setItem('alfa-vovremya-agent-token', token)", agent.token)
    page.goto(WEB + path)
    summary = page.get_by_text(f"Устаревшие проверки редакции {revision}", exact=True)
    summary.click()
    expect(page.locator("details[open] li")).to_have_count(8)
    expect(page.get_by_text("Кредитная оценка · Видно только банку")).to_be_visible(timeout=20_000)

def test_client_returns_agent_draft_and_confirms_only_its_updated_terms(agent, coffee, mandate, anonymous, log):
    # verifies: J8-R4 J8-R6 J14-R1 J14-R6
    portfolio = f"/agent/clients/{coffee.inn}/applications"
    terms = {"product": "EXPRESS", "amount": 500_000, "termMonths": 24, "purpose": "Кофемашина",
             "collateral": False, "umbrella": False}
    agent.post(portfolio, terms, expect=404)
    assert coffee.post(mandate + "/confirm")["status"] == "ACTIVE"
    once = {"Idempotency-Key": uuid.uuid4().hex}
    draft = agent.post(portfolio, terms, headers=once)
    assert (draft["status"], draft["channel"]) == ("DRAFT", "AGENT")
    assert agent.post(portfolio, terms, headers=once)["id"] == draft["id"]
    path = f"{portfolio}/{draft['id']}"
    borrower = f"{coffee.base}/applications/{draft['id']}"
    other = Http(log, anonymous.post("/agent/login", {"login": os.getenv("AGENT2_LOGIN", "demin"),
                                                      "password": os.getenv("AGENT2_PASSWORD", "alfa-demo")})["accessToken"])
    assert agent.get("/agent/me")["id"] != other.get("/agent/me")["id"]
    other.get(path, expect=404)
    coffee.get(borrower, expect=404)
    assert all(a["id"] != draft["id"] for a in coffee.get(coffee.base + "/applications"))

    initial = completed_checks(agent, path, draft["agent"]["revision"])
    def document_status(checks):
        return next(item["status"] for item in checks["items"] if item["gate"] == "DOCS_READY")

    assert document_status(initial) == "WARNING"
    agent.post(send_path(path, initial, False), expect=422)
    uploaded = agent.post(path + "/documents", files={"file": ("invoice.pdf", b"%PDF-1.7 invoice", "application/pdf")},
                          data={"kind": "OTHER"})
    version = uploaded["agent"]["revision"]
    updated = completed_checks(agent, path, version)
    assert version > initial["revision"] and document_status(updated) == "PASSED"
    agent.post(send_path(path, initial), expect=409)
    assert agent.post(send_path(path, updated))["status"] == "AWAITING_CLIENT"
    coffee.post(borrower + "/return", {"revision": version, "comment": "Нужно 450 тысяч"})
    revised = agent.call("PUT", f"{path}?expectedRevision={version}", {**terms, "amount": 450_000}, expect=200)
    latest = revised["agent"]["revision"]
    assert latest > version
    send_checked(agent, revised, path)
    coffee.post(borrower + "/confirm", {"revision": version, "consents": CONSENTS}, expect=409)
    coffee.post(borrower + "/confirm", {"revision": latest, "consents": {**CONSENTS, "taxData": False}}, expect=422)
    submitted = coffee.post(borrower + "/confirm", {"revision": latest, "consents": CONSENTS})
    assert (submitted["status"], submitted["amount"]) == ("SUBMITTED", 450_000)
    assert coffee.decided(submitted)["status"] in {"APPROVED", "COUNTER_OFFER"}
    agent.post(borrower + "/offer/accept", expect=403)
    coffee.accept_and_sign(submitted)
    assert {"AGENT", "CLIENT", "SYSTEM"} <= {event["role"] for event in agent.get(path)["history"]}
    assert coffee.post(mandate + "/revoke")["status"] == "REVOKED"
    agent.get(path, expect=404)
    assert all(a["id"] != draft["id"] for a in agent.get("/agent/applications"))
