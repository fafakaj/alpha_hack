# Бэкенд «Альфа Вовремя»

.NET 10 / ASP.NET Core, модульный монолит с гексагональной архитектурой (см. [`docs/architecture.md`](../docs/architecture.md)).

## Проекты

| Проект | Что внутри | Зависимости |
|---|---|---|
| `AlfaVovremya.Domain` | Агрегат `LoanApplication` и таблица переходов статусов, value objects (`Inn` с контрольной суммой), каталог продуктов, прогноз денежного потока. Движок решений: стоп-факторы (`IStopRule`), обученная скоркарта (`Scorecard` + вшитый `scorecard.json` из `ml/train.py`, признаки — классы `IScoringFeature`), `DebtCapacity` (DSCR), `CreditPolicy` (пороги PD и DSCR, ставки), перебор контрпредложений | только BCL |
| `AlfaVovremya.Application` | Сценарии: подача заявки (идемпотентность), загрузка документов (политика файлов), оферта, подпись, решение андеррайтера, симулятор, радар, рекомендатор продуктов (`ProductRecommender`) и разбор свободного текста (`NeedParser`: LLM по JSON-схеме + правила). Порты `ILoanApplicationRepository`, `IBorrowerDataGateway`. `PipelineProcessor` — один шаг конвейера | Domain |
| `AlfaVovremya.Infrastructure` | EF Core + PostgreSQL (миграции, jsonb-снимки, xmin-блокировка), transactional outbox, `OutboxWorker` на аренде сообщений (`SKIP LOCKED` + `LockedUntil`, параллельная обработка пачки, экспоненциальный backoff, dead letter), HTTP-адаптер к внешним системам с retry/timeout/circuit breaker | Application |
| `AlfaVovremya.Api` | Minimal API `/api/v1`, OpenAPI + Scalar (`/docs`), problem+json, rate limiting, CORS, заголовки безопасности, health checks, демо-сидер | Infrastructure |
| `AlfaVovremya.MockExternal` | Имитация ЕГРЮЛ/ЕГРИП, «Прозрачного бизнеса», ГИР БО, БКИ, РКО по `seed/personas.json` + `POST /admin/faults` для имитации сбоев | — |
| `tests/*` | xUnit v3: домен (ИНН, переходы, исходы по персонам, прогноз), скоркарта (монотонность баллов, шкала PDO), DSCR и варианты контрпредложения, стоп-факторы, сценарии конвейера, устойчивость радара на 70 днях, разбор текста и рекомендатор, ИИ-слой (роутер, проверка фактов, fallback, защита истории). `Integration.Tests` — на настоящем PostgreSQL в Testcontainers: аренда outbox двумя worker-ами, подхват истёкшей аренды, xmin-конфликт, идемпотентная подача, dead letter и перезапуск, кэш частичного снимка | TestKit |

## Как заявка идёт по конвейеру

1. `POST /companies/{inn}/applications` → агрегат в статусе `SUBMITTED`. В той же транзакции в `outbox_messages` пишется сообщение «шаг для статуса SUBMITTED».
2. `OutboxWorker` берёт пачку сообщений в аренду (см. ниже) и вызывает `PipelineProcessor.AdvanceAsync` для каждого.
3. Шаги: `VALIDATION` (видим ли обороты; если нет — `NEED_INFO`) → `ENRICHMENT` (параллельный сбор из 5 источников) → `SCORING` (движок решений, см. [architecture.md §2.7](../docs/architecture.md)) → `APPROVED | COUNTER_OFFER | MANUAL_REVIEW | REJECTED`. В паспорте решения — балл, PD, грейд, DSCR, варианты, версии модели и политики.
4. Если источник недоступен, заявка остаётся на шаге, а сообщение откладывается с backoff (2, 4, 8… до 30 с). Ответы источников, которые успели прийти, сохраняются в заявке (`PartialSnapshot`): повтор запрашивает только недостающие. Полный запрос в БКИ не повторяется — каждый такой запрос виден в кредитной истории клиента.
5. После `Pipeline:MaxAttempts` попыток сообщение уходит в dead letter, а заявка — в список «требуют внимания» (`StalledAt`, `StallReason`). Клиент видит в заявке поле `delay` и запись журнала «Проверка задерживается: БКИ не отвечает. Специалист банка уже видит заявку…». Аналитик перезапускает шаг: `POST /backoffice/applications/{id}/retry` (журнал фиксирует, кто это сделал).
6. После подписи (`SIGNING`) worker симулирует выдачу → `DISBURSED`.

### Worker на аренде сообщений

```
аренда (1 SQL-команда)          шаг (без транзакции)               отметка (короткая транзакция)
UPDATE … SET LockedUntil,  ──►  внешние вызовы параллельно,  ──►  UPDATE … WHERE LockedBy = я
LockedBy, Attempts + 1          сохранение заявки с проверкой       AND Attempts = моя попытка
WHERE Id IN (SELECT …           версии (xmin)
  FOR UPDATE SKIP LOCKED)
```

- **Аренда.** Одна команда выбирает до `Pipeline:BatchSize` доступных сообщений (срок пришёл, аренды нет или она истекла), пропускает строки, которые сейчас берёт другой экземпляр (`SKIP LOCKED`), и записывает `LockedUntil = now + Pipeline:LeaseSeconds`. Попытка засчитывается при взятии: сообщение, которое роняет процесс, тоже дойдёт до dead letter.
- **Шаг.** Сообщения пачки обрабатываются параллельно, не больше `Pipeline:Concurrency` одновременно. Транзакция во время HTTP-вызовов не открыта, строки не заблокированы. Результат сохраняется короткой транзакцией с проверкой версии заявки (xmin): если заявку в это время изменил клиент или аналитик, шаг повторится на свежем состоянии.
- **Сбой экземпляра.** Если процесс упал посреди шага, после истечения аренды сообщение подхватит другой экземпляр. Сообщение помнит статус, для которого записано (`Step`): если заявка уже ушла дальше, шаг не повторяется. Опоздавший владелец не может отметить чужую аренду.
- **Пропускная способность.** За один заход — `BatchSize` сообщений, параллельно — `Concurrency`. Шаг обогащения ограничен таймаутом HTTP-клиента (8 с), остальные шаги — миллисекунды. Масштабирование — больше экземпляров worker-а (`Pipeline:RunWorker` в отдельном процессе): они делят очередь через `SKIP LOCKED`.

## Локальный запуск без Docker

Нужны .NET SDK 10.0.401 (зафиксирован в `global.json`) и PostgreSQL.

```bash
cd backend
dotnet tool restore
dotnet run --project src/AlfaVovremya.MockExternal          # :5080
dotnet run --project src/AlfaVovremya.Api                   # :8080, Swagger — /docs
dotnet test --solution AlfaVovremya.slnx                    # 149 тестов, из них 11 интеграционных (нужен Docker)
```

Строка подключения — `ConnectionStrings:Postgres` в `appsettings.json` (или переменная окружения `ConnectionStrings__Postgres`).

## Конфигурация

| Ключ | По умолчанию | Назначение |
|---|---|---|
| `ConnectionStrings:Postgres` | `Host=localhost;…` | PostgreSQL |
| `External:BaseUrl` | `http://localhost:5080/` | адрес mock-external |
| `Pipeline:RunWorker` | `true` | запускать worker в этом процессе (можно вынести в отдельный экземпляр) |
| `Pipeline:StepDelayMs` | `1200` | пауза между шагами — чтобы на демо было видно движение |
| `Pipeline:PollIntervalMs` | `500` | пауза опроса, когда очередь пуста |
| `Pipeline:MaxAttempts` | `8` | попыток шага (включая недоступность источника), затем dead letter и список «требуют внимания» (≈ 2 мин при backoff до 30 с) |
| `Pipeline:BatchSize` | `20` | сколько сообщений worker берёт в аренду за один заход |
| `Pipeline:Concurrency` | `4` | сколько сообщений пачки обрабатываются одновременно |
| `Pipeline:LeaseSeconds` | `60` | срок аренды: после него сообщение упавшего экземпляра подхватит другой |
| `Database:MigrateOnStartup` | `true` | применять миграции при старте |
| `Demo:Seed` | `true` | положить в очередь бэк-офиса демо-заявку завода |
| `Demo:AllowReset` | `false` | разрешить `POST /demo/reset` (в compose включено для демо-стенда) |
| `Ai:BaseUrl` / `Ai:Model` | `localhost:11434` / `qwen3:4b-instruct` | локальная LLM (Ollama); пусто — режим правил |
| `Cors:Origins` | `localhost:5173`, `localhost:3000` | разрешённые источники |

## Миграции

```bash
dotnet ef migrations add <Name> -p src/AlfaVovremya.Infrastructure -s src/AlfaVovremya.Api -o Persistence/Migrations
```

## Что упрощено (и где это учтено)

- **Вход и роли отключены** по решению команды. Действующее лицо передаётся заголовком `X-Demo-User` (URL-кодированным), поэтому в журнале его можно подделать. Проверка владельца уже есть: заявка адресуется через `/companies/{inn}/applications/{id}`, чужая — 404. Целевая схема — OIDC: ИНН берётся из токена, а не из пути (см. architecture.md §3).
- **Подпись без step-up**: в целевом решении это повторное подтверждение в кабинете.
- **Файлы**: хранятся только метаданные, содержимое проверяется и не сохраняется. Целевое хранилище — MinIO/S3 и антивирус.
- **Аудит**: история переходов есть в `application_history`, hash-chain запланирован.
