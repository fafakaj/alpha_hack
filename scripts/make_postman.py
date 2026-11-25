"""Генерирует Postman-коллекцию сквозного сценария: docs/api/alfa-vovremya.postman_collection.json

Запуск: python scripts/make_postman.py
Импорт: Postman → Import → файл; переменная baseUrl по умолчанию http://localhost:8088.
Порядок запросов = сценарий проверки из README; тесты в коллекции проверяют статусы и переносят id заявок между шагами.
"""

import json
import re
import uuid
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / "docs" / "api" / "alfa-vovremya.postman_collection.json"
CONSENTS = {"creditBureau": True, "personalData": True, "taxData": True}


def req(name, method, path, body=None, tests=None, headers=None, description="", form=None):
    if path.startswith("/backoffice/") and not path.startswith("/backoffice/login") and "401" not in name:
        headers = {"Authorization": "Bearer {{bankToken}}", **(headers or {})}
    # Кабинет компании — с токеном её сессии: {{innCoffee}} → {{tokenCoffee}} (выдаёт папка 0)
    company = re.match(r"/companies/\{\{inn(\w+)\}\}(/|$)", path)
    if company and not path.endswith("/session") and "401" not in name and "Authorization" not in (headers or {}):
        headers = {"Authorization": f"Bearer {{{{token{company.group(1)}}}}}", **(headers or {})}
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


def raw_upload(name, path, text_var, filename, tests):
    """Загрузка файла без файла на диске: текст из переменной коллекции уходит телом multipart/form-data"""
    item = req(name, "POST", path, tests=tests)
    boundary = "alfa-vovremya-boundary"
    item["request"]["header"].append({"key": "Content-Type", "value": f"multipart/form-data; boundary={boundary}"})
    item["request"]["body"] = {"mode": "raw", "raw": (
        f"--{boundary}\r\nContent-Disposition: form-data; name=\"kind\"\r\n\r\nBANK_STATEMENT\r\n"
        f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{filename}\"\r\n"
        f"Content-Type: text/plain\r\n\r\n{{{{{text_var}}}}}\r\n--{boundary}--\r\n")}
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
            *[req(f"Вход в кабинет: {title}", "POST", f"/companies/{{{{inn{key}}}}}/session", {"password": "{{clientPassword}}"}, tests=status_is(200, [
                f"pm.collectionVariables.set('token{key}', pm.response.json().accessToken);",
                "pm.test('Токен на 8 часов', () => pm.expect(pm.response.json().expiresIn).to.eql(28800));",
            ])) for key, title in (("Coffee", "кофейня"), ("Logistics", "логистика"), ("Retail", "ИП Ковалёв"), ("Factory", "завод"))],
            req("Профиль компании (ЕГРЮЛ + обороты)", "GET", f"/companies/{coffee}", tests=status_is(200)),
            req("Статус ИИ", "GET", "/ai/status", tests=status_is(200)),
        ],
    },
    {
        "name": "1. Кофейня: радар → овердрафт → выдача",
        "item": [
            req("Лента клиента: сигналы профиля и карточки «почему я это вижу»", "GET", f"/companies/{coffee}/feed", tests=status_is(200, [
                "const f = pm.response.json();",
                "pm.test('Первая карточка — радар', () => pm.expect(f.items[0].id).to.eql('radar'));",
                "pm.collectionVariables.set('feedItem', f.items[0].id);",
            ])),
            req("События ленты: показ и клик", "POST", f"/companies/{coffee}/feed/events",
                {"events": [{"cardId": "{{feedItem}}", "kind": "IMPRESSION"}, {"cardId": "{{feedItem}}", "kind": "CLICK"}]},
                tests=status_is(204)),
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
                    "pm.test('Паспорт клиента: DSCR, версия модели, без PD и класса риска', () => { pm.expect(d).to.not.have.property('pd'); pm.expect(d).to.not.have.property('riskClass'); pm.expect(d.dscr).to.be.above(1.25); pm.expect(d.modelVersion).to.include('scorecard'); });",
                    # Один ключ на подачу и её повтор: повтор должен вернуть ту же заявку
                    "pm.collectionVariables.set('coffeeKey', pm.variables.replaceIn('{{$guid}}'));",
                ])),
            req("Подать заявку из радара (Idempotency-Key)", "POST", f"/companies/{coffee}/applications",
                {"product": "OVERDRAFT", "amount": "{{radarAmount}}", "termMonths": 12, "purpose": "Кассовый разрыв",
                 "collateral": False, "umbrella": False, "source": "RADAR", "consents": CONSENTS},
                headers={"Idempotency-Key": "{{coffeeKey}}", "X-Demo-User": "%D0%90%D0%BD%D0%BD%D0%B0"},
                tests=status_is(201, ["pm.collectionVariables.set('coffeeApp', pm.response.json().id);"])),
            req("Повтор с тем же Idempotency-Key → 200, та же заявка", "POST", f"/companies/{coffee}/applications",
                {"product": "OVERDRAFT", "amount": "{{radarAmount}}", "termMonths": 12, "purpose": "Кассовый разрыв",
                 "collateral": False, "umbrella": False, "source": "RADAR", "consents": CONSENTS},
                headers={"Idempotency-Key": "{{coffeeKey}}", "X-Demo-User": "%D0%90%D0%BD%D0%BD%D0%B0"},
                tests=status_is(200, ["pm.test('Та же заявка', () => pm.expect(pm.response.json().id).to.eql(pm.collectionVariables.get('coffeeApp')));"])),
            req("Ждём решение конвейера", "GET", f"/companies/{coffee}/applications/{{{{coffeeApp}}}}",
                tests=wait_status("innCoffee", "coffeeApp", ["APPROVED"])),
            req("Объяснение решения (ИИ или правила)", "GET", f"/companies/{coffee}/applications/{{{{coffeeApp}}}}/explanation", tests=status_is(200)),
            req("Принять оферту", "POST", f"/companies/{coffee}/applications/{{{{coffeeApp}}}}/offer/accept", tests=status_is(200)),
            req("Подписать", "POST", f"/companies/{coffee}/applications/{{{{coffeeApp}}}}/sign", tests=status_is(200)),
            req("Ждём зачисление", "GET", f"/companies/{coffee}/applications/{{{{coffeeApp}}}}",
                tests=wait_status("innCoffee", "coffeeApp", ["DISBURSED"])),
            req("Заявки компании", "GET", f"/companies/{coffee}/applications", tests=status_is(200, [
                "pm.test('Выданный овердрафт в списке', () => pm.expect(pm.response.json().map(a => a.status)).to.include('DISBURSED'));",
            ])),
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
            req("Демо-выписка 1С из банк-клиента другого банка", "GET", f"/demo/statements/{retail}", tests=status_is(200, [
                "pm.test('Формат обмена 1С', () => pm.expect(pm.response.text()).to.include('1CClientBankExchange'));",
                "pm.collectionVariables.set('statementText', pm.response.text());",
            ])),
            raw_upload("Загрузить выписку 1С → разбор операций", f"/companies/{retail}/applications/{{{{retailApp}}}}/documents",
                       "statementText", "kl_to_1c.txt", tests=status_is(200, [
                           "const st = pm.response.json().documents.slice(-1)[0].statement;",
                           "pm.test('Выписка разобрана', () => { pm.expect(st.format).to.eql('CLIENT_BANK_EXCHANGE'); pm.expect(st.operations).to.be.above(100); });",
                       ])),
            req("Ждём одобрение", "GET", f"/companies/{retail}/applications/{{{{retailApp}}}}", tests=wait_status("innRetail", "retailApp", ["APPROVED"])),
            req("Выписка в заявке", "GET", f"/companies/{retail}/applications/{{{{retailApp}}}}", tests=status_is(200, [
                "const docs = pm.response.json().documents;",
                "pm.test('Выписка приложена', () => pm.expect(docs).to.have.lengthOf.at.least(1));",
                "pm.collectionVariables.set('retailDoc', docs[0].id);",
            ])),
        ],
    },
    {
        "name": "3. Бэк-офис: завод у аналитика",
        "item": [
            req("Без входа бэк-офис закрыт → 401", "GET", "/backoffice/applications", tests=status_is(401)),
            req("Вход аналитика (демо-учётка)", "POST", "/backoffice/login", {"login": "analyst", "password": "alfa-demo"}, tests=status_is(200, [
                "pm.collectionVariables.set('bankToken', pm.response.json().accessToken);",
            ])),
            req("Кто вошёл: имя и роль", "GET", "/backoffice/me", tests=status_is(200, [
                "pm.test('Роль андеррайтера', () => pm.expect(pm.response.json().roles).to.include('underwriter'));",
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
            req("Предпросмотр контроферты: платёж и минимальная ставка", "POST", "/backoffice/applications/{{factoryApp}}/decision/preview",
                {"amount": 45_000_000, "termMonths": 96, "rate": 0.21},
                tests=status_is(200, [
                    "const b = pm.response.json();",
                    "pm.test('Платёж посчитан, минимальная ставка названа', () => { pm.expect(b.offer.monthlyPayment).to.be.above(0); pm.expect(b.minRate).to.be.above(0); });",
                ])),
            req("Решение андеррайтера: контроферта на своих условиях", "POST", "/backoffice/applications/{{factoryApp}}/decision",
                {"verdict": "COUNTER_OFFER", "comment": "45 млн на 8 лет", "amount": 45000000, "termMonths": 96, "rate": 0.21},
                tests=status_is(200, [
                    "const o = pm.response.json().decision.offer;",
                    "pm.test('Условия аналитика применены', () => { pm.expect(o.amount).to.eql(45000000); pm.expect(o.termMonths).to.eql(96); });",
                ])),
            req("Скачать выписку из заявки розницы", "GET", "/backoffice/applications/{{retailApp}}/documents/{{retailDoc}}", tests=status_is(200)),
            req("Метрики пилота: воронки по источникам", "GET", "/backoffice/metrics", tests=status_is(200, [
                "pm.test('Воронки есть', () => pm.expect(pm.response.json().funnels).to.be.an('array').that.is.not.empty);",
            ])),
            req("Материалы ленты с условиями показа", "GET", "/backoffice/feed/cards", tests=status_is(200, [
                "const cards = pm.response.json();",
                "pm.test('Материалы есть', () => pm.expect(cards).to.not.be.empty);",
                "pm.collectionVariables.set('feedCard', cards[0].id);",
            ])),
            req("Аналитик не меняет ленту → 403", "POST", "/backoffice/feed/cards/{{feedCard}}", {"enabled": True, "priority": 50}, tests=status_is(403)),
            req("Вход маркетолога (демо-учётка)", "POST", "/backoffice/login", {"login": "marketing", "password": "alfa-demo"}, tests=status_is(200, [
                "pm.collectionVariables.set('marketingToken', pm.response.json().accessToken);",
            ])),
            req("Маркетинг: приоритет карточки ленты", "POST", "/backoffice/feed/cards/{{feedCard}}", {"enabled": True, "priority": 60},
                headers={"Authorization": "Bearer {{marketingToken}}"},
                tests=status_is(200, ["pm.test('Кто менял — записано', () => pm.expect(pm.response.json().updatedBy).to.not.be.empty);"])),
            req("Маркетингу заявки закрыты → 403", "GET", "/backoffice/applications",
                headers={"Authorization": "Bearer {{marketingToken}}"}, tests=status_is(403)),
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
            req("Клиент отказался от контроферты: отменить заявку", "POST", "/companies/{{innLogistics}}/applications/{{logApp}}/cancel",
                tests=status_is(200, ["pm.test('Отменена', () => pm.expect(pm.response.json().status).to.eql('CANCELLED'));"])),
            req("Тендер → кредит не подходит, нужна гарантия", "POST", "/companies/{{innLogistics}}/recommendations",
                {"text": "нужно обеспечение контракта по 44-ФЗ"},
                tests=status_is(200, ["pm.test('Честное «ничего не подходит»', () => pm.expect(pm.response.json().nothingFits).to.include('гарантия'));"])),
            req("Залог: оборудование за 80 млн → не больше 50% (LTV)", "POST", f"/companies/{factory}/simulations",
                {"product": "SECURED", "amount": 55000000, "termMonths": 120, "collateral": True, "umbrella": False,
                 "collateralType": "EQUIPMENT", "collateralValue": 80000000},
                tests=status_is(200, [
                    "const d = pm.response.json();",
                    "pm.test('Лимит по залогу 40 млн', () => pm.expect(d.maxAmountByCollateral).to.eql(40000000));",
                    "pm.test('Контроферта в пределах залога', () => pm.expect(d.offer.amount).to.be.at.most(40000000));",
                ])),
            req("Чужая заявка → 404", "GET", f"/companies/{coffee}/applications/{{{{retailApp}}}}", tests=status_is(404)),
            req("Невалидный ИНН → 422", "POST", "/companies/1234567890/session", {"password": "{{clientPassword}}"}, tests=status_is(422)),
            req("Неверный пароль кабинета → 401", "POST", f"/companies/{coffee}/session", {"password": "guess-1234"}, tests=status_is(401)),
            req("Регистрация занятого ИНН → 409", "POST", f"/companies/{coffee}/registration", {"password": "takeover-2026"}, tests=status_is(409)),
            req("Кабинет без токена → 401", "GET", f"/companies/{retail}/applications/{{{{retailApp}}}}", tests=status_is(401)),
            req("Токен кофейни на заявку ИП → 403", "POST", f"/companies/{retail}/applications/{{{{retailApp}}}}/sign",
                headers={"Authorization": "Bearer {{tokenCoffee}}"}, tests=status_is(403)),
            req("Калькулятор: сумма ниже минимума продукта → 422, как у заявки", "POST", f"/companies/{coffee}/simulations",
                {"product": "GROWTH", "amount": 500000, "termMonths": 24, "collateral": False, "umbrella": False},
                tests=status_is(422, ["pm.test('Названы границы суммы', () => pm.expect(pm.response.json().detail).to.match(/^Сумма для продукта/));"])),
            req("Подпись без одобрения → 422", "POST", f"/companies/{retail}/applications/{{{{retailApp}}}}/sign", tests=status_is(422)),
            req("Вторая открытая заявка на тот же продукт → 422 с номером первой", "POST", f"/companies/{retail}/applications",
                {"product": "EXPRESS", "amount": 1000000, "termMonths": 24, "purpose": "Закупка товара",
                 "collateral": False, "umbrella": False, "source": "MANUAL", "consents": CONSENTS},
                tests=status_is(422, ["pm.test('Названа открытая заявка', () => pm.expect(pm.response.json().detail).to.match(/A-\\d+/));"])),
        ],
    },
    {
        "name": "6. Агент: ответ клиента и уведомления",
        "item": [
            req("Доступы агентов", "GET", "/companies/{{innLogistics}}/mandates", tests=status_is(200, [
                "const m = pm.response.json()[0];",
                "pm.test('Агент активен, клиент знает о вознаграждении', () => { pm.expect(m.status).to.eql('ACTIVE'); pm.expect(m.agentReceivesCommission).to.eql(true); });",
                "pm.collectionVariables.set('mandate', m.id);",
            ])),
            req("Подтвердить уже действующий доступ → 422", "POST", "/companies/{{innLogistics}}/mandates/{{mandate}}/confirm", tests=status_is(422)),
            req("Заявка агента ждёт клиента", "GET", "/companies/{{innLogistics}}/applications", tests=status_is(200, [
                "const a = pm.response.json().find(x => x.status === 'AWAITING_CLIENT');",
                "pm.test('Есть заявка на подтверждение', () => pm.expect(a).to.exist);",
                "pm.collectionVariables.set('agentApp', a.id); pm.collectionVariables.set('agentRevision', a.agent.revision);",
            ])),
            req("Вернуть устаревшую редакцию → 409", "POST", "/companies/{{innLogistics}}/applications/{{agentApp}}/return",
                {"comment": "Другой срок", "revision": 999}, tests=status_is(409)),
            req("Подтвердить без согласий → 422", "POST", "/companies/{{innLogistics}}/applications/{{agentApp}}/confirm",
                {"revision": "{{agentRevision}}"}, tests=status_is(422)),
            req("Подтвердить заявку агента", "POST", "/companies/{{innLogistics}}/applications/{{agentApp}}/confirm",
                {"revision": "{{agentRevision}}", "consents": CONSENTS},
                tests=status_is(200, ["pm.test('Ушла в банк', () => pm.expect(pm.response.json().status).to.eql('SUBMITTED'));"])),
            req("Отозвать доступ агента", "POST", "/companies/{{innLogistics}}/mandates/{{mandate}}/revoke",
                tests=status_is(200, ["pm.test('Отозван', () => pm.expect(pm.response.json().status).to.eql('REVOKED'));"])),
            req("Уведомления клиента", "GET", "/companies/{{innLogistics}}/notifications", tests=status_is(200, [
                "pm.collectionVariables.set('notification', pm.response.json().items[0].id);"])),
            req("Прочитать уведомление", "POST", "/companies/{{innLogistics}}/notifications/{{notification}}/read", tests=status_is(204)),
            req("Прочитать все уведомления", "POST", "/companies/{{innLogistics}}/notifications/read", tests=status_is(204)),
            req("Уведомления аналитиков", "GET", "/backoffice/notifications", tests=status_is(200, [
                "pm.collectionVariables.set('bankNotification', pm.response.json().items[0].id);"])),
            req("Аналитик прочитал уведомление", "POST", "/backoffice/notifications/{{bankNotification}}/read", tests=status_is(204)),
            req("Аналитик прочитал все", "POST", "/backoffice/notifications/read", tests=status_is(204)),
        ],
    },
    {
        "name": "7. Кредит после выдачи",
        "item": [
            req("Мои кредиты: овердрафт кофейни", "GET", f"/companies/{coffee}/loans", tests=status_is(200, [
                "const l = pm.response.json()[0];",
                "pm.test('Кредит создан при выдаче', () => pm.expect(l.number).to.match(/^К-/));",
                "pm.collectionVariables.set('loan', l.id);",
            ])),
            req("Портфель банка: корзины просрочки", "GET", "/backoffice/loans", tests=status_is(200, [
                "pm.test('Пять корзин', () => pm.expect(pm.response.json().buckets).to.have.lengthOf(5));",
            ])),
            req("Карточка кредита в банке: сверка сходится", "GET", "/backoffice/loans/{{loan}}", tests=status_is(200, [
                "pm.test('Остатки равны операциям', () => pm.expect(pm.response.json().discrepancies).to.eql([]));",
            ])),
            req("Имитация без роли аналитика → 403", "POST", "/demo/loans/{{loan}}/advance", {"months": 1, "behaviour": "MISS"},
                headers={"Authorization": "Bearer {{tokenCoffee}}"}, tests=status_is(403)),
            req("Имитация: месяц без платежа", "POST", "/demo/loans/{{loan}}/advance", {"months": 1, "behaviour": "MISS"},
                headers={"Authorization": "Bearer {{bankToken}}"}, tests=status_is(202)),
            req("Кредит: график и операции", "GET", f"/companies/{coffee}/loans/{{{{loan}}}}", tests=status_is(200)),
            req("Платёж без Idempotency-Key → 422", "POST", f"/companies/{coffee}/loans/{{{{loan}}}}/payments", {"amount": 100}, tests=status_is(422)),
            req("Платёж", "POST", f"/companies/{coffee}/loans/{{{{loan}}}}/payments", {"amount": 100},
                headers={"Idempotency-Key": "{{$guid}}"}, tests=status_is(200)),
        ],
    },
]

# 8. Сценарий продаж и остальные методы. Покрыты все методы контракта: которых нет в сценариях, добавляем сами —
# с несуществующим ID и проверкой, что сервер отвечает понятной ошибкой (не 5xx)
folders.append({
    "name": "8. Предложения банка",
    "item": [
        req("Вход менеджера", "POST", "/backoffice/login", {"login": "manager", "password": "alfa-demo"}, tests=status_is(200, ["pm.collectionVariables.set('managerToken', pm.response.json().accessToken);"])),
        req("Расчёт предложений", "POST", "/backoffice/offers/scan", {}, headers={"Authorization": "Bearer {{managerToken}}"}, tests=status_is(200)),
        req("Возможности менеджера: без PD", "GET", "/backoffice/offers", headers={"Authorization": "Bearer {{managerToken}}"}, tests=status_is(200, ["pm.test('Нет PD', () => pm.expect(pm.response.text()).to.not.include('\"pd\"'));"])),
        req("Менеджеру заявки закрыты → 403", "GET", "/backoffice/applications", headers={"Authorization": "Bearer {{managerToken}}"}, tests=status_is(403)),
    ],
})
OPENAPI = json.loads((OUT.parent / "openapi.json").read_text(encoding="utf-8"))
NO_ID = "00000000-0000-0000-0000-000000000000"


def covered(method, path):
    parts = path.split("/")
    for folder in folders:
        for item in folder["item"]:
            request = item["request"]
            url = request["url"].split("}}", 1)[-1].split("?")[0].split("/")
            if request["method"] == method and len(url) == len(parts) and all(a == b or a.startswith("{") for a, b in zip(parts, url)):
                return True
    return False


rest = []
for path, operations in OPENAPI["paths"].items():
    for method, operation in operations.items():
        if method not in ("get", "post", "put", "patch", "delete") or covered(method.upper(), path):
            continue
        short = path.removeprefix("/api/v1")
        target = re.sub(r"\{inn\}", "{{innCoffee}}", short)
        target = re.sub(r"\{no\}", "2", re.sub(r"\{(id|rid|oid|documentId)\}", NO_ID, target))
        headers = None
        if target.startswith("/backoffice/") or target.startswith("/demo/income"):
            headers = {"Authorization": "Bearer {{managerToken}}" if "/offers" in target or "/campaigns" in target else "Bearer {{bankToken}}"}
        rest.append(req(operation.get("summary", short)[:120], method.upper(), target, {} if method in ("post", "put") else None, headers=headers,
                        tests=["pm.test('Ответ понятный, не 5xx', () => pm.expect(pm.response.code).to.be.below(500));"]))
folders.append({"name": "9. Остальные методы: ошибки понятны", "item": rest})

collection = {
    "info": {
        "_postman_id": str(uuid.uuid5(uuid.NAMESPACE_URL, "alfa-vovremya")),
        "name": "Альфа Вовремя — сквозной сценарий",
        "description": "Запускайте папки по порядку (Runner). Стек: docker compose up. Первый запрос сбрасывает демо-данные. Кабинет клиента — по токену сессии компании (папка 0, POST /companies/{inn}/session с паролем clientPassword), бэк-офис — вход аналитика (analyst / alfa-demo).",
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
        {"key": "marketingToken", "value": ""},
        {"key": "managerToken", "value": ""},
        {"key": "clientPassword", "value": "alfa-demo"},
        {"key": "tokenCoffee", "value": ""},
        {"key": "tokenLogistics", "value": ""},
        {"key": "tokenRetail", "value": ""},
        {"key": "tokenFactory", "value": ""},
        {"key": "statementText", "value": ""},
        {"key": "coffeeKey", "value": ""},
    ],
    "item": folders,
}
# Health лежит вне /api/v1
collection["item"][0]["item"][0]["request"]["url"] = "{{baseUrl}}/health/ready"

OUT.write_text(json.dumps(collection, ensure_ascii=False, indent=2), encoding="utf-8")
print(f"{OUT} · запросов: {sum(len(f['item']) for f in folders)}")
