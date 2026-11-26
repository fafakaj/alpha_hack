# E2E

Каждый тест создаёт **свою** компанию, ничего не сбрасывает и не зависит от порядка. Имя: `test_<роль>_<действие>_<условие>_<результат>`.

```bash
python3 -m venv .venv && .venv/bin/pip install -r tests/e2e/requirements.txt && .venv/bin/playwright install chromium
export COMPOSE_PROJECT_NAME=alfa-e2e
export COMPOSE_PROJECT="$COMPOSE_PROJECT_NAME"
DEMO_ALLOW_RESET=true DEMO_ALLOW_TIME_TRAVEL=true RATE_SUBMISSIONS=2000 RATE_LOGIN=500 docker compose up -d --build --wait
.venv/bin/pytest tests/e2e -n 4 -m "not chaos"        # случайный порядок, четыре потока
.venv/bin/pytest tests/e2e -m chaos  # останавливает контейнеры выбранного стенда
```

`API_URL` и `WEB_URL` задают адреса стенда. `COMPOSE_PROJECT` указывает изолированный проект для проверок сети и остановки контейнеров. Лимиты подачи и входа для прогона выше, поскольку все потоки идут с одного адреса. При падении в каталоге `artifacts/` сохраняются запросы теста с `X-Request-Id`, снимок экрана и трасса браузера.

| Старый шаг `e2e_smoke.py` | Новые тесты |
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
| Агент | `test_agent.py` — вход, передача проверенного черновика, отзыв доступа и отдельный путь до выдачи и начисления |
| Контракт | `test_contract.py` |
