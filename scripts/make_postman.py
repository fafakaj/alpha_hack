"""Генерирует Postman-коллекцию сквозного сценария: docs/api/alfa-vovremya.postman_collection.json

Запуск: python scripts/make_postman.py
Импорт: Postman → Import → файл; переменная baseUrl по умолчанию http://localhost:8088.
Порядок запросов = сценарий проверки из README; тесты в коллекции проверяют статусы и переносят id заявок между шагами.
"""

import json
import uuid
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / "docs" / "api" / "alfa-vovremya.postman_collection.json"
CONSENTS = {"creditBureau": True, "personalData": True, "taxData": True}


def req(name, method, path, body=None, tests=None, headers=None, description="", form=None):
    if path.startswith("/backoffice/") and not path.startswith("/backoffice/login") and "401" not in name:
        headers = {"Authorization": "Bearer {{bankToken}}", **(headers or {})}
    item = {
        "name": name,
        "request": {
            "method": method,
            "header": [{"key": k, "value": v} for k, v in (headers or {}).items()],
            "url": "{{baseUrl}}/api/v1" + path,
            "description": description,
        },
    }
    if body is not None:
        item["request"]["header"].append({"key": "Content-Type", "value": "application/json"})
        item["request"]["body"] = {"mode": "raw", "raw": json.dumps(body, ensure_ascii=False, indent=2)}
    if form is not None:
        item["request"]["body"] = {"mode": "formdata", "formdata": form}
    if tests:
        item["event"] = [{"listen": "test", "script": {"type": "text/javascript", "exec": tests}}]
    return item


def status_is(code, extra=()):
    return [f"pm.test('HTTP {code}', () => pm.response.to.have.status({code}));", *extra]


def wait_status(var_inn, var_id, statuses):
    """Опрос статуса: конвейер асинхронный, шаги идут с паузой ~1,2 с"""
    allowed = json.dumps(statuses)
    return [
        "const app = pm.response.json();",
        f"const target = {allowed};",
        "if (!target.includes(app.status)) {",
        "  const tries = Number(pm.collectionVariables.get('tries') || 0) + 1;",
        "  pm.collectionVariables.set('tries', tries);",
        "  if (tries < 40) { setTimeout(() => {}, 1000); pm.execution.setNextRequest(pm.info.requestName); return; }",
        "}",
        "pm.collectionVariables.set('tries', 0);",
        f"pm.test('Статус ' + app.status, () => pm.expect(target).to.include(app.status));",
    ]


coffee, retail, factory = "{{innCoffee}}", "{{innRetail}}", "{{innFactory}}"

folders = [
    {
        "name": "0. Справочники и здоровье",
        "item": [
            req("Health ready", "GET", "/../../health/ready".replace("/api/v1", ""), tests=status_is(200)),
            req("Сброс демо-данных (повторный прогон)", "POST", "/demo/reset", tests=status_is(204)),
            req("Продукты", "GET", "/products", tests=status_is(200)),
            req("Демо-компании", "GET", "/companies", tests=status_is(200)),
            req("Профиль компании (ЕГРЮЛ + обороты)", "GET", f"/companies/{coffee}", tests=status_is(200)),
            req("Статус ИИ", "GET", "/ai/status", tests=status_is(200)),
        ],
    },
    {
        "name": "1. Кофейня: радар → овердрафт → выдача",
        "item": [
            req("Прогноз денег и предложение радара", "GET", f"/companies/{coffee}/cashflow", tests=status_is(200, [
                "const c = pm.response.json();",
                "pm.test('Радар видит разрыв', () => pm.expect(c.radarOffer).to.not.be.null);",
                "pm.collectionVariables.set('radarAmount', c.radarOffer.amount);",
            ])),
            req("Подбор продукта по тексту (LLM по JSON-схеме или правила)", "POST", f"/companies/{coffee}/recommendations",
                {"text": "не хватает на зарплату 400 тыс"},
                tests=status_is(200, [
                    "const r = pm.response.json();",
                    "pm.test('Цель и сумма разобраны', () => { pm.expect(r.need.purpose).to.eql('CASH_GAP'); pm.expect(r.need.amount).to.eql(400000); });",
                    "pm.test('Первым — овердрафт', () => pm.expect(r.products[0].product).to.eql('OVERDRAFT'));",
                ])),
            req("Симулятор (мягкая проверка)", "POST", f"/companies/{coffee}/simulations",
                {"product": "OVERDRAFT", "amount": 450000, "termMonths": 12, "collateral": False, "umbrella": False},
                tests=status_is(200, [
                    "const d = pm.response.json();",
                    "pm.test('Одобрение', () => pm.expect(d.outcome).to.eql('APPROVED'));",
                    "pm.test('Паспорт: PD, DSCR, версия модели', () => { pm.expect(d.pd).to.be.below(0.06); pm.expect(d.dscr).to.be.above(1.25); pm.expect(d.modelVersion).to.include('scorecard'); });",
                ])),
            req("Подать заявку из радара (Idempotency-Key)", "POST", f"/companies/{coffee}/applications",
                {"product": "OVERDRAFT", "amount": "{{radarAmount}}", "termMonths": 12, "purpose": "Кассовый разрыв",
                 "collateral": False, "umbrella": False, "source": "RADAR", "consents": CONSENTS},
                headers={"Idempotency-Key": "{{$guid}}", "X-Demo-User": "%D0%90%D0%BD%D0%BD%D0%B0"},
                tests=status_is(201, ["pm.collectionVariables.set('coffeeApp', pm.response.json().id);"])),
            req("Ждём решение конвейера", "GET", f"/companies/{coffee}/applications/{{{{coffeeApp}}}}",
                tests=wait_status("innCoffee", "coffeeApp", ["APPROVED"])),
            req("Объяснение решения (ИИ или правила)", "GET", f"/companies/{coffee}/applications/{{{{coffeeApp}}}}/explanation", tests=status_is(200)),
            req("Принять оферту", "POST", f"/companies/{coffee}/applications/{{{{coffeeApp}}}}/offer/accept", tests=status_is(200)),
            req("Подписать", "POST", f"/companies/{coffee}/applications/{{{{coffeeApp}}}}/sign", tests=status_is(200)),
            req("Ждём зачисление", "GET", f"/companies/{coffee}/applications/{{{{coffeeApp}}}}",
                tests=wait_status("innCoffee", "coffeeApp", ["DISBURSED"])),
        ],
    },
    {
        "name": "2. Розница: нужна выписка → загрузка → одобрение",
        "item": [
            req("Подать экспресс-кредит", "POST", f"/companies/{retail}/applications",
                {"product": "EXPRESS", "amount": 1000000, "termMonths": 24, "purpose": "Закупка товара",
                 "collateral": False, "umbrella": False, "source": "MANUAL", "consents": CONSENTS},
                headers={"Idempotency-Key": "{{$guid}}"},
                tests=status_is(201, ["pm.collectionVariables.set('retailApp', pm.response.json().id);"])),
            req("Ждём NEED_INFO", "GET", f"/companies/{retail}/applications/{{{{retailApp}}}}", tests=wait_status("innRetail", "retailApp", ["NEED_INFO"])),
            req("Загрузить выписку (PDF)", "POST", f"/companies/{retail}/applications/{{{{retailApp}}}}/documents",
                form=[{"key": "kind", "value": "BANK_STATEMENT", "type": "text"}, {"key": "file", "type": "file", "src": "statement.pdf"}],
                description="Выберите любой PDF-файл до 5 МБ: сигнатура %PDF проверяется на сервере.", tests=status_is(200)),
            req("Ждём одобрение", "GET", f"/companies/{retail}/applications/{{{{retailApp}}}}", tests=wait_status("innRetail", "retailApp", ["APPROVED"])),
        ],
    },
    {
        "name": "3. Бэк-офис: завод у аналитика",
        "item": [
            req("Без входа бэк-офис закрыт → 401", "GET", "/backoffice/applications", tests=status_is(401)),
            req("Вход аналитика (демо-учётка)", "POST", "/backoffice/login", {"login": "analyst", "password": "alfa-demo"}, tests=status_is(200, [
                "pm.collectionVariables.set('bankToken', pm.response.json().accessToken);",
            ])),
            req("Очередь MANUAL_REVIEW", "GET", "/backoffice/applications?status=MANUAL_REVIEW", tests=status_is(200, [
                f"const f = pm.response.json().find(a => a.companyInn === pm.collectionVariables.get('innFactory'));",
                "pm.test('Заявка завода в очереди', () => pm.expect(f).to.exist);",
                "pm.collectionVariables.set('factoryApp', f.id);",
            ])),
            req("Требуют внимания: конвейер исчерпал повторы", "GET", "/backoffice/applications/attention", tests=status_is(200, [
                "pm.test('Список задержанных заявок', () => pm.expect(pm.response.json()).to.be.an('array'));",
            ])),
            req("Повторить шаг заявки, которая не задержана → 422", "POST", "/backoffice/applications/{{factoryApp}}/retry", tests=status_is(422)),
            req("Карточка со снимком источников", "GET", "/backoffice/applications/{{factoryApp}}", tests=status_is(200)),
            req("Сводка для аналитика (ИИ или правила)", "GET", "/backoffice/applications/{{factoryApp}}/copilot", tests=status_is(200)),
            req("Ставка вне коридора продукта → 422", "POST", "/backoffice/applications/{{factoryApp}}/decision",
                {"verdict": "COUNTER_OFFER", "amount": 45000000, "rate": 0.9}, tests=status_is(422)),
            req("Решение андеррайтера: контроферта на своих условиях", "POST", "/backoffice/applications/{{factoryApp}}/decision",
                {"verdict": "COUNTER_OFFER", "comment": "45 млн на 8 лет", "amount": 45000000, "termMonths": 96, "rate": 0.175},
                tests=status_is(200, [
                    "const o = pm.response.json().decision.offer;",
                    "pm.test('Условия аналитика применены', () => { pm.expect(o.amount).to.eql(45000000); pm.expect(o.termMonths).to.eql(96); });",
                ])),
        ],
    },
    {
        "name": "4. ИИ-ассистент",
        "item": [
            req("Хватит ли денег?", "POST", f"/companies/{coffee}/assistant",
                {"message": "Хватит ли денег на зарплату в ближайший месяц?", "history": []}, tests=status_is(200)),
            req("Сколько дадут?", "POST", "/companies/{{innLogistics}}/assistant",
                {"message": "Сколько дадут на 25 млн на тягачи?", "history": []}, tests=status_is(200)),
        ],
    },
    {
        "name": "5. Надёжность и безопасность",
        "item": [
            req("Сбой БКИ: включить", "POST", "/demo/faults", {"source": "bki", "mode": "DOWN"}, tests=status_is(200)),
            req("Подать заявку при сбое", "POST", "/companies/{{innLogistics}}/applications",
                {"product": "GROWTH", "amount": 25000000, "termMonths": 36, "purpose": "Покупка транспорта",
                 "collateral": False, "umbrella": False, "source": "MANUAL", "consents": CONSENTS},
                headers={"Idempotency-Key": "{{$guid}}"},
                tests=status_is(201, ["pm.collectionVariables.set('logApp', pm.response.json().id);"])),
            req("Заявка ждёт в ENRICHMENT", "GET", "/companies/{{innLogistics}}/applications/{{logApp}}",
                tests=wait_status("innLogistics", "logApp", ["ENRICHMENT"])),
            req("Сбой БКИ: выключить", "POST", "/demo/faults", {"source": "bki", "mode": "OK"}, tests=status_is(200)),
            req("Конвейер продолжил: контроферта", "GET", "/companies/{{innLogistics}}/applications/{{logApp}}",
                tests=wait_status("innLogistics", "logApp", ["COUNTER_OFFER"])),
            req("Контроферта: DSCR и варианты", "GET", "/companies/{{innLogistics}}/applications/{{logApp}}", tests=status_is(200, [
                "const d = pm.response.json().decision;",
                "pm.test('На 25 млн поток не покрывает платежи', () => pm.expect(d.dscr).to.be.below(1));",
                "pm.test('Каждый вариант проходит по DSCR', () => d.alternatives.forEach(a => pm.expect(a.dscr).to.be.at.least(1.09)));",
            ])),
            req("Тендер → кредит не подходит, нужна гарантия", "POST", "/companies/{{innLogistics}}/recommendations",
                {"text": "нужно обеспечение контракта по 44-ФЗ"},
                tests=status_is(200, ["pm.test('Честное «ничего не подходит»', () => pm.expect(pm.response.json().nothingFits).to.include('гарантия'));"])),
            req("Залог: оборудование за 80 млн → не больше 50% (LTV)", "POST", f"/companies/{factory}/simulations",
                {"product": "SECURED", "amount": 60000000, "termMonths": 120, "collateral": True, "umbrella": False,
                 "collateralType": "EQUIPMENT", "collateralValue": 80000000},
                tests=status_is(200, [
                    "const d = pm.response.json();",
                    "pm.test('Лимит по залогу 40 млн', () => pm.expect(d.maxAmountByCollateral).to.eql(40000000));",
                    "pm.test('Контроферта в пределах залога', () => pm.expect(d.offer.amount).to.be.at.most(40000000));",
                ])),
            req("Чужая заявка → 404", "GET", f"/companies/{coffee}/applications/{{{{retailApp}}}}", tests=status_is(404)),
            req("Невалидный ИНН → 422", "GET", "/companies/1234567890", tests=status_is(422)),
            req("Подпись без одобрения → 422", "POST", f"/companies/{retail}/applications/{{{{retailApp}}}}/sign", tests=status_is(422)),
            req("Вторая открытая заявка на тот же продукт → 422 с номером первой", "POST", f"/companies/{retail}/applications",
                {"product": "EXPRESS", "amount": 1000000, "termMonths": 24, "purpose": "Закупка товара",
                 "collateral": False, "umbrella": False, "source": "MANUAL", "consents": CONSENTS},
                tests=status_is(422, ["pm.test('Названа открытая заявка', () => pm.expect(pm.response.json().detail).to.match(/A-\\d+/));"])),
        ],
    },
]

collection = {
    "info": {
        "_postman_id": str(uuid.uuid5(uuid.NAMESPACE_URL, "alfa-vovremya")),
        "name": "Альфа Вовремя — сквозной сценарий",
        "description": "Запускайте папки по порядку (Runner). Стек: docker compose up. Первый запрос сбрасывает демо-данные. Кабинет клиента — без входа, бэк-офис — вход аналитика (analyst / alfa-demo).",
        "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json",
    },
    "variable": [
        {"key": "baseUrl", "value": "http://localhost:8088"},
        {"key": "innCoffee", "value": "165552601875"},
        {"key": "innLogistics", "value": "6316159084"},
        {"key": "innRetail", "value": "667013186014"},
        {"key": "innFactory", "value": "5260913900"},
        {"key": "tries", "value": "0"},
        {"key": "bankToken", "value": ""},
    ],
    "item": folders,
}
# Health лежит вне /api/v1
collection["item"][0]["item"][0]["request"]["url"] = "{{baseUrl}}/health/ready"

OUT.write_text(json.dumps(collection, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{OUT} · запросов: {sum(len(f['item']) for f in folders)}")
