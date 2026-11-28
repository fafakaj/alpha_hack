import json
import re
from pathlib import Path

import pytest
from conftest import BANK_WEB, PASSWORD, WEB, as_staff, new_inn

pytestmark = pytest.mark.browser


def as_persona(page, persona="coffee", name="Анна Смирнова"):
    page.goto(f"{WEB}/start")
    page.evaluate("s => localStorage.setItem('alfa-vovremya-session', JSON.stringify(s))", {"personaId": persona, "userName": name, "role": "Владелец"})


def test_equipment_dossier_from_client_message_to_agent_review(page):
    from playwright.sync_api import expect

    printer = page.context.new_page()
    def pdf(title, price_label):
        printer.set_content(f"""<html lang="ru"><meta charset="utf-8">
          <p>{title}</p><p>ИНН поставщика: 7710140679</p><p>Покупатель: ООО «ТехПрофиль», ИНН 5260913900</p>
          <p>Предмет: Станок СТ-4</p><p>{price_label}: 4 200 000 руб.</p></html>""")
        return {"name": "документ.pdf", "mimeType": "application/pdf", "buffer": printer.pdf()}

    invoice = pdf("Счёт на оплату № 18", "Итого")
    contract = pdf("Договор поставки № 19", "Цена договора")
    printer.close()
    page.goto(f"{WEB}/app/applications")
    page.wait_for_url("**/app/start**")
    page.get_by_role("button", name=re.compile("Производство|Завод|ТехПрофиль|Цех", re.I)).first.click()
    page.get_by_role("button", name="Далее", exact=True).click()
    for box in page.get_by_role("checkbox").all():
        box.focus()
        box.press("Space")
    page.get_by_role("button", name="Открыть кабинет").click()
    page.wait_for_url(f"{WEB}/app/applications")
    page.get_by_role("link", name="Подготовить досье с помощником").click()
    page.get_by_role("combobox", name=re.compile("^Агент")).select_option(label="Павел Дёмин")
    page.get_by_role("button", name="Начать сбор").click()
    page.wait_for_url("**/app/collection/*")
    dossier_id = page.url.rsplit("/", 1)[1]
    def send(message, source):
        page.get_by_label("Сообщение", exact=True).fill(message)
        page.get_by_label("Документ по сделке").set_input_files(source)
        page.get_by_role("button", name="Отправить помощнику").click()

    send("Нужны 4 млн на станок. Счёт прикрепил, договор завтра пришлю.", invoice)
    expect(page.get_by_role("heading", name="Вопросы помощника")).to_be_visible()
    send("На 36 месяцев, 200 тысяч добавим сами.", contract)
    page.get_by_role("checkbox", name=re.compile("Подтверждаю условия")).check()
    page.get_by_role("button", name="Подтвердить и передать агенту").click()
    expect(page.get_by_role("heading", name="На проверке агента")).to_be_visible()

    agent = page.context.new_page()
    agent.goto(f"{WEB}/agent/")
    agent.get_by_label("Логин").fill("demin")
    agent.get_by_label("Пароль", exact=True).fill("alfa-demo")
    agent.get_by_role("button", name="Войти", exact=True).click()
    agent.get_by_role("link", name="Досье на проверку").click()
    agent.get_by_role("link", name=re.compile(dossier_id[:8])).click()
    expect(agent.get_by_text("36 месяцев", exact=True)).to_be_visible()
    with agent.expect_download() as original:
        agent.get_by_role("button", name="документ.pdf").first.click()
    assert original.value.suggested_filename == "документ.pdf"
    agent.get_by_role("button", name="Подтвердить комплект").click()
    agent.wait_for_url("**/agent/collections")
    expect(agent.get_by_role("link", name=re.compile(dossier_id[:8]))).to_have_count(0)
    page.reload()
    expect(page.get_by_role("heading", name="Комплект подтверждён агентом")).to_be_visible()


def test_visitor_opens_landing_sees_product_without_requests_to_cabinets(page):
    # verifies: J4-R3_R4
    calls = []
    page.on("request", lambda r: calls.append(r.url) if "/api/v1/" in r.url else None)
    page.goto(WEB)
    page.get_by_role("heading", level=1).first.wait_for()
    assert page.get_by_role("link", name="Войти", exact=True).get_attribute("href") == "/app/"
    assert page.get_by_role("link", name="Стать клиентом", exact=True).first.get_attribute("href") == "/app/start"
    assert page.locator("a[href*='backoffice'], a[href^='/agent']").count() == 0
    assert calls == []


@pytest.mark.parametrize(("card", "company"), [
    ("Кофейня «Зерно»", "ИП Смирнова Анна Викторовна"),
    ("ООО «ВолгаТрансЛогистик»", "ООО «ВолгаТрансЛогистик»"),
    ("ООО «СтройМонолит»", "ООО «СтройМонолит»"),
    ("ИП Ковалёв «Дом и сад»", "ИП Ковалёв Сергей Петрович"),
    ("ООО «ТехПрофиль»", "ООО «ТехПрофиль»"),
])
def test_demo_card_opens_selected_cabinet(page, card, company):
    page.goto(f"{WEB}/?intro")
    page.get_by_role("button", name="Пропустить").click()
    page.get_by_role("button", name=re.compile(re.escape(card))).click()
    page.wait_for_url("**/app/")
    heading = page.get_by_role("heading", level=1, name=company, exact=True)
    heading.wait_for()
    page.reload()
    heading.wait_for()


@pytest.mark.parametrize("individual", [False, True], ids=["company", "individual"])
def test_new_client_registers_reloads_and_signs_in(page, individual):
    # verifies: J16-R5
    inn = new_inn(individual)
    secret = "cabinet-" + inn
    base = f"/api/v1/companies/{inn}"
    requested = []
    page.on("request", lambda r: requested.extend(re.findall(r"/companies/(\d+)", r.url)))

    def identify():
        page.goto(f"{WEB}/app/start")
        page.get_by_label("ИНН компании или ИП").fill(inn)
        page.get_by_role("button", name="Найти").click()

    def finish(company_name):
        page.get_by_role("heading", name=company_name, exact=True).wait_for()
        page.get_by_role("button", name="Далее").click()
        for label in page.locator(".consent label").all()[:2]:
            label.click()
        page.get_by_role("button", name="Открыть кабинет").click()
        page.get_by_role("heading", name=company_name, exact=True, level=1).wait_for()

    identify()
    page.locator("#ob-password").fill(secret)
    if individual:
        page.locator(".consent label").click()
    with page.expect_response(lambda r: r.url.endswith(base)) as profile, page.expect_response(
        lambda r: r.url.endswith(base + "/registration")
    ) as registered:
        page.get_by_role("button", name="Создать кабинет").click()
    assert registered.value.ok
    registration = profile.value.json()["registration"]
    assert registration["inn"] == inn
    assert inn in registration["director"]
    assert inn in registration["ogrn"]
    name = registration["name"]
    finish(name)
    # После reload Chromium освобождает тело ответа предыдущего документа.
    # Берём ответ у запроса, который сама страница начала после навигации.
    navigated = False

    def on_navigation(frame):
        nonlocal navigated
        if frame == page.main_frame:
            navigated = True

    page.on("framenavigated", on_navigation)
    with page.expect_request(lambda r: navigated and r.url.endswith(base + "/applications")) as applications:
        page.reload()
    page.remove_listener("framenavigated", on_navigation)
    response = applications.value.response()
    assert response and response.ok
    assert response.json() == []
    page.get_by_role("heading", name=name, level=1).wait_for()
    page.get_by_role("button", name="Выйти").click()
    identify()
    page.get_by_role("button", name="Кабинет уже есть — войти").click()
    page.locator("#ob-password").fill(secret)
    with page.expect_response(lambda r: r.url.endswith(base + "/session")) as signed_in:
        page.get_by_role("button", name="Войти", exact=True).click()
    assert signed_in.value.ok
    page.get_by_role("heading", name=name, exact=True).wait_for()
    page.get_by_role("button", name="Далее").click()
    assert page.locator(".consent input").last.is_checked() == individual
    for label in page.locator(".consent label").all()[:2]:
        label.click()
    page.get_by_role("button", name="Открыть кабинет").click()
    page.get_by_role("heading", name=name, level=1).wait_for()
    assert set(requested) == {inn}


def test_client_opens_calculator_sees_decision(page):
    as_persona(page)
    page.goto(f"{WEB}/app/simulator?product=express&amount=800000&term=24")
    page.get_by_text("Предварительно одобряем на этих условиях").wait_for()


def test_visible_tranche_advice_is_recorded_and_shown_to_bank(page):
    # verifies: J2-R20
    as_persona(page, "factory", "Марина Ларина")
    page.set_viewport_size({"width": 1280, "height": 600})
    impressions = []
    page.on("request", lambda r: impressions.append(r) if r.url.endswith("/tranche-advice/impressions") else None)
    page.goto(f"{WEB}/app/simulator?product=secured&amount=45000000&term=60")
    card = page.locator(".tranche-advice")
    card.wait_for()
    assert impressions == []
    with page.expect_response(lambda r: r.url.endswith("/tranche-advice/impressions")) as shown:
        card.scroll_into_view_if_needed()
    assert shown.value.status == 204
    assert impressions[0].post_data_json["impressionId"]
    as_staff(page, "analyst")
    page.goto(f"{BANK_WEB}/backoffice/metrics")
    panel = page.get_by_role("region", name="Советы по траншам")
    panel.get_by_text(re.compile(r"Показано на экранах клиента и агента: [1-9]")).wait_for()


@pytest.mark.parametrize(("choice", "button", "expected"), [(r"1,2 млн ₽", r"^Оформить 1,2 млн", 1_200_000), (r"5 млн ₽", r"^Подать на 5 млн", 5_000_000)])
def test_client_submits_selected_calculator_amount(page, make, choice, button, expected):
    # verifies: J16-R2
    company = make("factory")
    # В демо-меню пять фиксированных профилей. Запросы ТехПрофиля направляем
    # его персональной копии. Воспроизводим ответ калькулятора из J16:
    # при смене ИНН меняется история оборотов и вместе с ней сумма предложения.
    def use_copy(route):
        url = route.request.url.replace("/companies/5260913900/", f"{company.base}/")
        if url.endswith("/simulations") and route.request.post_data_json.get("amount") == 5_000_000:
            route.fulfill(path=Path(__file__).parent / "fixtures/factory-overdraft-5m.json", content_type="application/json")
        elif url.endswith("/session") and route.request.method == "POST":
            route.continue_(url=url, post_data=json.dumps({"password": PASSWORD}))
        else:
            route.continue_(url=url)

    page.route("**/companies/5260913900/**", use_copy)
    as_persona(page, "factory", "Марина Ларина")
    page.goto(f"{WEB}/app/simulator?product=overdraft&term=12")
    amount = page.get_by_role("textbox", name="Сумма")
    amount.fill("5000000")
    amount.blur()
    # Два пути подачи — карточки выбора, кнопка одна и называет сумму выбранной
    page.get_by_role("radio", name=re.compile(choice)).click()
    page.get_by_role("button", name=re.compile(button)).click()
    form_amount = page.locator(".apply-fields").get_by_role("textbox", name="Сумма")
    assert int("".join(form_amount.input_value().split())) == expected
    for _ in range(2):
        page.get_by_role("button", name="Далее", exact=True).click()
    for consent in page.locator(".consent label").all():
        consent.click()
    with page.expect_response(lambda r: r.request.method == "POST" and r.url.endswith("/applications")) as posted:
        page.get_by_role("button", name="Отправить заявку").click()
    assert posted.value.status == 201
    assert company.application(posted.value.json())["amount"] == expected


@pytest.mark.parametrize(("path", "text"), [("/app/loans", "Мои кредиты"), ("/app/offers", "Получать предложения")])
def test_client_opens_screen(page, path, text):
    # verifies: J3-R18 J4-R7
    as_persona(page)
    page.goto(WEB + path)
    page.get_by_text(text).first.wait_for()


def test_manager_opens_portfolio_sees_no_access(page):
    # verifies: J5-R4
    as_staff(page, "manager")
    page.get_by_role("heading", name="Возможности").wait_for()
    page.goto(f"{BANK_WEB}/backoffice/loans")
    page.get_by_text("Нет доступа").wait_for()


def test_analyst_opens_portfolio_sees_buckets(page):
    as_staff(page, "analyst")
    page.get_by_role("heading", name="Очередь заявок").wait_for()
    page.goto(f"{BANK_WEB}/backoffice/loans")
    page.get_by_text("Миграция за 30 дней").wait_for()


@pytest.mark.parametrize(("role", "may_edit"), [("analyst", False), ("marketing", True)])
def test_feed_edit_controls_follow_role(page, role, may_edit):
    # verifies: J5-R1
    as_staff(page, role)
    page.locator("nav a[href='/backoffice/feed']").first.wait_for()
    page.goto(f"{BANK_WEB}/backoffice/feed")
    card = page.get_by_role("region", name="Материалы ленты").get_by_role("article").first
    card.wait_for()
    assert card.locator("input[type=checkbox]").count() == int(may_edit)
    assert card.get_by_role("textbox").count() == int(may_edit)


@pytest.mark.parametrize(("role", "may_scan"), [("manager", True), ("marketing", False)])
def test_only_manager_can_recalculate_offers_in_ui(page, role, may_scan):
    # verifies: J5-R1
    as_staff(page, role)
    page.locator("nav a[href='/backoffice/offers']").first.wait_for()
    page.goto(f"{BANK_WEB}/backoffice/offers")
    page.get_by_role("heading", name="Возможности").wait_for()
    assert page.get_by_role("button", name="Пересчитать").count() == int(may_scan)


@pytest.mark.parametrize("path", ["/", "/app", "/app/loans", "/app/offers", "/app/simulator"])
def test_phone_390_has_no_horizontal_scroll(page, path):
    # verifies: J4-R9
    page.set_viewport_size({"width": 390, "height": 844})
    as_persona(page)
    page.goto(WEB + path)
    page.wait_for_load_state("networkidle")
    assert page.evaluate("document.documentElement.scrollWidth - innerWidth") <= 0


def test_four_apps_keep_their_sessions_on_reload(page):
    # verifies: J4-R5
    public, client, agent, bank = [page, *(page.context.new_page() for _ in range(3))]
    public.goto(WEB)
    assert public.get_by_role("link", name="Войти", exact=True).count() == 1
    assert public.locator("a[href*='backoffice']").count() == 0
    assert public.get_by_role("link", name="Кабинет агента", exact=True).count() == 1
    as_persona(client)
    client.goto(WEB + "/app/loans")
    agent.goto(WEB + "/agent/clients")
    agent.get_by_label("Логин", exact=True).fill("sokolova")
    agent.get_by_label("Пароль", exact=True).fill("alfa-demo")
    agent.get_by_role("button", name="Войти", exact=True).click()
    as_staff(bank, "analyst")
    bank.get_by_role("heading", name="Очередь заявок").wait_for()
    for tab in (public, client, agent, bank):
        tab.reload()
    client.get_by_role("heading", name="Мои кредиты").wait_for()
    agent.get_by_role("heading", name="Клиенты", exact=True).wait_for()
    bank.get_by_role("heading", name="Очередь заявок").wait_for()
    assert len({tab.title() for tab in (public, client, agent, bank)}) == 4


@pytest.mark.browser
# verifies: J4-R5
def test_client_without_session_opens_deep_link_returns_there_after_login(page):
    page.goto(f"{WEB}/app/loans")
    page.wait_for_url("**/app/start**")
    page.get_by_role("button", name="Кофейня").click()
    page.get_by_role("button", name="Далее", exact=True).click()
    for box in page.get_by_role("checkbox").all():
        box.focus()
        box.press("Space")
    page.get_by_role("button", name="Открыть кабинет").click()
    page.wait_for_url(f"{WEB}/app/loans")


@pytest.mark.browser
# verifies: J8-R5 J5-R3
def test_agent_sees_client_name_time_and_no_offer_before_bank_decision(page):
    page.goto(f"{WEB}/agent/")
    page.get_by_label("Логин", exact=True).fill("demin")
    page.get_by_label("Пароль", exact=True).fill("alfa-demo")
    page.get_by_role("button", name="Войти", exact=True).click()
    page.get_by_text("ТехПрофиль").first.wait_for()
    page.get_by_role("link", name="Инвестиционный под залог").first.click()
    page.get_by_role("heading", name="История заявки").wait_for()
    body = page.locator("body").inner_text()
    assert "Оферта:" not in body and "20,5%" not in body
    assert re.search(r"\d{1,2} [а-я]+, \d\d:\d\d", body), "в истории нет времени"
