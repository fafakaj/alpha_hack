"""Сквозные сценарии против поднятого стека (docker compose up). Только стандартная библиотека Python 3.10+.

Запуск:  python scripts/e2e_smoke.py [http://localhost:8088]
Каждый сценарий соответствует персоне из seed/personas.json и разделу «Сценарий проверки» в README.
Перед прогоном данные демо-стенда сбрасываются (POST /demo/reset), поэтому скрипт можно запускать повторно.
Клиент входит по ИНН (POST /auth/demo-login → токен с ИНН компании), аналитик — логином и паролем
из переменных UNDERWRITER_LOGIN / UNDERWRITER_PASSWORD (по умолчанию как в docker-compose.yml).
"""

import json
import os
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid

ROOT = (sys.argv[1] if len(sys.argv) > 1 else "http://localhost:8088").rstrip("/")
BASE = ROOT + "/api/v1"
CONSENTS = {"creditBureau": True, "personalData": True, "taxData": True}
BANK_LOGIN = os.environ.get("UNDERWRITER_LOGIN", "analyst")
BANK_PASSWORD = os.environ.get("UNDERWRITER_PASSWORD", "alfa-demo")
BANK = {}  # заголовок Authorization аналитика, заполняется в сценарии бэк-офиса
TOKENS = {}  # ИНН → токен клиента
INN = {
    "coffee": "165552601875",
    "logistics": "6316159084",
    "construction": "7704301663",
    "retail": "667013186014",
    "factory": "5260913900",
}


def raw_call(method, path, body=None, headers=None, raw=None, content_type="application/json", parse=True):
    data = raw if raw is not None else (json.dumps(body).encode("utf-8") if body is not None else None)
    req = urllib.request.Request((ROOT if path.startswith("/openapi") else BASE) + path, data=data, method=method)
    if data is not None:
        req.add_header("Content-Type", content_type)
    for k, v in (headers or {}).items():
        req.add_header(k, v)
    try:
        with urllib.request.urlopen(req, timeout=120) as resp:  # с LLM первый ответ дольше
            text = resp.read().decode("utf-8")
            return resp.status, (json.loads(text) if text and parse else text)
    except urllib.error.HTTPError as e:
        text = e.read().decode("utf-8")
        return e.code, (json.loads(text) if text else None)


def login(inn):
    status, token = raw_call("POST", "/auth/demo-login", {"inn": inn})
    assert status == 200 and token["accessToken"], (status, token)
    TOKENS[inn] = token["accessToken"]
    return TOKENS[inn]


def call(method, path, body=None, headers=None, raw=None, content_type="application/json", parse=True, anonymous=False):
    """Запросы кабинета /companies/{inn}/… идут с токеном этой компании (вход — при первом обращении)."""
    headers = dict(headers or {})
    m = re.match(r"^/companies/(\d{10,12})(/|$)", path)
    if m and not anonymous and "Authorization" not in headers:
        headers["Authorization"] = f"Bearer {TOKENS.get(m.group(1)) or login(m.group(1))}"
    return raw_call(method, path, body, headers, raw, content_type, parse)


def submit(persona, product, amount, term, purpose, collateral=False, umbrella=False, key=None, source="MANUAL", collateral_value=None):
    headers = {"Idempotency-Key": key} if key else {}
    status, app = call("POST", f"/companies/{INN[persona]}/applications", {
        "product": product, "amount": amount, "termMonths": term, "purpose": purpose,
        "collateral": collateral, "collateralValue": collateral_value, "umbrella": umbrella, "consents": CONSENTS, "source": source,
    }, headers)
    assert status == 201, (status, app)
    return app


def path(app):
    """Заявка адресуется через компанию: /companies/{inn}/applications/{id}"""
    return f"/companies/{app['companyInn']}/applications/{app['id']}"


def wait_for(app_ref, statuses, timeout=40):
    deadline = time.time() + timeout
    app = app_ref
    while time.time() < deadline:
        _, app = call("GET", path(app_ref))
        if app["status"] in statuses:
            return app
        time.sleep(0.5)
    raise AssertionError(f"{app_ref['id']}: ждали {statuses}, сейчас {app['status']}")


def multipart(filename, content_type, content, kind="BANK_STATEMENT"):
    boundary = uuid.uuid4().hex
    body = (
        f"--{boundary}\r\nContent-Disposition: form-data; name=\"kind\"\r\n\r\n{kind}\r\n"
        f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{urllib.parse.quote(filename)}\"\r\n"
        f"Content-Type: {content_type}\r\n\r\n"
    ).encode() + content + f"\r\n--{boundary}--\r\n".encode()
    return body, f"multipart/form-data; boundary={boundary}"


def scenario(title):
    def wrap(fn):
        def run():
            print(f"▶ {title}")
            fn()
            print("  ✓ ok")
        return run
    return wrap


@scenario("Кофейня: радар → лента → овердрафт → автоодобрение → подпись по отпечатку условий → выдача")
def coffee():
    _, cash = call("GET", f"/companies/{INN['coffee']}/cashflow")
    offer = cash["radarOffer"]
    assert offer, cash["gap"]
    assert not cash["gap"]["structural"], "радар предлагает овердрафт только на временный разрыв"
    assert cash["gap"]["troughDate"], "у разрыва есть дата худшей точки — её показывает шапка и график"
    # Лента собирается на сервере: радар первым, у каждой карточки — «почему я это вижу»
    _, feed = call("GET", f"/companies/{INN['coffee']}/feed")
    assert feed["items"][0]["id"] == "radar" and all(i["why"] for i in feed["items"]), feed["items"][0]
    status, _ = call("POST", f"/companies/{INN['coffee']}/feed/events", {"events": [
        {"itemId": "radar", "itemKind": "RADAR", "type": "IMPRESSION"}, {"itemId": "radar", "itemKind": "RADAR", "type": "CLICK"}]})
    assert status == 204, status
    key = f"radar-{uuid.uuid4()}"
    first = submit("coffee", "OVERDRAFT", offer["amount"], 12, "Кассовый разрыв", key=key, source="RADAR")
    again = submit("coffee", "OVERDRAFT", offer["amount"], 12, "Кассовый разрыв", key=key, source="RADAR")
    assert first["id"] == again["id"], "повтор с тем же Idempotency-Key создал дубль"
    app = wait_for(first, {"APPROVED", "COUNTER_OFFER", "MANUAL_REVIEW", "REJECTED"})
    assert app["status"] == "APPROVED", app["status"]
    o = app["decision"]["offer"]
    assert o["revolving"] and o["overpayment"] == 0 and o["dailyInterest"] > 0, o  # овердрафт — не аннуитет
    status, app = call("POST", path(app) + "/offer/accept")
    assert status == 200 and app["offerDigest"], app
    status, _ = call("POST", path(app) + "/sign", {"offerDigest": "0000000000000000"})
    assert status == 422, "подпись с чужим отпечатком условий прошла"
    status, _ = call("POST", path(app) + "/sign", {"offerDigest": app["offerDigest"]})
    assert status == 200, status
    app = wait_for(app, {"DISBURSED"})
    print(f"    {app['number']}: {[h['to'] for h in app['history']]}")
    # Одна правда после выдачи: радар не предлагает второй лимит, второй овердрафт не принимается
    _, cash = call("GET", f"/companies/{INN['coffee']}/cashflow")
    assert cash.get("radarOffer") is None and cash["activeOverdraft"]["number"] == app["number"], cash.get("activeOverdraft")
    status, problem = call("POST", f"/companies/{INN['coffee']}/applications", {
        "product": "OVERDRAFT", "amount": offer["amount"], "termMonths": 12, "purpose": "Ещё лимит",
        "collateral": False, "umbrella": False, "consents": CONSENTS, "source": "MANUAL"})
    assert status == 422 and "овердрафт" in problem["detail"], (status, problem)


@scenario("Розница: клиент другого банка без кредитной истории → NEED_INFO → PDF не снимает запрос → выписка 1С → одобрение по оборотам выписки")
def retail():
    app = submit("retail", "EXPRESS", 1_000_000, 24, "Закупка товара")
    wait_for(app, {"NEED_INFO"})
    body, ctype = multipart("Выписка за 6 мес.pdf", "application/pdf", b"%PDF-1.7 demo statement", kind="OTHER")
    status, app = call("POST", path(app) + "/documents", raw=body, content_type=ctype)
    assert status == 200 and app["status"] == "NEED_INFO", (status, app["status"])
    body, ctype = multipart("hello.txt", "text/plain", b"hello")
    status, problem = call("POST", path(app) + "/documents", raw=body, content_type=ctype)
    assert status == 422, ("5-байтовый файл прошёл как выписка", status, problem)
    status, statement = call("GET", f"/demo/statement/{INN['retail']}", headers={"Authorization": f"Bearer {TOKENS[INN['retail']]}"}, parse=False)
    assert status == 200 and statement.startswith("1CClientBankExchange"), status
    body, ctype = multipart("Выписка_1С.txt", "text/plain", statement.encode("utf-8"))
    status, app = call("POST", path(app) + "/documents", raw=body, content_type=ctype)
    assert status == 200 and app["statementMonths"] == 6, (status, app.get("statementMonths"))
    app = wait_for(app, {"APPROVED", "COUNTER_OFFER", "REJECTED", "MANUAL_REVIEW"})
    assert app["status"] == "APPROVED", app["status"]
    assert any(r["code"] == "NO_HISTORY" for r in app["decision"]["reasons"]), "без кредитной истории — своя категория скоркарты"
    assert any("по выписке" in c["result"] for c in app["checks"]), app["checks"]
    assert all(d["sha256"] for d in app["documents"]), app["documents"]


@scenario("Логистика: БКИ недоступно → заявка ждёт и повторяет → бюро вернулось → контроферта по потоку бизнеса")
def logistics_with_outage():
    call("POST", "/demo/faults", {"source": "bki", "mode": "DOWN"})
    try:
        app = submit("logistics", "GROWTH", 25_000_000, 36, "Покупка транспорта")
        app = wait_for(app, {"ENRICHMENT"})
        time.sleep(4)
        _, app = call("GET", path(app))
        assert app["status"] == "ENRICHMENT" and app["enrichmentAttempts"] >= 1, app
    finally:
        call("POST", "/demo/faults", {"source": "bki", "mode": "OK"})
    app = wait_for(app, {"COUNTER_OFFER", "APPROVED", "REJECTED", "MANUAL_REVIEW"}, timeout=60)
    assert app["status"] == "COUNTER_OFFER", app["status"]
    d = app["decision"]
    assert d["modelVersion"].startswith("scorecard-") and d["alternatives"], d
    # Паспорт — по предложенным условиям, запрошенные — отдельно
    assert d["dscr"] >= 1.25 and d["requested"]["dscr"] < 1 and d["requested"]["amount"] == 25_000_000, d
    assert all(a["dscr"] >= 1.24 for a in d["alternatives"]), d["alternatives"]
    print(f"    запрошено: DSCR {d['requested']['dscr']}; предложено {d['offer']['amount']:,.0f} ₽, DSCR {d['dscr']}, LGD {d['lgd']}, EL {d['expectedLoss']:.2%}")
    print(f"    попыток обогащения: {app['enrichmentAttempts']}")


@scenario("Стройка: полгода бизнесу → отказ по стоп-фактору с планом")
def construction():
    app = submit("construction", "EXPRESS", 3_000_000, 24, "Оборудование")
    app = wait_for(app, {"REJECTED", "APPROVED", "COUNTER_OFFER", "MANUAL_REVIEW"})
    assert app["status"] == "REJECTED"
    assert app["decision"]["stopFactors"] and app["decision"]["advice"]


@scenario("Бэк-офис: вход → завод под залог у аналитика → контроферта в пределах лимита → метрики пилота, контент ленты, «требуют внимания»")
def backoffice():
    status, _ = call("GET", "/backoffice/applications")
    assert status == 401, f"бэк-офис без входа отдал {status}"
    status, _ = call("POST", "/backoffice/login", {"login": BANK_LOGIN, "password": "wrong"})
    assert status == 401, status
    status, token = call("POST", "/backoffice/login", {"login": BANK_LOGIN, "password": BANK_PASSWORD})
    assert status == 200 and token["accessToken"], (status, token)
    BANK["Authorization"] = f"Bearer {token['accessToken']}"
    # Токен клиента не открывает бэк-офис
    status, _ = call("GET", "/backoffice/applications", headers={"Authorization": f"Bearer {TOKENS[INN['coffee']]}"})
    assert status == 403, status
    _, queue = call("GET", "/backoffice/applications?status=MANUAL_REVIEW", headers=BANK)
    factory = next((a for a in queue if a["companyInn"] == INN["factory"]), None)
    if factory is None:
        factory = wait_for(submit("factory", "SECURED", 60_000_000, 84, "Модернизация", collateral=True, collateral_value=95_000_000), {"MANUAL_REVIEW"})
    status, card = call("GET", f"/backoffice/applications/{factory['id']}", headers=BANK)
    assert status == 200 and card["snapshot"]["bureau"] is not None and card["snapshot"]["sme"]["included"], card["snapshot"]
    assert card["application"]["collateralValue"] == 95_000_000, card["application"]
    # Ставка вне коридора продукта — 422 (бизнес-правило), заявка остаётся у аналитика
    status, _ = call("POST", f"/backoffice/applications/{factory['id']}/decision", {"verdict": "COUNTER_OFFER", "amount": 45_000_000, "rate": 0.9}, headers=BANK)
    assert status == 422, status
    # Одобрение — только на запрошенных условиях: другие сумма и срок оформляются контрофертой
    status, _ = call("POST", f"/backoffice/applications/{factory['id']}/decision", {"verdict": "APPROVE", "amount": 10_000_000, "termMonths": 24}, headers=BANK)
    assert status == 422, status
    status, app = call("POST", f"/backoffice/applications/{factory['id']}/decision",
                       {"verdict": "COUNTER_OFFER", "comment": "45 млн на 8 лет", "amount": 45_000_000, "termMonths": 96, "rate": 0.175}, headers=BANK)
    assert status == 200 and app["status"] == "COUNTER_OFFER" and app["decision"]["decidedBy"] == "UNDERWRITER", app
    offer = app["decision"]["offer"]
    assert offer["amount"] == 45_000_000 and offer["termMonths"] == 96, offer
    assert len(app["checks"]) == 8, app["checks"]
    assert app["history"][-1]["actor"].startswith("Андеррайтер"), app["history"][-1]
    assert any("аналитик предлагает" in a.lower() for a in app["decision"]["advice"]), app["decision"]["advice"]
    print(f"    контроферта андеррайтера: {offer['amount']:,} ₽ на {offer['termMonths']} мес. под {offer['rate']:.1%}")

    status, metrics = call("GET", "/backoffice/metrics?days=30", headers=BANK)
    assert status == 200, status
    radar = {s["title"]: s["count"] for s in metrics["radarFunnel"]}
    assert radar["Увидели карточку радара"] >= 1 and radar["Деньги выданы"] >= 1, metrics["radarFunnel"]
    assert metrics["model"]["policyVersion"].startswith("policy-") and metrics["targets"], metrics["model"]
    print(f"    воронка радара: {list(radar.values())}, решено без человека: {metrics['autoDecisionShare']}")

    status, articles = call("GET", "/backoffice/feed/articles", headers=BANK)
    assert status == 200 and len(articles) >= 10, status
    target = articles[0]
    status, saved = call("POST", f"/backoffice/feed/articles/{target['id']}/active", {"active": False}, headers=BANK)
    assert status == 200 and not saved["active"] and saved["updatedBy"].startswith("Андеррайтер"), saved
    call("POST", f"/backoffice/feed/articles/{target['id']}/active", {"active": True}, headers=BANK)
    status, attention = call("GET", "/backoffice/attention", headers=BANK)
    assert status == 200 and isinstance(attention, list), status


@scenario("Подбор: текст → цель и сумма → ранжирование P(одобрения) × ценность; транспорт → подсказка про лизинг; тендер → гарантия")
def recommendations():
    status, r = call("POST", f"/companies/{INN['logistics']}/recommendations", {"text": "не хватает на зарплату 400 тыс"})
    assert status == 200, (status, r)
    assert r["need"]["purpose"] == "CASH_GAP" and r["need"]["amount"] == 400_000, r["need"]
    top = r["products"][0]
    assert top["product"] == "OVERDRAFT" and top["outcome"] == "APPROVED", top
    # У кофейни овердрафт уже выдан в первом сценарии: подбор объясняет, почему второй не предлагает
    _, r2 = call("POST", f"/companies/{INN['coffee']}/recommendations", {"text": "не хватает на зарплату 400 тыс"})
    overdraft = next(p for p in r2["products"] if p["product"] == "OVERDRAFT")
    assert not overdraft["eligible"] and any("уже есть" in w.lower() for w in overdraft["whyNot"]), overdraft
    scores = [p["score"] for p in r["products"]]
    assert scores == sorted(scores, reverse=True), scores
    _, r3 = call("POST", f"/companies/{INN['logistics']}/recommendations", {"text": "нужно 25 млн на тягачи на 5 лет"})
    assert "лизинг" in (r3.get("hint") or "").lower(), r3.get("hint")
    status, r = call("POST", f"/companies/{INN['construction']}/recommendations", {"text": "нужно обеспечение контракта по 44-ФЗ"})
    assert status == 200 and "гарантия" in (r["nothingFits"] or ""), r
    print(f"    разбор: {r['need']['source']}")


@scenario("Любой ИНН: синтетическая компания из mock-external проходит вход, профиль и расчёт")
def any_inn():
    inn = "0012345673"  # корректная контрольная сумма, код региона 00 — такой компании в реальности нет
    status, profile = call("GET", f"/companies/{inn}")
    assert status == 200 and profile["registration"]["inn"] == inn, (status, profile)
    status, decision = call("POST", f"/companies/{inn}/simulations", {"product": "EXPRESS", "amount": 1_000_000, "termMonths": 24, "collateral": False, "umbrella": False})
    assert status == 200 and decision["outcome"] in {"APPROVED", "COUNTER_OFFER", "MANUAL_REVIEW", "REJECTED"}, (status, decision)
    print(f"    {profile['registration']['name']}: {decision['outcome']}")


@scenario("Негативные проверки: без входа, чужая компания, невалидный ИНН, подмена файла, битый JSON, подпись без одобрения, коды ошибок в OpenAPI")
def negatives():
    status, _ = call("GET", f"/companies/{INN['coffee']}/applications", anonymous=True)
    assert status == 401, f"кабинет без входа отдал {status}"
    # Токен кофейни не открывает данные розницы (BOLA): чужая компания неотличима от несуществующей
    status, _ = call("GET", f"/companies/{INN['retail']}/cashflow", headers={"Authorization": f"Bearer {TOKENS[INN['coffee']]}"})
    assert status == 404, status
    status, problem = raw_call("POST", "/auth/demo-login", {"inn": "1234567890"})
    assert status == 422 and problem["title"], (status, problem)
    app = submit("retail", "GROWTH", 1_000_000, 12, "Ремонт")
    wait_for(app, {"NEED_INFO"})
    body, ctype = multipart("statement.pdf", "application/pdf", b"MZ\x00\x01 not a pdf")
    status, problem = call("POST", path(app) + "/documents", raw=body, content_type=ctype)
    assert status == 422, (status, problem)
    # Заявка розницы, запрошенная через кофейню, неотличима от несуществующей
    status, _ = call("GET", f"/companies/{INN['coffee']}/applications/{app['id']}")
    assert status == 404, "чужая заявка доступна другой компании"
    status, _ = call("POST", f"/companies/{INN['coffee']}/applications/{app['id']}/cancel")
    assert status == 404, "чужую заявку можно отменить"
    status, problem = call("POST", f"/companies/{INN['coffee']}/applications", raw=b"{not json", content_type="application/json")
    assert status == 400 and problem is not None, (status, problem)
    status, _ = call("POST", path(app) + "/sign", {"offerDigest": "x"})
    assert status == 422, "подписать заявку без одобрения нельзя"
    status, spec = raw_call("GET", "/openapi/v1.json")
    responses = spec["paths"]["/api/v1/companies/{inn}/applications"]["post"]["responses"]
    assert {"201", "404", "422", "429"} <= set(responses), sorted(responses)


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")  # консоль Windows по умолчанию cp1251
    reset, _ = raw_call("POST", "/demo/reset")
    print("Данные демо-стенда сброшены" if reset == 204 else f"Сброс недоступен ({reset}) — сценарии идут по текущим данным")
    for run in (coffee, retail, logistics_with_outage, construction, backoffice, recommendations, any_inn, negatives):
        run()
    print("Все сценарии пройдены")
