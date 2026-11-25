import json

import pytest
from conftest import BANK_WEB, WEB

pytestmark = pytest.mark.browser


def as_persona(page, persona="coffee", name="Анна Смирнова"):
    page.goto(f"{WEB}/app/start")
    page.evaluate("s => localStorage.setItem('alfa-vovremya-session', JSON.stringify(s))", {"personaId": persona, "userName": name, "role": "Владелец"})


def as_staff(page, login):
    page.goto(f"{BANK_WEB}/backoffice")
    page.locator("form input:not([type=checkbox]):not([type=password])").first.fill(login)
    page.locator("input[type=password]").fill("alfa-demo")
    page.locator("form button[type=submit]").click()


def test_visitor_opens_landing_sees_product_without_requests_to_api(page):
    calls = []
    page.on("request", lambda r: calls.append(r.url) if "/api/" in r.url else None)
    page.goto(WEB)
    page.get_by_role("heading", level=1).first.wait_for()
    page.wait_for_load_state("networkidle")
    assert calls == []
    assert page.locator("a[href*='backoffice'], a[href^='/agent']").count() == 0


def test_visitor_enters_as_demo_company_from_landing(page):
    page.goto(f"{WEB}/app/start?as=logistics")
    page.wait_for_url(f"{WEB}/app")
    page.get_by_text("Игорь Белов").first.wait_for()


def test_visitor_opens_old_start_address_gets_to_client_app(page):
    page.goto(f"{WEB}/start")
    assert page.url == f"{WEB}/app/start"


def test_client_without_session_opens_deep_link_returns_there_after_login(page):
    page.goto(f"{WEB}/app/loans")
    page.wait_for_url("**/app/start?return=%2Fapp%2Floans")
    page.get_by_role("button", name="Кофейня").click()
    page.get_by_role("button", name="Далее", exact=True).click()
    for box in page.get_by_role("checkbox").all():
        box.focus()
        box.press("Space")
    page.get_by_role("button", name="Открыть кабинет").click()
    page.wait_for_url(f"{WEB}/app/loans")


def test_four_roles_work_in_four_tabs_at_once(page):
    """J4: вход в одно приложение не даёт прав в другом, F5 ничего не теряет."""
    context = page.context
    as_persona(page)
    page.goto(f"{WEB}/app/loans")
    agent, bank, guest = context.new_page(), context.new_page(), context.new_page()
    agent.goto(f"{WEB}/agent/")
    agent.get_by_label("Логин", exact=True).fill("demin")
    agent.get_by_label("Пароль", exact=True).fill("alfa-demo")
    agent.get_by_role("button", name="Войти", exact=True).click()
    agent.get_by_role("heading", name="Задачи и заявки").wait_for()
    as_staff(bank, "analyst")
    bank.get_by_role("heading", name="Очередь заявок").wait_for()
    guest.goto(WEB)
    for tab, title in ((page, "Кабинет клиента"), (agent, "Кабинет агента"), (bank, "Бэк-офис банка"), (guest, "Альфа Вовремя")):
        tab.reload()
        assert title in tab.title()
    page.get_by_text("Мои кредиты").first.wait_for()
    agent.get_by_role("heading", name="Задачи и заявки").wait_for()
    bank.get_by_role("heading", name="Очередь заявок").wait_for()


def test_client_opens_calculator_sees_decision(page):
    as_persona(page)
    page.goto(f"{WEB}/app/simulator?product=express&amount=800000&term=24")
    page.get_by_text("Предварительно одобряем на этих условиях").wait_for()


def test_client_opens_loans_and_offers_screens_load(page):
    as_persona(page)
    for path, text in (("/app/loans", "Мои кредиты"), ("/app/offers", "Получать предложения")):
        page.goto(WEB + path)
        page.get_by_text(text).first.wait_for()


def test_manager_opens_portfolio_sees_no_access(page):
    as_staff(page, "manager")
    page.get_by_role("heading", name="Возможности").wait_for()
    page.goto(f"{BANK_WEB}/backoffice/loans")
    page.get_by_text("Нет доступа").wait_for()


def test_analyst_opens_portfolio_sees_buckets(page):
    as_staff(page, "analyst")
    page.get_by_role("heading", name="Очередь заявок").wait_for()
    page.goto(f"{BANK_WEB}/backoffice/loans")
    page.get_by_text("Миграция за 30 дней").wait_for()


@pytest.mark.parametrize("path", ["/", "/app", "/app/loans", "/app/offers", "/app/simulator"])
def test_phone_390_has_no_horizontal_scroll(page, path):
    page.set_viewport_size({"width": 390, "height": 844})
    as_persona(page)
    page.goto(WEB + path)
    page.wait_for_load_state("networkidle")
    assert page.evaluate("document.documentElement.scrollWidth - innerWidth") <= 0
