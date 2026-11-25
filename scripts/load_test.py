"""Нагрузочный прогон конвейера заявок. Только стандартная библиотека Python 3.11+.

200 компаний-клонов кофейни (ИП, овердрафт), магазина (ИП, клиент другого банка — нужна выписка) и логистики
(ООО, кредит на развитие) подают заявки по 20 параллельно. Скрипт ждёт, пока все заявки выйдут из конвейера,
и проверяет: ни одной заявки в dead letter, ни одного дубля, все дошли до финального статуса.
Время до решения и пропускная способность считаются по журналу заявки (время сервера), а не по опросу клиента.

Шаги (отдельный стенд, не демо-стенд: в БД остаются 200 синтетических заявок):
  python scripts/load_test.py seed                      # scripts/load/personas.load.json: 5 демо-персон + 200 клонов
  COMPOSE_SUBNET=172.31.252.0/24 WEB_PROXY_IP=172.31.252.250 WEB_PORT=3100 API_PORT=8100 \
    docker compose -p alfa-c3 -f docker-compose.yml -f scripts/load/compose.load.yml up -d --build
  python scripts/load_test.py run http://127.0.0.1:8100 --reset [--count 200] [--parallel 20]
  docker compose -p alfa-c3 down -v

Rate limit: отправка заявок — 20 в минуту с одного IP. 200 разных компаний — это 200 разных клиентов, поэтому
скрипт идёт в API напрямую и передаёт каждому клиенту свой X-Forwarded-For. Если лимит всё же сработал (429),
скрипт ждёт Retry-After и повторяет.

Доверенные прокси. Обычный стенд верит X-Forwarded-For только от nginx (WEB_PROXY_IP), нагрузочный — ещё и от своей
подсети (scripts/load/compose.load.yml): запрос с хоста на порт API (только 127.0.0.1) приходит с адреса шлюза этой
сети. Подсеть у нагрузочного стенда своя: compose-сеть с явной подсетью не создаётся, если такая уже есть у демо-стенда.
"""

import argparse
import copy
import json
import os
import pathlib
import re
import statistics
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime

ROOT = pathlib.Path(__file__).resolve().parent.parent
SEED = ROOT / "seed" / "personas.json"
LOAD_SEED = ROOT / "scripts" / "load" / "personas.load.json"
CONSENTS = {"creditBureau": True, "personalData": True, "taxData": True}
# Образец → заявка, как в демо-сюжетах (frontend/src/domain/personas.ts)
TEMPLATES = {
    "coffee": {"product": "OVERDRAFT", "amount": 500_000, "termMonths": 12, "purpose": "Кассовый разрыв"},
    "retail": {"product": "EXPRESS", "amount": 1_000_000, "termMonths": 24, "purpose": "Закупка товара"},
    "logistics": {"product": "GROWTH", "amount": 25_000_000, "termMonths": 36, "purpose": "Покупка транспорта"},
}
DECIDED = {"APPROVED", "COUNTER_OFFER", "REJECTED", "MANUAL_REVIEW"}
K10 = [2, 4, 10, 3, 5, 9, 4, 6, 8]
K11 = [7, 2, 4, 10, 3, 5, 9, 4, 6, 8]
K12 = [3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8]


def control(digits, weights):
    return str(sum(int(d) * w for d, w in zip(digits, weights)) % 11 % 10)


def inn_for(template, n):
    """Синтетический ИНН с верной контрольной суммой: ИП — 12 цифр, ООО — 10. Регион 99 — не пересекается с демо."""
    if template == "logistics":
        base = f"99{n:07d}"
        return base + control(base, K10)
    base = f"99{1 if template == 'coffee' else 2}{n:07d}"
    base += control(base, K11)
    return base + control(base, K12)


def companies(count):
    names = list(TEMPLATES)
    return [(names[i % len(names)], inn_for(names[i % len(names)], i)) for i in range(count)]


def seed(args):
    personas = json.loads(SEED.read_text(encoding="utf-8"))
    by_id = {p["id"]: p for p in personas}
    for i, (template, inn) in enumerate(companies(args.count)):
        clone = copy.deepcopy(by_id[template])
        clone["id"] = f"{template}-load-{i}"
        clone["shortName"] += f" №{i}"
        clone["company"]["inn"] = inn
        clone["company"]["ogrn"] = str(int(clone["company"]["ogrn"]) + 1000 + i)
        clone["company"]["name"] += f" (нагрузка {i})"
        personas.append(clone)
    LOAD_SEED.write_text(json.dumps(personas, ensure_ascii=False), encoding="utf-8")
    print(f"{LOAD_SEED.relative_to(ROOT)}: {len(personas)} персон, из них {args.count} для нагрузки")


class Api:
    def __init__(self, base):
        self.base = base.rstrip("/") + "/api/v1"
        self.rate_limited = 0
        self.lock = threading.Lock()
        self.tokens = {}  # токен кабинета по ИНН: POST /companies/{inn}/session с паролем демо-компаний
        self.password = os.environ.get("CLIENT_DEMO_PASSWORD", "alfa-demo")

    def token(self, inn, headers):
        with self.lock:
            if inn in self.tokens:
                return self.tokens[inn]
        forwarded = {k: v for k, v in (headers or {}).items() if k == "X-Forwarded-For"}
        status, body, _ = self.call("POST", f"/companies/{inn}/session", {"password": self.password}, headers=forwarded)
        assert status == 200, (inn, status, body)
        with self.lock:
            self.tokens[inn] = body["accessToken"]
        return body["accessToken"]

    def call(self, method, path, body=None, headers=None, raw=None, content_type="application/json"):
        # Методы кабинета компании — с токеном её сессии
        company = re.match(r"/companies/(\d+)(/|$)", path)
        if company and not path.endswith("/session") and "Authorization" not in (headers or {}):
            headers = {**(headers or {}), "Authorization": f"Bearer {self.token(company.group(1), headers)}"}
        data = raw if raw is not None else (json.dumps(body).encode("utf-8") if body is not None else None)
        while True:
            req = urllib.request.Request(self.base + path, data=data, method=method)
            if data is not None:
                req.add_header("Content-Type", content_type)
            for k, v in (headers or {}).items():
                req.add_header(k, v)
            started = time.perf_counter()
            try:
                with urllib.request.urlopen(req, timeout=60) as resp:
                    text = resp.read().decode("utf-8")
                    return resp.status, (json.loads(text) if text else None), time.perf_counter() - started
            except urllib.error.HTTPError as e:
                text = e.read().decode("utf-8")
                if e.code == 429:
                    with self.lock:
                        self.rate_limited += 1
                    time.sleep(int(e.headers.get("Retry-After", "5")))
                    continue
                return e.code, (json.loads(text) if text else None), time.perf_counter() - started


def client_headers(i, key=None):
    # Свой «клиент» на компанию: адрес 10.77.x.y (см. docstring про rate limit)
    headers = {"X-Forwarded-For": f"10.77.{i // 250}.{i % 250 + 1}", "X-Demo-User": urllib.parse.quote("Нагрузка")}
    if key:
        headers["Idempotency-Key"] = key
    return headers


def submit(api, i, template, inn):
    body = {**TEMPLATES[template], "collateral": False, "umbrella": False, "consents": CONSENTS, "source": "MANUAL"}
    key = f"load-{uuid.uuid4()}"
    path = f"/companies/{inn}/applications"
    if i % 10 == 0:
        # Каждый десятый клиент «дважды нажал кнопку»: два одновременных запроса с одним ключом
        with ThreadPoolExecutor(2) as pair:
            results = list(pair.map(lambda _: api.call("POST", path, body, client_headers(i, key)), range(2)))
    else:
        results = [api.call("POST", path, body, client_headers(i, key))]
    for status, app, _ in results:
        assert status in (200, 201), (inn, status, app)
    ids = {app["id"] for _, app, _ in results}
    assert len(ids) == 1, f"{inn}: повтор с тем же Idempotency-Key создал дубль {ids}"
    return {"i": i, "template": template, "inn": inn, "id": results[0][1]["id"], "submit_s": results[0][2], "uploaded": False}


def statement_upload(api, item):
    request = urllib.request.Request(f"{api.base}/companies/{item['inn']}/demo-statement", headers={"Authorization": f"Bearer {api.token(item['inn'], client_headers(item['i']))}"})
    with urllib.request.urlopen(request, timeout=60) as resp:
        statement = resp.read()
    boundary = uuid.uuid4().hex
    body = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"kind\"\r\n\r\nBANK_STATEMENT\r\n"
            f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"kl_to_1c.txt\"\r\n"
            f"Content-Type: text/plain\r\n\r\n").encode() + statement + f"\r\n--{boundary}--\r\n".encode()
    status, app, _ = api.call("POST", f"/companies/{item['inn']}/applications/{item['id']}/documents",
                              raw=body, content_type=f"multipart/form-data; boundary={boundary}", headers=client_headers(item["i"]))
    assert status == 200, (item["inn"], status, app)


def check(api, item):
    """Клиент смотрит заявку, как экран трекера; на NEED_INFO сразу загружает выписку 1С. Решение — заявка, иначе None."""
    status, app, _ = api.call("GET", f"/companies/{item['inn']}/applications/{item['id']}", headers=client_headers(item["i"]))
    assert status == 200, (item["inn"], status)
    item["last"] = app["status"]
    if app["status"] in DECIDED:
        return app
    if app["status"] == "NEED_INFO" and not item["uploaded"]:
        statement_upload(api, item)
        item["uploaded"] = True
    return None


def wait_all(api, pool, items, timeout):
    """Раунд раз в секунду: все ещё не решённые заявки опрашиваются параллельно."""
    decided, pending = {}, items
    deadline = time.time() + timeout
    while pending and time.time() < deadline:
        round_started = time.time()
        for item, app in zip(pending, pool.map(lambda item: check(api, item), pending)):
            if app:
                decided[item["id"]] = app
        pending = [item for item in pending if item["id"] not in decided]
        time.sleep(max(0.0, 1 - (time.time() - round_started)))
    assert not pending, f"за {timeout} с не вышли из конвейера: {[(i['inn'], i['last']) for i in pending]}"
    return [decided[item["id"]] for item in items]


def at(event):
    return datetime.fromisoformat(event["at"].replace("Z", "+00:00"))


def pipeline_seconds(app):
    """От отправки до решения по журналу сервера, без времени, когда заявка ждала выписку от клиента (NEED_INFO)."""
    history = sorted(app["history"], key=at)
    submitted = next(at(h) for h in history if h["to"] == "SUBMITTED")
    decided = next(at(h) for h in history if h["to"] in DECIDED)
    waiting = 0.0
    for current, following in zip(history, history[1:]):
        if current["to"] == "NEED_INFO":
            waiting += (at(following) - at(current)).total_seconds()
    return (decided - submitted).total_seconds() - waiting, submitted, decided


def percentile(values, p):
    ordered = sorted(values)
    return ordered[min(len(ordered) - 1, max(0, round(p / 100 * len(ordered) + 0.5) - 1))]


def run(args):
    api = Api(args.base)
    if args.reset:
        # Сброс — под ролью сотрудника банка (J11-R6)
        login = {"login": os.environ.get("UNDERWRITER_LOGIN", "analyst"), "password": os.environ.get("UNDERWRITER_PASSWORD", "alfa-demo")}
        _, staff, _ = api.call("POST", "/backoffice/login", login)
        status, _, _ = api.call("POST", "/demo/reset", headers={"Authorization": f"Bearer {staff['accessToken']}"})
        assert status in (200, 204), f"сброс стенда: {status} (нужен Demo__AllowReset=true)"
    targets = companies(args.count)
    started = time.time()
    with ThreadPoolExecutor(args.parallel) as pool:
        items = list(pool.map(lambda t: submit(api, t[0], *t[1]), enumerate(targets)))
        submitted_in = time.time() - started
        apps = wait_all(api, pool, items, args.timeout)
        # Ни одного дубля: у каждой компании ровно одна заявка
        per_company = list(pool.map(lambda item: api.call("GET", f"/companies/{item['inn']}/applications", headers=client_headers(item["i"]))[1], items))
    wall = time.time() - started

    duplicates = [item["inn"] for item, listed in zip(items, per_company) if len(listed) != 1]
    token = api.call("POST", "/backoffice/login", {"login": args.login, "password": args.password})[1]["accessToken"]
    _, stalled, _ = api.call("GET", "/backoffice/applications/attention", headers={"Authorization": f"Bearer {token}"})
    delayed = [a["number"] for a in apps if a.get("delay")]

    timings = [pipeline_seconds(a) for a in apps]
    seconds = [t[0] for t in timings]
    first_submit = min(t[1] for t in timings)
    last_decision = max(t[2] for t in timings)
    span = (last_decision - first_submit).total_seconds()
    submits = [item["submit_s"] for item in items]
    outcomes = {}
    for item, app in zip(items, apps):
        outcomes.setdefault(item["template"], {}).setdefault(app["status"], 0)
        outcomes[item["template"]][app["status"]] += 1

    result = {
        "date": datetime.now().astimezone().isoformat(timespec="minutes"),
        "applications": len(apps),
        "parallel": args.parallel,
        "statement_uploads": sum(item["uploaded"] for item in items),
        "idempotent_doubles": sum(1 for item in items if item["i"] % 10 == 0),
        "submit_p50_ms": round(statistics.median(submits) * 1000),
        "submit_p95_ms": round(percentile(submits, 95) * 1000),
        "submitted_in_s": round(submitted_in, 1),
        "decision_p50_s": round(statistics.median(seconds), 2),
        "decision_p95_s": round(percentile(seconds, 95), 2),
        "decision_max_s": round(max(seconds), 2),
        "pipeline_span_s": round(span, 1),
        "throughput_per_min": round(len(apps) / span * 60),
        "wall_s": round(wall, 1),
        "outcomes": outcomes,
        "dead_letter": len(stalled),
        "delayed": delayed,
        "duplicates": duplicates,
        "rate_limited_429": api.rate_limited,
    }
    print(json.dumps(result, ensure_ascii=False, indent=1))
    if args.out:
        pathlib.Path(args.out).write_text(json.dumps(result, ensure_ascii=False, indent=1), encoding="utf-8")
    assert not stalled and not delayed, f"в dead letter: {[a['number'] for a in stalled]}, задержаны: {delayed}"
    assert not duplicates, f"дубли заявок у компаний {duplicates}"
    print(f"OK: {len(apps)} заявок вышли из конвейера, dead letter — 0, дублей — 0")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    s = sub.add_parser("seed", help="персоны для mock-external: демо + клоны для нагрузки")
    s.add_argument("--count", type=int, default=200)
    r = sub.add_parser("run", help="нагрузочный прогон против API")
    r.add_argument("base", nargs="?", default="http://127.0.0.1:8100")
    r.add_argument("--count", type=int, default=200)
    r.add_argument("--parallel", type=int, default=20)
    r.add_argument("--timeout", type=int, default=600, help="сколько секунд ждать, пока все заявки выйдут из конвейера")
    r.add_argument("--login", default="analyst")
    r.add_argument("--password", default="alfa-demo")
    r.add_argument("--out", help="сохранить итог в JSON")
    r.add_argument("--reset", action="store_true", help="перед прогоном сбросить данные стенда (POST /demo/reset)")
    args = parser.parse_args()
    {"seed": seed, "run": run}[args.command](args)


if __name__ == "__main__":
    sys.exit(main())
