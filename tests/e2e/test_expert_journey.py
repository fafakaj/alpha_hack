"""Приёмка на отдельном демостенде с DEMO_SYNTHETIC_CLIENTS=true."""
import os
import re
from pathlib import Path

import pytest
from playwright.sync_api import expect

from conftest import BANK_WEB, CONSENTS, WEB, Http, new_inn, wait_until

pytestmark = pytest.mark.skipif(not os.environ.get("EXPERT_SHOTS"), reason="Нужен отдельный демостенд и EXPERT_SHOTS")


def send_checked(agent, draft, path):
    revision = draft["agent"]["revision"]
    checks = wait_until(lambda: agent.get(path + "/checks"),
                        lambda r: r["revision"] == revision and len(r["items"]) == 8
                        and all(item["status"] in {"WARNING", "PASSED"} for item in r["items"]),
                        "проверки текущей редакции")
    return agent.post(f"{path}/send?expectedRevision={revision}&checkToken={checks['token']}&acknowledgeWarnings=true")



def capture(page, name):
    folder = Path(os.environ["EXPERT_SHOTS"])
    folder.mkdir(parents=True, exist_ok=True)
    page.screenshot(path=str(folder / f"{name}.png"), full_page=True)


@pytest.mark.parametrize("individual", [True, False], ids=["ip", "ooo"])
def test_agent_to_payoff(page, individual):
    inn = new_inn(individual)
    # Для маршрута до выдачи выбираем платёжеспособный профиль синтетического источника.
    while sum(map(int, inn)) % 10 != 9:
        inn = new_inn(individual)
    company = f"/companies/{inn}"
    clients = f"/agent/clients/{inn}"
    page.goto(WEB)
    skip = page.get_by_role("button", name="Перейти", exact=True)
    if skip.is_visible():
        skip.click()
    page.get_by_role("link", name="Кабинет агента", exact=True).first.click()
    page.get_by_label("Логин", exact=True).fill("demin")
    password = page.get_by_label("Пароль", exact=True)
    password.fill("incorrect-demo-password")
    password.press("Enter")
    expect(page.get_by_role("alert")).to_be_visible()
    password.fill(os.getenv("AGENT2_PASSWORD", "alfa-demo"))
    with page.expect_response(lambda r: r.url.endswith("/agent/login") and r.request.method == "POST") as logged:
        password.press("Enter")
    agent = Http([], logged.value.json()["accessToken"])
    expect(page.get_by_role("heading", name="Задачи и заявки")).to_be_visible()
    page.reload()
    page.get_by_role("link", name="Клиенты", exact=True).click()
    page.get_by_label("ИНН клиента").fill(inn)
    with page.expect_response(lambda r: r.url.endswith("/agent/mandates") and r.request.method == "POST") as sent:
        page.get_by_role("button", name="Отправить запрос").click()
    assert sent.value.ok
    mandate = sent.value.json()
    assert mandate["status"] == "PENDING"
    grant = company + "/mandates/" + mandate["id"]
    capture(page, f"A-{inn}-request")
    pw = os.getenv("CLIENT_DEMO_PASSWORD", "alfa-demo")
    client = Http([], Http([]).post(company + "/session", {"password": pw})["accessToken"])
    assert client.get(company)["bankSeesTurnover"]
    assert any(n["mandateId"] == mandate["id"] for n in client.get(company + "/notifications")["items"])
    view = ["VIEW_APPLICATIONS"]
    cc = page.context.browser.new_context(locale="ru-RU", reduced_motion="reduce")
    owner = cc.new_page()
    owner.goto(WEB + "/app/start?inn=" + inn)
    owner.get_by_role("button", name="Найти").click()
    owner.locator("input[autocomplete=current-password]").fill(pw)
    owner.get_by_role("button", name="Войти", exact=True).click()
    owner.get_by_role("button", name="Далее", exact=True).click()
    for label in owner.locator(".consent label").all():
        label.click()
    owner.get_by_role("button", name="Открыть кабинет").click()
    owner.wait_for_url("**/app/")
    owner.goto(WEB + "/app/agents")
    owner.get_by_label("готовить заявки", exact=True).uncheck()
    owner.get_by_label("загружать документы", exact=True).uncheck()
    owner.get_by_label("Срок доступа, дней").fill("30")
    with owner.expect_response(lambda r: r.url.endswith(grant + "/confirm")) as approved:
        owner.get_by_role("button", name="Подтвердить доступ", exact=True).click()
    assert approved.value.ok and approved.value.json()["rights"] == view
    terms = dict(product="EXPRESS", amount=450000, termMonths=24, purpose="Оборудование для бизнеса", collateral=False, umbrella=False)
    agent.post(clients + "/applications", terms, expect=404)
    rights = view + ["PREPARE_APPLICATIONS", "UPLOAD_DOCUMENTS"]
    owner.get_by_label("готовить заявки", exact=True).check()
    owner.get_by_label("загружать документы", exact=True).check()
    with owner.expect_response(lambda r: r.url.endswith(grant) and r.request.method == "PUT") as changed:
        owner.get_by_role("button", name="Сохранить права").click()
    assert changed.value.ok and set(changed.value.json()["rights"]) == set(rights)
    capture(owner, f"A-{inn}-rights")
    picks = agent.post(clients + "/recommendations", {"text": "Нужно 450 тыс. рублей на оборудование на 24 месяца"})
    assert picks["products"]
    page.goto(WEB + clients + "/new")
    form = page.locator("form").filter(has=page.get_by_role("heading", name="Новая заявка", exact=True))
    form.get_by_label("Продукт", exact=True).select_option("EXPRESS")
    form.get_by_label("Цель кредита").fill(terms["purpose"])
    field = form.get_by_role("textbox", name="Сумма, ₽", exact=True)
    field.fill("450000")
    form.get_by_label("Срок, месяцев").fill("24")
    slider = form.get_by_role("slider").first
    slider.press("ArrowRight")
    amount = float(field.input_value())
    assert amount > 450000
    with page.expect_response(lambda r: r.url.endswith(clients + "/applications") and r.request.method == "POST") as created:
        form.get_by_role("button", name="Сохранить черновик").click()
    assert created.value.ok
    draft = created.value.json()
    ident = draft["id"]
    path = clients + "/applications/" + ident
    cp = company + "/applications/" + ident
    assert draft["product"] == "EXPRESS" and draft["amount"] == amount
    page.wait_for_url("**/" + ident)
    capture(page, f"A-{inn}-draft")
    assert not any(a["id"] == ident for a in client.get(company + "/applications"))
    file = {"file": ("Счёт.pdf", b"%PDF-1.4\n%fixture\n%%EOF", "application/pdf")}
    page.get_by_label("Выбрать файл", exact=True).set_input_files({"name":"Счёт.pdf","mimeType":"application/pdf","buffer":file["file"][1]})
    with page.expect_response(lambda r: r.url.endswith(path + "/documents") and r.request.method == "POST") as uploaded:
        page.get_by_role("button", name="Загрузить", exact=True).click()
    assert uploaded.value.ok
    attached = uploaded.value.json()
    assert len(attached["documents"]) == 1
    assert len(agent.post(path + "/documents", files=file, data={"kind": "OTHER"})["documents"]) == 1
    first = send_checked(agent, agent.get(path), path)
    rev = first["agent"]["revision"]
    assert client.get(cp)["id"] == ident
    assert client.post(cp + "/return", {"revision": rev, "comment": "Уточните стоимость"})["status"] == "DRAFT"
    terms.update(amount=460000, expectedRevision=agent.get(path)["agent"]["revision"])
    corrected = agent.call("PUT", path, terms, expect=200)
    assert corrected["agent"]["revision"] > rev and corrected["documents"]
    agent.call("PUT", path, terms, expect=409)
    client.get(cp, expect=404)
    second = send_checked(agent, corrected, path)
    client.post(cp + "/confirm", {"revision": rev, "consents": CONSENTS}, expect=409)

    owner.goto(WEB + "/app/applications/" + ident)
    consents = owner.get_by_role("group", name="Ваши согласия")
    expect(consents).to_be_visible()
    capture(owner, f"A-{inn}-client")
    for box in consents.get_by_role("checkbox").all():
        box.check()
    with owner.expect_response(lambda r: r.url.endswith(cp + "/confirm")) as confirmed:
        owner.get_by_role("button", name="Подтвердить и отправить в банк").click()
    assert confirmed.value.ok and confirmed.value.json()["id"] == ident
    bc = page.context.browser.new_context(locale="ru-RU", viewport={"width":390,"height":844})
    bankpage = bc.new_page()
    bankpage.goto(BANK_WEB + "/backoffice/" + ident)
    bankpage.locator("input[autocomplete=username]").fill("analyst")
    bankpage.locator("input[autocomplete=current-password]").fill(os.getenv("UNDERWRITER_PASSWORD","alfa-demo"))
    with bankpage.expect_response(lambda r: r.url.endswith("/backoffice/login")) as bank_login:
        bankpage.get_by_role("button",name="Войти",exact=True).click()
    bank = Http([],bank_login.value.json()["accessToken"])
    card = bank.get("/backoffice/applications/" + ident)["application"]
    assert card["id"] == ident and card["amount"] == terms["amount"]
    expect(bankpage.get_by_text("Агентский канал", exact=False).first).to_be_visible()
    capture(bankpage, f"A-{inn}-bank-mobile")
    assert bankpage.evaluate("document.documentElement.scrollWidth <= innerWidth + 1")
    decision = wait_until(lambda: client.get(cp), lambda a: a["status"] in {"APPROVED","COUNTER_OFFER","MANUAL_REVIEW","REJECTED"}, "решение", 90)
    if decision["status"] == "MANUAL_REVIEW":
        bank.post("/backoffice/applications/" + ident + "/decision", {"verdict":"APPROVE","comment":"Условия проверены"})
    owner.reload()
    owner.get_by_role("button", name="Принять условия",exact=True).click()
    owner.get_by_role("checkbox",name=re.compile("С условиями")).press("Space")
    owner.get_by_role("button",name="Подписать договор",exact=True).click()
    wait_until(lambda:client.get(cp), lambda a:a["status"]=="DISBURSED", "выдача",90)
    assert any(x["applicationId"] == ident and x["amount"] > 0 for x in agent.get("/agent/commissions"))
    lid = next(l["id"] for l in client.get(company + "/loans") if l["applicationId"] == ident)
    lp = f"{company}/loans/{lid}"
    quote = client.post(lp + "/early-repayment/quote", {})
    assert quote["full"] and quote["total"] > 0
    operation = {"expectedTotal":quote["total"],"expectedBusinessDate":quote["businessDate"]}
    owner.goto(WEB + "/app/loans/" + lid)
    early = owner.locator("section").filter(has=owner.get_by_role("heading",name="Погасить досрочно"))
    early.get_by_role("button",name="Рассчитать").click()
    with owner.expect_response(lambda r: r.url.endswith(lp + "/early-repayment") and r.request.method == "POST") as paid:
        early.get_by_role("button",name=re.compile(r"^Погасить [0-9]")).click()
    assert paid.value.ok
    operation = paid.value.request.post_data_json
    key = {"Idempotency-Key":paid.value.request.headers["idempotency-key"]}
    history = client.get(lp)["operations"]
    client.post(lp + "/early-repayment", operation,headers=key)
    persisted = client.get(lp)
    assert persisted["operations"] == history and persisted["loan"]["status"] == "CLOSED" and persisted["loan"]["principalOutstanding"] == 0
    owner.goto(WEB + "/app/loans/" + lid)
    owner.reload()
    expect(owner.get_by_text("Закрыт", exact=True).first).to_be_visible()
    capture(owner,f"A-{inn}-repaid")
    client.post(grant + "/revoke")
    agent.get(path,expect=404)
    print(f"ИНН {inn}, заявка {ident}, редакция {second['agent']['revision']}, кредит {lid}, остаток 0, CLOSED")
    cc.close()
    bc.close()


def test_offer_to_disbursement(page):
    inn = "165552601875"
    base = "/companies/" + inn
    page.goto(WEB + "/app/demo/coffee")
    page.wait_for_url("**/app/")
    with page.expect_response(lambda r: r.url.endswith(base + "/offers") and r.request.method == "GET") as listed:
        page.goto(WEB + "/app/offers")
    assert listed.value.ok
    offer = listed.value.json()[0]
    card = page.locator(".offer-card").first
    card.wait_for()
    capture(page, "B-offer")
    card.get_by_role("link", name="Рассчитать условия").click()
    page.wait_for_url("**/app/simulator?**")
    calc = page.get_by_role("textbox", name="Сумма", exact=True)
    assert float("".join(calc.input_value().split()).replace(",", ".")) == offer["amount"]
    expect(page.get_by_text("Кредитный калькулятор", exact=True)).to_be_visible()
    capture(page, "B-calculator")
    page.get_by_role("button", name=re.compile("^Оформить")).first.click()
    page.wait_for_url("**/app/apply/**")
    assert offer["id"] in page.url
    for _ in range(2):
        page.get_by_role("button", name="Далее", exact=True).click()
    for label in page.locator(".consent label").all():
        label.click()
    with page.expect_response(lambda r: r.url.endswith(base + "/applications") and r.request.method == "POST") as result:
        page.get_by_role("button", name="Отправить заявку").click()
    assert result.value.status == 201
    application = result.value.json()
    assert application["offerId"] == offer["id"]
    assert application["source"] == "BANK_OFFER" and application["channel"] == "DIRECT"
    for key in ["product", "amount", "termMonths", "collateral"]:
        assert result.value.request.post_data_json[key] == application[key] == offer[key]
    page.get_by_role("button", name="Принять условия").click(timeout=90000)
    page.get_by_role("checkbox", name=re.compile("С условиями")).press("Space")
    page.get_by_role("button", name="Подписать договор").click()
    link = page.get_by_role("link", name="График и платежи")
    link.wait_for(timeout=90000)
    loan_id = link.get_attribute("href").split("/")[-1]
    with page.expect_response(lambda r: r.url.endswith(base + "/loans/" + loan_id)) as read:
        link.click()
    loan = read.value.json()["loan"]
    assert loan["applicationId"] == application["id"] and loan["product"] == offer["product"]
    capture(page, "B-loan")
    print(f"Предложение {offer['id']}, заявка {application['id']}, кредит {loan_id}")


def test_client_edit_own_draft(page):
    page.goto(WEB + "/app/demo/retail")
    page.wait_for_url("**/app/")
    page.goto(WEB + "/app/offers")
    expect(page.get_by_text("Банк пока не видит обороты", exact=False)).to_be_visible()
    capture(page, "C-no-offer")
    page.goto(WEB + "/app/apply/express?amount=270000&term=24")
    page.get_by_role("button", name="Сохранить черновик").click()
    page.wait_for_url("**/app/applications/*")
    draft_url = page.url
    expect(page.get_by_role("heading", name=re.compile("Ваш черновик"))).to_be_visible()
    page.reload()
    page.get_by_role("link", name="Изменить условия").click()
    page.get_by_role("textbox", name="Сумма", exact=True).fill("350000")
    page.get_by_role("button", name="Сохранить черновик").click()
    page.wait_for_url(draft_url)
    expect(page.get_by_role("heading", name="Ваш черновик · редакция 2")).to_be_visible()
    page.get_by_label("Выбрать файл", exact=True).set_input_files({"name":"пустой.pdf","mimeType":"application/pdf","buffer":b""})
    expect(page.get_by_text("Файл пустой. Выберите другой файл.")).to_be_visible()
    capture(page, "C-document-error")
    submit = page.get_by_role("button",name="Отправить в банк")
    assert submit.is_disabled()
    chosen = page.get_by_label("Выбрать файл",exact=True)
    chosen.set_input_files({"name":"счёт.pdf","mimeType":"application/pdf","buffer":b"%PDF-1.4\n%fixture\n%%EOF"})
    pattern = "**/applications/*/documents"
    page.route(pattern, lambda route: route.fulfill(status=503,content_type="application/problem+json",body='{"detail":"Хранилище временно недоступно"}'), times=1)
    page.get_by_role("button",name="Загрузить",exact=True).click()
    retry = page.get_by_role("button",name="Повторить загрузку",exact=True)
    expect(retry).to_be_visible()
    with page.expect_response(lambda r: r.url.endswith("/documents") and r.request.method=="POST") as saved:
        retry.click()
    assert saved.value.ok
    page.get_by_text("Файл «счёт.pdf» сохранён", exact=True).wait_for()
    page.reload()
    expect(page.get_by_text("счёт.pdf",exact=False).first).to_be_visible()
    for checkbox in page.get_by_role("group", name="Согласия для отправки").get_by_role("checkbox").all():
        checkbox.check()
    warning = page.get_by_label("Я ознакомился с предупреждениями")
    warning.wait_for(timeout=30000)
    warning.check()
    with page.expect_response(lambda r: r.url.endswith("/confirm") and r.request.method=="POST") as confirmed:
        submit.click()
    assert confirmed.value.ok and confirmed.value.json()["id"] == draft_url.split("/")[-1]
    print(f"Клиентский черновик {confirmed.value.json()['id']}, подтверждена редакция {confirmed.value.json()['draftRevision']}")




def test_touch_keyboard_and_late_simulation(page):
    context = page.context.browser.new_context(locale="ru-RU", viewport={"width":390,"height":844}, has_touch=True, is_mobile=True)
    try:
        phone = context.new_page()
        phone.goto(WEB + "/app/demo/coffee")
        phone.wait_for_url("**/app/")
        phone.goto(WEB + "/app/simulator?product=express&amount=700000&term=24")
        field = phone.get_by_role("textbox",name="Сумма",exact=True)
        slider = phone.get_by_role("slider",name="Сумма",exact=True)
        with phone.expect_response(lambda r: r.url.endswith("/simulations") and r.request.post_data_json["amount"]==700000.43):
            field.fill("700 000,43")
        assert field.input_value() == "700 000,43"
        field.fill("")
        assert field.input_value() == "" and float(slider.get_attribute("aria-valuenow")) == 700000.43
        field.fill("700 000,")
        with phone.expect_response(lambda r: r.url.endswith("/simulations") and 700000.43 < r.request.post_data_json["amount"] < 1000000):
            slider.press("ArrowRight")
        assert float(slider.get_attribute("aria-valuenow")) > 700000.43
        track = phone.locator(".noUi-base").first
        track.scroll_into_view_if_needed()
        slider.click(trial=True)
        box = track.bounding_box()
        with phone.expect_response(lambda r: r.url.endswith("/simulations") and r.request.post_data_json["amount"] > 1000000) as calculated:
            phone.touchscreen.tap(round(box["x"]+box["width"]*0.72),round(box["y"]+box["height"]/2))
        now = float("".join(field.input_value().split()).replace(",","."))
        assert abs(now-calculated.value.request.post_data_json["amount"]) < 0.005
        delayed = []
        def hold(route):
            if route.request.post_data_json["amount"] == 711000.43:
                delayed.append(route)
            else:
                route.continue_()
        phone.route("**/simulations",hold)
        with phone.expect_request(lambda r:r.url.endswith("/simulations") and r.post_data_json["amount"]==711000.43):
            field.fill("711000,43")
        phone.get_by_role("radio",name="На развитие",exact=True).click()
        assert delayed
        delayed[0].continue_()
        expect(phone.get_by_role("radio",name="На развитие",exact=True)).to_have_attribute("aria-checked","true")
        assert field.input_value() != "711000,43"
        assert phone.evaluate("document.documentElement.scrollWidth <= innerWidth + 1")
        capture(phone,"D-calculator-touch")
    finally:
        context.close()
