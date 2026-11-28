"""У каждого сценария свой клиент. Подтверждения проходят через его кабинет."""
import json
import os
import uuid

import pytest
from playwright.sync_api import expect
from conftest import CONSENTS, PASSWORD, WEB, Http, new_inn, wait_until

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


def test_agent_logs_in_and_reads_own_profile(agent):
    assert agent.get("/agent/me")["id"]


def test_equipment_collection_checks_files_before_agent_decision(agent, make, page):
    client = make("factory")
    mandate = agent.post("/agent/mandates", {"inn": client.inn, "termDays": 30,
                         "rights": ["VIEW_APPLICATIONS", "PREPARE_APPLICATIONS"]})
    client.post(f"{client.base}/mandates/{mandate['id']}/confirm")
    base = client.base + "/collection"
    key = lambda: {"Idempotency-Key": str(uuid.uuid4())}
    dossier = client.post(base, {"mandateId": mandate["id"]}, headers=key())
    path = base + "/" + dossier["id"]
    review = "/agent/collection/" + dossier["id"]

    def ids():
        return [d["id"] for d in agent.get("/agent/collection")]

    def attach(title, total, **fields):
        page.set_content(f"""<html lang="ru"><meta charset="utf-8"><body>
          <p>{title}</p><p>ИНН поставщика: 7710140679</p><p>Покупатель: ООО «Учебный цех», ИНН {client.inn}</p>
          <p>Предмет: Станок СТ-4</p><p>{total}: 4 200 000 руб.</p></body></html>""")
        return client.post(path + "/messages", data=fields,
                           files={"file": ("source.pdf", page.pdf(), "application/pdf")}, headers=key())

    first = attach("Счёт на оплату № 1", "Итого", version=dossier["version"],
                   text="Нужны 4 млн на станок. Счёт прикрепил, договор завтра пришлю.")
    assert first["price"] == 4200000 and first["difference"] == 200000
    assert len(first["inbox"]) == 1 and dossier["id"] not in ids()
    complete = attach("Договор поставки № 2", "Цена договора", version=first["version"],
                      text="На 36 месяцев, 200 тысяч добавим сами.")
    assert complete["status"] == "awaitingConfirmation" and not complete["openItems"]
    assert len(complete["documents"]) == 2
    assert dossier["id"] not in ids()
    confirmed = client.post(path + "/confirm", {"version": complete["version"], "shareWithAgent": True}, headers=key())
    assert ids().count(dossier["id"]) == 1
    card = agent.get(review)
    assert (card["requestedAmount"], card["price"], card["termMonths"], card["contributionAmount"]) == (
        4000000, 4200000, 36, 200000)
    assert any(e["page"] == 1 and e["quote"] for e in card["evidence"])
    body = {"version": confirmed["version"], "decision": "accept"}
    decision_key = key()
    accepted = agent.post(review + "/decisions", body, headers=decision_key)
    assert accepted["status"] == "accepted"
    assert agent.post(review + "/decisions", body, headers=decision_key)["version"] == accepted["version"]
    assert dossier["id"] not in ids()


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


def test_agent_can_record_tranche_impression_only_with_active_mandate(agent, coffee, mandate):
    # verifies: J2-R20
    path = f"/agent/clients/{coffee.inn}/tranche-advice/impressions"
    display = {"impressionId": str(uuid.uuid4())}
    agent.post(path, display, expect=404)
    coffee.post(mandate + "/confirm")
    agent.post(path, display, expect=204)
    coffee.post(mandate + "/revoke")
    agent.post(path, display, expect=404)


def test_agent_simulation_never_reveals_counter_offer_or_limit(agent, coffee, mandate):
    # verifies: J5-R3 (P1): заведомо большая сумма — агент видит подсказку, а не сумму, срок и ставку контроферты
    coffee.post(mandate + "/confirm")
    path = f"/agent/clients/{coffee.inn}/simulations"
    terms = {"product": "EXPRESS", "termMonths": 24, "collateral": False, "umbrella": False}
    bank = coffee.post(f"{coffee.base}/simulations", {**terms, "amount": 5_000_000})
    assert bank["outcome"] == "COUNTER_OFFER"
    big = agent.post(path, {**terms, "amount": 5_000_000})
    assert big["outcome"] == "AFTER_REVIEW" and big.get("offer") is None
    assert "после рассмотрения" in big["hint"]
    assert str(int(bank["offer"]["amount"])) not in json.dumps(big)
    small = agent.post(path, {**terms, "amount": 300_000, "termMonths": 12})
    assert small["outcome"] == "PRELIMINARY" and small["offer"]["amount"] == 300_000
    picks = agent.post(f"/agent/clients/{coffee.inn}/recommendations", {"text": "Нужны деньги на ремонт"})
    assert all(p.get("offer") is None for p in picks["products"])


def test_mandate_refusal_is_the_same_for_unknown_inn_and_other_bank(agent, make):
    # verifies: P2: по ответу не узнать, обслуживается ли компания в банке
    other_bank = make("retail")  # ИП из розницы обслуживается в другом банке
    unknown = agent.post("/agent/mandates", {"inn": new_inn(False), "termDays": 30}, expect=404)
    refused = agent.post("/agent/mandates", {"inn": other_bank.inn, "termDays": 30}, expect=404)
    assert (unknown["title"], unknown["detail"]) == (refused["title"], refused["detail"])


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
