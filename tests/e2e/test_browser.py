import json

import pytest
from conftest import BANK_WEB, WEB

pytestmark = pytest.mark.browser


def as_persona(page, persona="coffee", name="Анна Смирнова"):
    page.goto(f"{WEB}/start")
    page.evaluate("s => localStorage.setItem('alfa-vovremya-session', JSON.stringify(s))", {"personaId": persona, "userName": name, "role": "Владелец"})


def as_staff(page, login):
    page.goto(f"{BANK_WEB}/backoffice")
    page.locator("form input:not([type=checkbox]):not([type=password])").first.fill(login)
    page.locator("input[type=password]").fill("alfa-demo")
    page.locator("form button[type=submit]").click()


def test_visitor_opens_landing_sees_product_without_requests_to_cabinets(page):
    calls = []
    page.on("request", lambda r: calls.append(r.url) if "/api/v1/" in r.url else None)
    page.goto(WEB)
    page.get_by_role("heading", level=1).first.wait_for()
    assert calls == []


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


def test_four_apps_keep_their_sessions_on_reload(page):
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
