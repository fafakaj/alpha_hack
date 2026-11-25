# E2E

Каждый тест создаёт **свою** компанию, ничего не сбрасывает и не зависит от порядка. Имя: `test_<роль>_<действие>_<условие>_<результат>`.

```bash
python3 -m venv .venv && .venv/bin/pip install -r tests/e2e/requirements.txt && .venv/bin/playwright install chromium
RATE_SUBMISSIONS=2000 RATE_LOGIN=500 docker compose up -d --build --wait
.venv/bin/pytest tests/e2e -n 4 -m "not chaos"        # случайный порядок, четыре потока
.venv/bin/pytest tests/e2e -m chaos                    # останавливает контейнеры стенда
```

`API_URL`, `WEB_URL`, `BANK_WEB_URL` — другой адрес; `COMPOSE_PROJECT` — проект для `chaos`. Лимиты подачи и входа для прогона выше: все потоки идут с одного адреса. При падении рядом с отчётом — `artifacts/`: запросы теста с `X-Request-Id` (по нему находятся логи и трасса), снимок и трасса браузера.

`test_gateways.py` проверяет входы банка (J11): матрицу путей, сети, журналы. Нужен доступ к `docker`.

| Шаг удалённого `e2e_smoke.py` | Тесты |
|---|---|
| Кофейня: радар → выдача, идемпотентность | `test_client.py`: `…radar_offer…`, `…repeats_submit…`, `…second_overdraft…` |
| Розница: выписка | `test_client.py`: `…statement…`, `…pdf_statement…` |
| Подбор | `test_client.py`: `…recommendation…` |
| Логистика: сбой БКИ | `test_client.py`: `…bureau_down…` |
| Стройка: отказ | `test_client.py`: `…young_business…` |
| Залог | `test_client.py`: `…collateral…` |
| Бэк-офис | `test_bank.py` |
| Четыре глаза | `test_bank.py`: `…four_eyes…` |
| Негативные | `test_security.py` |
| Кредит после выдачи | `test_lending.py` |
| Агент | `test_agent.py`: границы ролей, черновик, проверки, возврат, полный путь `…from_access_request_to_commission…` |
| Контракт | `test_contract.py` |
