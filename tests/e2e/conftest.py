"""Изоляция: у каждого теста своя компания (уникальный верный ИНН) и свой вход. Общие — только токены сотрудников банка, они ничего не меняют."""
import functools
import hashlib
import json
import os
import pathlib
import random
import time
import uuid

import pytest
import requests

API = os.environ.get("API_URL", "http://localhost:8088").rstrip("/") + "/api/v1"
WEB = os.environ.get("WEB_URL", "http://localhost:3000").rstrip("/")
BANK_WEB = os.environ.get("BANK_URL", "http://localhost:3001").rstrip("/")
PASSWORD = "e2e-password-2026"
CONSENTS = {"creditBureau": True, "personalData": True, "taxData": True}
ARTIFACTS = pathlib.Path(__file__).parent / "artifacts"
DECIDED = {"APPROVED", "COUNTER_OFFER", "REJECTED", "MANUAL_REVIEW"}


def _control(digits, weights):
    return str(sum(int(d) * w for d, w in zip(digits, weights)) % 11 % 10)


def new_inn(individual):
    while True:
        inn = _random_inn(individual)
        # Контрольная группа предложений (10% по хешу ИНН): ей ничего не показываем — тест продаж был бы случайным
        if int.from_bytes(hashlib.sha256(inn.encode()).digest()[:4], "little") % 100 >= 10:
            return inn


def _random_inn(individual):
    """Регион 98: с демо-компаниями и нагрузкой не пересекается. Случайный — чтобы два прогона на одной базе не встретились."""
    if not individual:
        base = f"98{random.SystemRandom().randrange(10**7):07d}"
        return base + _control(base, [2, 4, 10, 3, 5, 9, 4, 6, 8])
    base = f"98{random.SystemRandom().randrange(10**8):08d}"
    base += _control(base, [7, 2, 4, 10, 3, 5, 9, 4, 6, 8])
    return base + _control(base, [3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8])


class Http:
    """Запросы теста с журналом: при падении видно, что и в каком порядке отправили."""

    def __init__(self, log, token=None):
        self.log, self.token = log, token

    def call(self, method, path, body=None, expect=None, headers=None, files=None, data=None):
        request_id = uuid.uuid4().hex
        span_id = uuid.uuid4().hex[:16]
        h = {"X-Request-Id": request_id, "traceparent": f"00-{request_id}-{span_id}-01", **({"Authorization": f"Bearer {self.token}"} if self.token else {}), **(headers or {})}
        r = requests.request(method, API + path, json=body if files is None and data is None else None, data=data, files=files, headers=h, timeout=60)
        try:
            out = r.json() if r.text else None
        except ValueError:
            out = r.text
        # Для входа и регистрации достаточно статуса и идентификатора запроса.
        auth = path.endswith(("/login", "/registration", "/session"))
        self.log.append({"method": method, "path": path, "body": None if auth else body,
                         "status": r.status_code, "requestId": r.headers.get("X-Request-Id", request_id), "traceId": r.headers.get("X-Request-Id", request_id), "answer": None if auth else out})
        if expect is not None:
            details = "" if auth else str(out)[:400]
            assert r.status_code == expect, f"{method} {path}: {r.status_code}, ждали {expect}: {details}"
        return out if expect is not None else (r.status_code, out)

    def get(self, path, expect=200, **kw):
        return self.call("GET", path, expect=expect, **kw)

    def post(self, path, body=None, expect=200, **kw):
        return self.call("POST", path, body, expect=expect, **kw)


def wait_until(get, ready, what, timeout=45):
    """Ждём условие, а не время."""
    deadline = time.time() + timeout
    while True:
        value = get()
        if ready(value):
            return value
        assert time.time() < deadline, f"не дождались: {what}; последнее: {str(value)[:300]}"
        time.sleep(0.3)


class Company(Http):
    def __init__(self, log, template, analyst_token=None):
        super().__init__(log)
        self.inn = new_inn(template in ("coffee", "retail"))
        self.base = f"/companies/{self.inn}"
        Http(log, analyst_token or staff_token("analyst")).post("/demo/companies", {"inn": self.inn, "template": template}, expect=204)
        self.token = self.post(f"{self.base}/registration", {"password": PASSWORD})["accessToken"]

    def submit(self, product, amount, term, purpose="Цель", expect=201, key=None, **extra):
        body = {"product": product, "amount": amount, "termMonths": term, "purpose": purpose, "collateral": False, "umbrella": False, "consents": CONSENTS, "source": "MANUAL", **extra}
        return self.post(f"{self.base}/applications", body, expect=expect, headers={"Idempotency-Key": key} if key else None)

    def application(self, app):
        return self.get(f"{self.base}/applications/{app['id']}")

    def wait(self, app, *statuses, timeout=45):
        return wait_until(lambda: self.application(app), lambda a: a["status"] in statuses, f"статус {statuses}", timeout)

    def decided(self, app):
        return self.wait(app, *DECIDED)

    def accept_and_sign(self, app):
        self.post(f"{self.base}/applications/{app['id']}/offer/accept")
        self.post(f"{self.base}/applications/{app['id']}/sign")
        return self.wait(app, "DISBURSED")

    def loan(self, app):
        found = next(l for l in self.get(f"{self.base}/loans") if l["applicationId"] == app["id"])
        return self.get(f"{self.base}/loans/{found['id']}")

    def issued(self, product="EXPRESS", amount=800_000, term=24, **extra):
        app = self.decided(self.submit(product, amount, term, **extra))
        assert app["status"] == "APPROVED", app["status"]
        self.accept_and_sign(app)
        return self.loan(app)["loan"]

    def pay(self, loan, amount, key=None, expect=200):
        return self.post(f"{self.base}/loans/{loan['id']}/payments", {"amount": amount}, expect=expect, headers={"Idempotency-Key": key or uuid.uuid4().hex})


class Bank(Http):
    def decide(self, app, verdict, expect=200, **terms):
        return self.post(f"/backoffice/applications/{app['id']}/decision", {"verdict": verdict, "comment": "e2e", **terms}, expect=expect)

    def advance(self, loan, behaviour, **step):
        until = self.post(f"/demo/loans/{loan['id']}/advance", {**step, "behaviour": behaviour}, expect=202)["until"]
        return wait_until(lambda: self.get(f"/backoffice/loans/{loan['id']}")["details"]["loan"], lambda l: l["businessDate"] >= until or l["status"] == "CLOSED", f"дата {until}")


@pytest.fixture
def log(request):
    entries = []
    yield entries
    if getattr(request.node, "failed", False):
        ARTIFACTS.mkdir(exist_ok=True)
        (ARTIFACTS / f"{request.node.name}.json").write_text(json.dumps(entries, ensure_ascii=False, indent=1))


@pytest.hookimpl(hookwrapper=True)
def pytest_runtest_makereport(item, call):
    report = (yield).get_result()
    if report.failed:
        item.failed = True


@pytest.fixture
def make(log, staff_session):
    """make("coffee") — компания теста по образцу демо-персоны."""
    return lambda template="coffee": Company(log, template, staff_session("analyst"))


@pytest.fixture
def coffee(make):
    return make("coffee")


@pytest.fixture
def anonymous(log):
    return Http(log)


def as_staff(page, login):
    page.goto(f"{BANK_WEB}/backoffice")
    page.locator("form input:not([type=checkbox]):not([type=password])").first.fill(login)
    page.locator("input[type=password]").fill("alfa-demo")
    page.locator("form button[type=submit]").click()
    # Дальше тест может открыть другой адрес: без ожидания переход обрывает ответ входа
    page.locator("input[type=password]").wait_for(state="detached")


def staff_token(name):
    return Http([]).post("/backoffice/login", {"login": name, "password": "alfa-demo"})["accessToken"]


@pytest.fixture(scope="session")
def staff_session():
    return functools.lru_cache(maxsize=8)(staff_token)


@pytest.fixture
def staff(log, staff_session):
    def login(name):
        return Bank(log, staff_session(name))

    return login


@pytest.fixture
def analyst(staff):
    return staff("analyst")


@pytest.fixture
def manager(staff):
    return staff("manager")


@pytest.fixture
def page(request):
    from playwright.sync_api import sync_playwright

    with sync_playwright() as p:
        browser = p.chromium.launch(executable_path=os.environ.get("CHROMIUM_BIN"))
        context = browser.new_context(locale="ru-RU", viewport={"width": 1440, "height": 900}, reduced_motion="reduce")
        context.tracing.start(screenshots=True, snapshots=True)
        page = context.new_page()
        page.set_default_timeout(20_000)
        yield page
        if getattr(request.node, "failed", False):
            ARTIFACTS.mkdir(exist_ok=True)
            page.screenshot(path=str(ARTIFACTS / f"{request.node.name}.png"), full_page=True)
            context.tracing.stop(path=str(ARTIFACTS / f"{request.node.name}.zip"))
        browser.close()
