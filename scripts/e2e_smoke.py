"""Сквозные сценарии против поднятого стека (docker compose up). Только стандартная библиотека Python 3.10+.

Запуск:  python scripts/e2e_smoke.py [http://localhost:8088]
Каждый сценарий соответствует персоне из seed/personas.json и разделу «Сценарий проверки» в README.
Перед прогоном данные демо-стенда сбрасываются (POST /demo/reset), поэтому скрипт можно запускать повторно.
Учётка аналитика бэк-офиса — из переменных UNDERWRITER_LOGIN / UNDERWRITER_PASSWORD (по умолчанию как в docker-compose.yml).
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

BASE = (sys.argv[1] if len(sys.argv) > 1 else "http://localhost:8088").rstrip("/") + "/api/v1"
CONSENTS = {"creditBureau": True, "personalData": True, "taxData": True}
BANK_LOGIN = os.environ.get("UNDERWRITER_LOGIN", "analyst")
BANK_PASSWORD = os.environ.get("UNDERWRITER_PASSWORD", "alfa-demo")
BANK_LOGIN2 = os.environ.get("UNDERWRITER2_LOGIN", "analyst2")
BANK_PASSWORD2 = os.environ.get("UNDERWRITER2_PASSWORD", "alfa-demo")
BANK = {}  # заголовок Authorization аналитика, заполняется в сценарии бэк-офиса
INN = {
    "coffee": "165552601875",
    "logistics": "6316159084",
    "construction": "7704301663",
    "retail": "667013186014",
    "factory": "5260913900",
}


CLIENT = {}  # токены кабинета компании по ИНН: POST /companies/{inn}/session с паролем
CLIENT_PASSWORD = os.environ.get("CLIENT_DEMO_PASSWORD", "alfa-demo")  # пароль кабинета демо-компаний


def client_token(inn):
    if inn not in CLIENT:
        status, token = call("POST", f"/companies/{inn}/session", {"password": CLIENT_PASSWORD})
        assert status == 200, (status, token)
        CLIENT[inn] = token["accessToken"]
    return CLIENT[inn]


def call(method, path, body=None, headers=None, raw=None, content_type="application/json", anonymous=False):
    # Методы кабинета компании — с токеном её сессии (сам выпускает при первом обращении)
    company = re.match(r"/companies/(\d+)(/|$)", path)
    if company and not anonymous and not path.endswith("/session") and "Authorization" not in (headers or {}):
        headers = {**(headers or {}), "Authorization": f"Bearer {client_token(company.group(1))}"}
    data = raw if raw is not None else (json.dumps(body).encode("utf-8") if body is not None else None)
    req = urllib.request.Request(BASE + path, data=data, method=method)
    if data is not None:
        req.add_header("Content-Type", content_type)
    for k, v in (headers or {}).items():
        req.add_header(k, v)
    try:
        with urllib.request.urlopen(req, timeout=120) as resp:  # с LLM первый ответ дольше
            text = resp.read().decode("utf-8")
            return resp.status, (json.loads(text) if text else None)
    except urllib.error.HTTPError as e:
        text = e.read().decode("utf-8")
        return e.code, (json.loads(text) if text else None)


# Залог завода, как в демо-сидере: цех с землёй за 95 млн ₽ — под недвижимость банк даёт до 70%
FACTORY_PLEDGE = {"collateralType": "REAL_ESTATE", "collateralValue": 95_000_000}


def submit(persona, product, amount, term, purpose, collateral=False, umbrella=False, key=None, source="MANUAL", pledge=None, expect=201):
    headers = {"X-Demo-User": urllib.parse.quote("Собственник")}
    if key:
        headers["Idempotency-Key"] = key
    status, app = call("POST", f"/companies/{INN[persona]}/applications", {
        "product": product, "amount": amount, "termMonths": term, "purpose": purpose,
        "collateral": collateral, "umbrella": umbrella, "consents": CONSENTS, "source": source, **(pledge or {}),
    }, headers)
    assert status == expect, (status, app)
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


@scenario("Кофейня: радар → овердрафт → автоодобрение → подпись → выдача (+ идемпотентность)")
def coffee():
    _, cash = call("GET", f"/companies/{INN['coffee']}/cashflow")
    offer = cash["radarOffer"]
    assert offer, cash["gap"]
    assert not cash["gap"]["structural"], "радар предлагает овердрафт только на временный разрыв"
    key = f"radar-{uuid.uuid4()}"
    first = submit("coffee", "OVERDRAFT", offer["amount"], 12, "Кассовый разрыв", key=key, source="RADAR")
    # Повтор с тем же ключом ничего не создаёт: 200 и та же заявка
    again = submit("coffee", "OVERDRAFT", offer["amount"], 12, "Кассовый разрыв", key=key, source="RADAR", expect=200)
    assert first["id"] == again["id"], "повтор с тем же Idempotency-Key создал дубль"
    app = wait_for(first, {"APPROVED", "COUNTER_OFFER", "MANUAL_REVIEW", "REJECTED"})
    assert app["status"] == "APPROVED", app["status"]
    call("POST", path(app) + "/offer/accept")
    call("POST", path(app) + "/sign")
    app = wait_for(app, {"DISBURSED"})
    print(f"    {app['number']}: {[h['to'] for h in app['history']]}")
    # Одна правда после выдачи: радар не предлагает второй лимит, второй овердрафт не принимается
    _, cash = call("GET", f"/companies/{INN['coffee']}/cashflow")
    assert cash.get("radarOffer") is None and cash["activeOverdraft"]["number"].startswith("К-"), cash.get("activeOverdraft")
    status, problem = call("POST", f"/companies/{INN['coffee']}/applications", {
        "product": "OVERDRAFT", "amount": offer["amount"], "termMonths": 12, "purpose": "Ещё лимит",
        "collateral": False, "umbrella": False, "consents": CONSENTS, "source": "MANUAL"})
    assert status == 422 and "овердрафт" in problem["detail"], (status, problem)


@scenario("Розница: клиент другого банка → NEED_INFO → загрузка выписки → одобрение")
def retail():
    app = submit("retail", "EXPRESS", 1_000_000, 24, "Закупка товара")
    wait_for(app, {"NEED_INFO"})
    # PDF не разобрать автоматически: клиент сразу видит, какой файл нужен
    body, ctype = multipart("Выписка за 6 мес.pdf", "application/pdf", b"%PDF-1.7 demo statement")
    status, problem = call("POST", path(app) + "/documents", raw=body, content_type=ctype)
    assert status == 422 and "1С" in problem["detail"], (status, problem)
    # Выгрузка 1С из банк-клиента другого банка: разбор, проверка ИНН и итогов, поток по счёту
    url = f"{BASE}/companies/{INN['retail']}/demo-statement"
    req = urllib.request.Request(url, headers={"Authorization": f"Bearer {client_token(INN['retail'])}"})
    with urllib.request.urlopen(req, timeout=30) as resp:
        statement = resp.read()
    assert statement.startswith("1CClientBankExchange".encode("cp1251")), statement[:40]
    body, ctype = multipart("kl_to_1c.txt", "text/plain", statement)
    status, uploaded = call("POST", path(app) + "/documents", raw=body, content_type=ctype)
    assert status == 200, (status, uploaded)
    parsed = uploaded["documents"][-1]["statement"]
    assert parsed["format"] == "CLIENT_BANK_EXCHANGE" and parsed["operations"] > 100, parsed
    app = wait_for(app, {"APPROVED", "COUNTER_OFFER", "REJECTED", "MANUAL_REVIEW"})
    assert app["status"] == "APPROVED", app["status"]
    check = next(c for c in app["checks"] if c["source"] == "Выписка другого банка")
    print(f"    {check['result']}; DSCR {app['decision']['dscr']}")


# Подбор — до логистики: открытая контроферта логистики (5,5 млн) по политике занимает весь запас по DSCR,
# и овердрафт ей не прошёл бы. Кофейня к этому моменту уже получила овердрафт (первый сценарий).
@scenario("Подбор: текст → цель и сумма → ранжирование P(одобрения) × ценность; тендер → гарантия")
def recommendations():
    status, r = call("POST", f"/companies/{INN['logistics']}/recommendations", {"text": "не хватает на зарплату 400 тыс"})
    assert status == 200, (status, r)
    assert r["need"]["purpose"] == "CASH_GAP" and r["need"]["amount"] == 400_000, r["need"]
    top = r["products"][0]
    assert top["product"] == "OVERDRAFT" and top["outcome"] == "APPROVED", top
    # У кофейни овердрафт уже выдан в первом сценарии: подбор объясняет, почему второй не предлагает
    _, r2 = call("POST", f"/companies/{INN['coffee']}/recommendations", {"text": "не хватает на зарплату 400 тыс"})
    overdraft = next(p for p in r2["products"] if p["product"] == "OVERDRAFT")
    assert not overdraft["eligible"] and any("уже есть овердрафт" in w for w in overdraft["whyNot"]), overdraft
    scores = [p["score"] for p in r["products"]]
    assert scores == sorted(scores, reverse=True), scores
    status, r = call("POST", f"/companies/{INN['construction']}/recommendations", {"text": "нужно обеспечение контракта по 44-ФЗ"})
    assert status == 200 and "гарантия" in (r["nothingFits"] or ""), r
    print(f"    разбор: {r['need']['source']}")


@scenario("Логистика: БКИ недоступно → заявка ждёт и повторяет → бюро вернулось → контроферта")
def logistics_with_outage():
    call("POST", "/demo/faults", headers=BANK, body={"source": "bki", "mode": "DOWN"})
    try:
        app = submit("logistics", "GROWTH", 25_000_000, 36, "Покупка транспорта")
        app = wait_for(app, {"ENRICHMENT"})
        time.sleep(4)
        _, app = call("GET", path(app))
        assert app["status"] == "ENRICHMENT" and app["enrichmentAttempts"] >= 1, app
    finally:
        call("POST", "/demo/faults", headers=BANK, body={"source": "bki", "mode": "OK"})
    app = wait_for(app, {"COUNTER_OFFER", "APPROVED", "REJECTED", "MANUAL_REVIEW"}, timeout=60)
    assert app["status"] == "COUNTER_OFFER", app["status"]
    d = app["decision"]
    assert d["modelVersion"].startswith("scorecard-") and d["dscr"] < 1 and d["alternatives"], d
    assert all(a["dscr"] >= 1.09 for a in d["alternatives"]), d["alternatives"]
    # Клиенту — без внутренней оценки банка: балл, PD и грейд остаются в бэк-офисе
    assert not {"score", "pd", "riskClass"} & set(d) and all("pd" not in a for a in d["alternatives"]), d
    print(f"    надёжность: {d['reliability']}, DSCR {d['dscr']}, вариантов: {len(d['alternatives'])}")
    print(f"    попыток обогащения: {app['enrichmentAttempts']}, предложено {app['decision']['offer']['amount']:,.0f} ₽")


@scenario("Стройка: полгода бизнесу → отказ по стоп-фактору с планом")
def construction():
    app = submit("construction", "EXPRESS", 3_000_000, 24, "Оборудование")
    app = wait_for(app, {"REJECTED", "APPROVED", "COUNTER_OFFER", "MANUAL_REVIEW"})
    assert app["status"] == "REJECTED"
    assert app["decision"]["stopFactors"] and app["decision"]["advice"]


@scenario("Залог: лимит не больше LTV × стоимость (недвижимость 70%, оборудование 50%), без оценки заявку не подать")
def collateral_ltv():
    simulate = f"/companies/{INN['factory']}/simulations"
    request = {"product": "SECURED", "amount": 55_000_000, "termMonths": 120, "collateral": True, "umbrella": False}
    status, d = call("POST", simulate, {**request, **FACTORY_PLEDGE})
    assert status == 200 and d["maxAmountByCollateral"] == 66_500_000 and d["outcome"] == "MANUAL_REVIEW", (status, d)
    # Оборудование за 80 млн — до 40 млн: поток завода тянет 55 млн, ограничивает залог
    status, d = call("POST", simulate, {**request, "collateralType": "EQUIPMENT", "collateralValue": 80_000_000})
    # Вариант в пределах залога — залоговые сделки смотрит аналитик, авторешения нет
    assert status == 200 and d["outcome"] == "MANUAL_REVIEW" and d["offer"]["amount"] <= 40_000_000, (status, d)
    assert any(a.startswith("Сумму ограничивает залог") for a in d["advice"]), d["advice"]
    equipment_offer = d["offer"]["amount"]
    # Оборудование за 8 млн — до 4 млн, меньше минимума продукта: отказ по стоп-фактору
    status, d = call("POST", simulate, {**request, "amount": 10_000_000, "collateralType": "EQUIPMENT", "collateralValue": 8_000_000})
    assert status == 200 and d["outcome"] == "REJECTED" and d["stopFactors"][0].startswith("Залога не хватает"), (status, d)
    # Вид без стоимости и заявка с залогом без оценки — 422
    status, _ = call("POST", simulate, {**request, "collateralType": "EQUIPMENT"})
    assert status == 422, status
    # У завода уже есть открытая заявка, поэтому подача без оценки — от стройки: рост с залогом по желанию
    status, problem = call("POST", f"/companies/{INN['construction']}/applications", {
        "product": "GROWTH", "amount": 5_000_000, "termMonths": 36, "purpose": "Техника",
        "collateral": True, "umbrella": False, "consents": CONSENTS, "source": "MANUAL"})
    assert status == 422 and "оценочную стоимость залога" in problem["detail"], (status, problem)
    print(f"    оборудование за 80 млн → аналитику вариант {equipment_offer:,.0f} ₽ (LTV 50%); без оценки залога — 422")


@scenario("Бэк-офис: демо-заявка завода у аналитика → контроферта андеррайтера")
def backoffice():
    status, _ = call("GET", "/backoffice/applications")
    assert status == 401, f"бэк-офис без входа отдал {status}"
    status, _ = call("POST", "/backoffice/login", {"login": BANK_LOGIN, "password": "wrong"})
    assert status == 401, status
    status, token = call("POST", "/backoffice/login", {"login": BANK_LOGIN, "password": BANK_PASSWORD})
    assert status == 200 and token["accessToken"], (status, token)
    BANK["Authorization"] = f"Bearer {token['accessToken']}"
    _, queue = call("GET", "/backoffice/applications?status=MANUAL_REVIEW", headers=BANK)
    factory = next((a for a in queue if a["companyInn"] == INN["factory"]), None)
    if factory is None:
        factory = wait_for(submit("factory", "SECURED", 55_000_000, 120, "Модернизация", collateral=True, pledge=FACTORY_PLEDGE), {"MANUAL_REVIEW"})
    status, card = call("GET", f"/backoffice/applications/{factory['id']}", headers=BANK)
    assert status == 200 and card["snapshot"]["bureau"] is not None
    # Ставка вне коридора продукта — 422 (бизнес-правило), заявка остаётся у аналитика
    status, _ = call("POST", f"/backoffice/applications/{factory['id']}/decision", {"verdict": "COUNTER_OFFER", "amount": 45_000_000, "rate": 0.9}, headers=BANK)
    assert status == 422, status
    # Одобрение — только на запрошенных условиях: другие сумма и срок оформляются контрофертой
    status, _ = call("POST", f"/backoffice/applications/{factory['id']}/decision", {"verdict": "APPROVE", "amount": 10_000_000, "termMonths": 24}, headers=BANK)
    assert status == 422, status
    status, app = call("POST", f"/backoffice/applications/{factory['id']}/decision",
                       {"verdict": "COUNTER_OFFER", "comment": "45 млн на 8 лет", "amount": 45_000_000, "termMonths": 96, "rate": 0.21}, headers=BANK)
    assert status == 200 and app["status"] == "COUNTER_OFFER" and app["decision"]["decidedBy"] == "UNDERWRITER", app
    offer = app["decision"]["offer"]
    assert offer["amount"] == 45_000_000 and offer["termMonths"] == 96, offer
    assert len(app["checks"]) == 7, app["checks"]
    assert app["history"][-1]["actor"].startswith("Андеррайтер"), app["history"][-1]
    print(f"    контроферта андеррайтера: {offer['amount']:,} ₽ на {offer['termMonths']} мес. под {offer['rate']:.1%}")


@scenario("Четыре глаза: решение от 50 млн подтверждает второй аналитик")
def four_eyes():
    # Контроферту завода из прошлого сценария клиент отклоняет и подаёт заявку заново
    _, apps = call("GET", f"/companies/{INN['factory']}/applications")
    for a in apps:
        if a["status"] not in ("CANCELLED", "REJECTED", "DISBURSED"):
            call("POST", f"/companies/{INN['factory']}/applications/{a['id']}/cancel")
    factory = wait_for(submit("factory", "SECURED", 55_000_000, 120, "Модернизация", collateral=True, pledge=FACTORY_PLEDGE), {"MANUAL_REVIEW"})
    decision = f"/backoffice/applications/{factory['id']}/decision"
    status, app = call("POST", decision, {"verdict": "APPROVE", "comment": "Залог покрывает"}, headers=BANK)
    assert status == 200 and app["status"] == "MANUAL_REVIEW" and app["pendingDecision"]["verdict"] == "APPROVE", (status, app)
    status, problem = call("POST", decision, {"verdict": "APPROVE"}, headers=BANK)
    assert status == 422 and "другой сотрудник" in problem["detail"], (status, problem)
    status, token = call("POST", "/backoffice/login", {"login": BANK_LOGIN2, "password": BANK_PASSWORD2})
    assert status == 200, (status, token)
    second = {"Authorization": f"Bearer {token['accessToken']}"}
    status, app = call("POST", decision, {"verdict": "APPROVE"}, headers=second)
    assert status == 200 and app["status"] == "APPROVED" and app.get("pendingDecision") is None, (status, app)
    signers = [h["actor"] for h in app["history"] if h["actor"].startswith("Андеррайтер")]
    assert len(set(signers)) == 2, signers
    print(f"    подписи: {', '.join(dict.fromkeys(signers))}")


@scenario("Негативные проверки: невалидный ИНН, подмена файла, чужая заявка, битый JSON, подпись без одобрения")
def negatives():
    status, problem = call("POST", "/companies/1234567890/session", {"password": CLIENT_PASSWORD})
    assert status == 422 and problem["title"], (status, problem)
    # ИНН публичен: без верного пароля кабинет не открыть, демо-кабинет не перехватить регистрацией
    status, _ = call("POST", f"/companies/{INN['coffee']}/session", {"password": "guess-1234"})
    assert status == 401, f"вход в кабинет с неверным паролем: {status}"
    status, _ = call("POST", f"/companies/{INN['coffee']}/registration", {"password": "takeover-2026"})
    assert status == 409, f"повторная регистрация демо-компании: {status}"
    app = submit("retail", "GROWTH", 1_000_000, 12, "Ремонт")
    wait_for(app, {"NEED_INFO"})
    body, ctype = multipart("statement.pdf", "application/pdf", b"MZ\x00\x01 not a pdf")
    status, problem = call("POST", path(app) + "/documents", raw=body, content_type=ctype)
    assert status == 422, (status, problem)
    # Заявка розницы, запрошенная от имени кофейни, неотличима от несуществующей
    status, _ = call("GET", f"/companies/{INN['coffee']}/applications/{app['id']}")
    assert status == 404, "чужая заявка доступна другой компании"
    status, _ = call("POST", f"/companies/{INN['coffee']}/applications/{app['id']}/cancel")
    assert status == 404, "чужую заявку можно отменить"
    status, problem = call("POST", f"/companies/{INN['coffee']}/applications", raw=b"{not json", content_type="application/json")
    assert status == 400 and problem is not None, (status, problem)
    status, _ = call("POST", path(app) + "/sign")
    assert status == 422, "подписать заявку без одобрения нельзя"
    # Кабинет — по токену компании: без токена 401, токеном кофейни заявку розницы не открыть и не подписать
    status, _ = call("GET", path(app), anonymous=True)
    assert status == 401, f"заявка открывается без токена: {status}"
    coffee = {"Authorization": f"Bearer {client_token(INN['coffee'])}"}
    for method, suffix in (("GET", ""), ("POST", "/offer/accept"), ("POST", "/sign")):
        status, _ = call(method, path(app) + suffix, headers=coffee)
        assert status == 403, f"{method} {suffix or 'заявка'} чужим токеном: {status}"


def differences(live, saved, path="$"):
    """Пути JSON, где живой контракт отличается от сохранённого."""
    if isinstance(live, dict) and isinstance(saved, dict):
        for key in sorted(set(live) | set(saved)):
            if key not in saved:
                yield f"{path}.{key}: нет в файле"
            elif key not in live:
                yield f"{path}.{key}: нет в API"
            else:
                yield from differences(live[key], saved[key], f"{path}.{key}")
    elif isinstance(live, list) and isinstance(saved, list) and len(live) == len(saved):
        for i, (a, b) in enumerate(zip(live, saved)):
            yield from differences(a, b, f"{path}[{i}]")
    elif live != saved:
        yield f"{path}: API {json.dumps(live, ensure_ascii=False)[:60]} ≠ файл {json.dumps(saved, ensure_ascii=False)[:60]}"


@scenario("Кредит после выдачи: месяц и платёж → пропуск и пени → стоп-фактор → погашение → портфель банка (имитация времени)")
def loan_life():
    inn = INN["coffee"]
    app = wait_for(submit("coffee", "EXPRESS", 800_000, 24, "Кофемашина"), {"APPROVED", "COUNTER_OFFER"})
    call("POST", path(app) + "/offer/accept")
    call("POST", path(app) + "/sign")
    wait_for(app, {"DISBURSED"})
    def card():
        _, mine = call("GET", f"/companies/{inn}/loans")
        found = next(l for l in mine if l["applicationId"] == app["id"])
        return call("GET", f"/companies/{inn}/loans/{found['id']}")[1]
    loan = card()["loan"]
    assert loan["status"] == "ACTIVE" and loan["principalOutstanding"] == app["decision"]["offer"]["amount"], loan
    assert loan["nextStep"]["amount"] == app["decision"]["offer"]["monthlyPayment"], "платёж — как в оферте"
    def advance(expect=202, headers=BANK, **body):
        status, r = call("POST", f"/demo/loans/{loan['id']}/advance", body, headers)
        assert status == expect, (status, r)
        deadline = time.time() + 20
        # Закрытый кредит дальше не идёт: его дата — день последнего платежа
        while status == 202 and (now := card()["loan"])["businessDate"] < r["until"] and now["status"] != "CLOSED":
            assert time.time() < deadline, "обработчик LoanDay не дошёл до даты"
            time.sleep(0.3)
    advance(expect=401, headers={}, months=1, behaviour="PAY")
    advance(expect=403, headers={"Authorization": f"Bearer {client_token(inn)}"}, months=1, behaviour="PAY")
    advance(months=1, behaviour="PAY")
    assert card()["loan"]["paymentsPaid"] == 1, card()["loan"]
    advance(months=1, behaviour="MISS")
    advance(days=10, behaviour="MISS")
    late = card()["loan"]
    assert late["status"] == "OVERDUE" and late["daysPastDue"] == 10 and late["penaltyDue"] > 0, late
    _, portfolio = call("GET", "/backoffice/loans?delay=UP_TO30", headers=BANK)
    assert [l["id"] for l in portfolio["loans"]] == [loan["id"]], portfolio
    _, sim = call("POST", f"/companies/{inn}/simulations", {"product": "GROWTH", "amount": 1_500_000, "termMonths": 24, "collateral": False, "umbrella": False})
    assert any(loan["number"] in s for s in sim["stopFactors"]), sim["stopFactors"]
    key = {"Idempotency-Key": str(uuid.uuid4())}
    pay = f"/companies/{inn}/loans/{loan['id']}/payments"
    status, paid = call("POST", pay, {"amount": late["dueNow"]}, key)
    assert status == 200 and paid["loan"]["status"] == "ACTIVE" and paid["loan"]["dueNow"] == 0, (status, paid)
    _, again = call("POST", pay, {"amount": late["dueNow"]}, key)
    assert len(again["operations"]) == len(paid["operations"]), "повтор платежа списал деньги ещё раз"
    status, _ = call("GET", f"/companies/{INN['retail']}/loans/{loan['id']}")
    assert status == 404, f"чужой кредит: {status}"
    _, bank = call("GET", f"/backoffice/loans/{loan['id']}", headers=BANK)
    assert bank["discrepancies"] == [], bank["discrepancies"]
    advance(months=24, behaviour="PAY")
    assert card()["loan"]["status"] == "CLOSED", card()["loan"]
    print(f"    {loan['number']}: просрочка {late['daysPastDue']} дн., пени {late['penaltyDue']} ₽, закрыт {card()['loan']['closedOn']}")


@scenario("Агент: запрос доступа → черновик → фоновые проверки → возврат и правка → подтверждение → выдача → комиссия → отзыв")
def agent_channel():
    def checked(method, route, expected=200, **kwargs):
        code, response = call(method, route, **kwargs)
        assert code == expected, (method, route, code, response)
        return response

    def login(name, password):
        response = checked("POST", "/agent/login", body={"login": name, "password": password})
        return {"Authorization": "Bearer " + response["accessToken"]}

    agent = login(os.getenv("AGENT2_LOGIN", "demin"), os.getenv("AGENT2_PASSWORD", "alfa-demo"))
    other = login(os.getenv("AGENT_LOGIN", "sokolova"), os.getenv("AGENT_PASSWORD", "alfa-demo"))
    assert checked("GET", "/agent/me", headers=agent)["id"] != checked("GET", "/agent/me", headers=other)["id"]

    # Этой паре доступ был отозван в демо-данных. Новый запрос проходит реальный цикл.
    inn = INN["coffee"]
    client = f"/companies/{inn}"
    portfolio = f"/agent/clients/{inn}/applications"
    checked("GET", "/agent/applications", 401, anonymous=True)
    checked("GET", "/agent/applications", 403, headers={"Authorization": f"Bearer {client_token(inn)}"})
    mandate = checked("POST", "/agent/mandates", headers=agent, body={
        "inn": inn, "termDays": 30, "rights": ["VIEW_APPLICATIONS", "PREPARE_APPLICATIONS", "UPLOAD_DOCUMENTS"],
    })
    assert mandate["status"] == "PENDING", mandate
    terms = {"product": "EXPRESS", "amount": 500_000, "termMonths": 24,
             "purpose": "Кофемашина для второй стойки", "collateral": False, "umbrella": False}
    checked("POST", portfolio, 404, headers=agent, body=terms)
    mandate_path = f"{client}/mandates/{mandate['id']}"
    authorized = checked("POST", mandate_path + "/confirm")
    assert authorized["status"] == "ACTIVE", authorized
    once = {**agent, "Idempotency-Key": str(uuid.uuid4())}
    draft = checked("POST", portfolio, headers=once, body=terms)
    assert draft["status"] == "DRAFT" and draft["channel"] == "AGENT", draft
    assert checked("POST", portfolio, headers=once, body=terms)["id"] == draft["id"]
    draft_path = f"{portfolio}/{draft['id']}"
    borrower_path = path(draft)
    checked("GET", draft_path, 404, headers=other)
    checked("GET", borrower_path, 404)
    assert all(row["id"] != draft["id"] for row in checked("GET", client + "/applications"))

    def wait_checks(revision):
        deadline = time.monotonic() + 60
        while True:
            result = checked("GET", draft_path + "/checks", headers=agent)
            rows = result["items"]
            if result["revision"] == revision and len(rows) == 8 and all(
                    row["status"] not in ("QUEUED", "RUNNING", "SUPERSEDED") for row in rows):
                assert all(row["status"] in ("PASSED", "WARNING") for row in rows), rows
                return result
            assert time.monotonic() < deadline, result
            time.sleep(0.8)

    def send_path(result, acknowledge):
        return (f"{draft_path}/send?expectedRevision={result['revision']}&checkToken={result['token']}"
                f"&acknowledgeWarnings={'true' if acknowledge else 'false'}")

    def docs_status(result):
        return next(row["status"] for row in result["items"] if row["gate"] == "DOCS_READY")

    revision = draft["agent"]["revision"]
    initial = wait_checks(revision)
    assert docs_status(initial) == "WARNING", initial
    checked("POST", send_path(initial, False), 422, headers=agent)
    upload, content_type = multipart("invoice.pdf", "application/pdf", b"%PDF-1.7 invoice", "OTHER")
    uploaded = checked("POST", draft_path + "/documents", headers=agent, raw=upload, content_type=content_type)
    new_revision = uploaded["agent"]["revision"]
    checked_document = wait_checks(new_revision)
    assert new_revision > revision and docs_status(checked_document) == "PASSED", uploaded
    checked("POST", send_path(initial, True), 409, headers=agent)
    sent = checked("POST", send_path(checked_document, True), headers=agent)
    assert sent["status"] == "AWAITING_CLIENT", sent

    checked("POST", borrower_path + "/return", body={"revision": new_revision, "comment": "Уменьшите сумму до 450 тыс. ₽"})
    revised = checked("PUT", f"{draft_path}?expectedRevision={new_revision}", headers=agent, body={**terms, "amount": 450_000})
    latest = revised["agent"]["revision"]
    assert latest > new_revision, revised
    checked("POST", send_path(wait_checks(latest), True), headers=agent)
    checked("POST", borrower_path + "/confirm", 409, body={"revision": new_revision, "consents": CONSENTS})
    checked("POST", borrower_path + "/confirm", 422, body={"revision": latest, "consents": {**CONSENTS, "taxData": False}})
    confirmed = checked("POST", borrower_path + "/confirm", body={"revision": latest, "consents": CONSENTS})
    assert confirmed["status"] == "SUBMITTED" and confirmed["amount"] == 450_000, confirmed
    decided = wait_for(confirmed, {"APPROVED", "COUNTER_OFFER", "REJECTED", "MANUAL_REVIEW"}, timeout=60)
    assert decided["status"] in {"APPROVED", "COUNTER_OFFER"}, decided["status"]
    checked("POST", borrower_path + "/offer/accept", 403, headers=agent)
    checked("POST", borrower_path + "/offer/accept")
    checked("POST", borrower_path + "/sign")
    wait_for(confirmed, {"DISBURSED"})
    assert checked("GET", draft_path + "/loan", headers=agent)["status"] == "ACTIVE"
    commissions = [c for c in checked("GET", "/agent/commissions", headers=agent) if c["applicationId"] == draft["id"]]
    assert len(commissions) == 1 and commissions[0]["amount"] > 0, commissions
    final = checked("GET", draft_path, headers=agent)
    assert {"AGENT", "CLIENT", "SYSTEM"} <= {event["role"] for event in final["history"]}, final["history"]
    revoked = checked("POST", mandate_path + "/revoke")
    assert revoked["status"] == "REVOKED", revoked
    checked("GET", draft_path, 404, headers=agent)
    assert all(a["id"] != draft["id"] for a in checked("GET", "/agent/applications", headers=agent))
    print(f"    {final['number']}: {final['status']}, комиссия {commissions[0]['amount']:,.0f} ₽; доступ отозван")


@scenario("Контракт: живой OpenAPI совпадает с docs/api/openapi.json, Postman покрывает каждый метод")
def contract():
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    with urllib.request.urlopen(BASE.removesuffix("/api/v1") + "/openapi/v1.json") as r:
        live = json.load(r)
    with open(os.path.join(root, "docs", "api", "openapi.json"), encoding="utf-8") as f:
        saved = json.load(f)
    methods = lambda doc: {(m.upper(), p) for p, ops in doc["paths"].items() for m in ops if m in ("get", "post", "put", "patch", "delete")}
    missing, extra = methods(live) - methods(saved), methods(saved) - methods(live)
    assert not missing and not extra, f"перевыгрузите docs/api/openapi.json: нет в файле {sorted(missing)}, лишние {sorted(extra)}"
    # Схема целиком: поля DTO, перечисления, коды ответов, security. servers зависит от стенда — не сравнивается
    drift = list(differences({k: v for k, v in live.items() if k != "servers"}, {k: v for k, v in saved.items() if k != "servers"}))
    assert not drift, f"схема разошлась с docs/api/openapi.json ({len(drift)} мест, первые: {drift[:5]}) — python scripts/export_openapi.py"
    with open(os.path.join(root, "docs", "api", "alfa-vovremya.postman_collection.json"), encoding="utf-8") as f:
        collection = json.load(f)
    def requests(items):
        for item in items:
            yield from requests(item["item"]) if "item" in item else [item["request"]]
    covered = set()
    for request in requests(collection["item"]):
        url = "/" + "/".join(request["url"]["path"]) if isinstance(request["url"], dict) else request["url"].split("}}", 1)[-1]
        covered.add((request["method"], url.split("?")[0]))
    def matches(path, url):
        a, b = path.split("/"), url.split("/")
        return len(a) == len(b) and all(x == y or x.startswith("{") for x, y in zip(a, b))
    uncovered = sorted(f"{m} {p}" for m, p in methods(live) if not any(m == cm and matches(p, cu) for cm, cu in covered))
    print(f"    методов API: {len(methods(live))}, запросов Postman: {sum(1 for _ in requests(collection['item']))}")
    assert not uncovered, f"нет запроса в Postman: {uncovered}"


def reset_demo():
    status, token = call("POST", "/backoffice/login", {"login": BANK_LOGIN, "password": BANK_PASSWORD})
    assert status == 200, f"вход аналитика: {status}"
    BANK["Authorization"] = "Bearer " + token["accessToken"]
    return call("POST", "/demo/reset", headers=BANK)[0]


if __name__ == "__main__":
    reset = reset_demo()
    print("Данные демо-стенда сброшены" if reset == 204 else f"Сброс недоступен ({reset}) — сценарии идут по текущим данным")
    sys.stdout.reconfigure(encoding="utf-8")  # консоль Windows по умолчанию cp1251
    for run in (coffee, retail, recommendations, logistics_with_outage, construction, collateral_ltv, backoffice, four_eyes, negatives, loan_life, agent_channel, contract):
        run()
    print("Все сценарии пройдены")
