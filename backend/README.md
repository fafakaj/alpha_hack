# Бэкенд «Альфа Вовремя»

.NET 10 / ASP.NET Core, модульный монолит с гексагональной архитектурой (см. [`docs/architecture.md`](../docs/architecture.md)).

## Проекты

| Проект | Что внутри | Зависимости |
|---|---|---|
| `AlfaVovremya.Domain` | Агрегат `LoanApplication` и таблица переходов статусов, value objects (`Inn` с контрольной суммой), каталог продуктов, прогноз денежного потока. Движок решений: стоп-факторы (`IStopRule`), обученная скоркарта (`Scorecard` + вшитый `scorecard.json` из `ml/train.py`, признаки — классы `IScoringFeature`), `DebtCapacity` (DSCR), `CreditPolicy` (пороги PD и DSCR, ставки), перебор контрпредложений | только BCL |
| `AlfaVovremya.Application` | Сценарии: подача заявки (идемпотентность), загрузка документов (политика файлов), оферта, подпись, решение андеррайтера, симулятор, радар, рекомендатор продуктов (`ProductRecommender`) и разбор свободного текста (`NeedParser`: LLM по JSON-схеме + правила). Порты `ILoanApplicationRepository`, `IBorrowerDataGateway`. `PipelineProcessor` — один шаг конвейера | Domain |
| `AlfaVovremya.Infrastructure` | EF Core + PostgreSQL (миграции, jsonb-снимки, xmin-блокировка), transactional outbox, `OutboxWorker` (`FOR UPDATE SKIP LOCKED`, экспоненциальный backoff, dead letter), HTTP-адаптер к внешним системам с retry/timeout/circuit breaker | Application |
| `AlfaVovremya.Api` | Minimal API `/api/v1`, OpenAPI + Scalar (`/docs`), problem+json, rate limiting, CORS, заголовки безопасности, health checks, демо-сидер | Infrastructure |
| `AlfaVovremya.MockExternal` | Имитация ЕГРЮЛ/ЕГРИП, «Прозрачного бизнеса», ГИР БО, БКИ, РКО по `seed/personas.json` + `POST /admin/faults` для имитации сбоев | — |
| `tests/*` | xUnit v3: домен (ИНН, переходы, исходы по персонам, прогноз), скоркарта (монотонность баллов, шкала PDO), DSCR и варианты контрпредложения, стоп-факторы, сценарии конвейера, устойчивость радара на 70 днях, разбор текста и рекомендатор, ИИ-слой (роутер, проверка фактов, fallback, защита истории) | TestKit |

## Как заявка идёт по конвейеру

1. `POST /companies/{inn}/applications` → агрегат в статусе `SUBMITTED`. В той же транзакции в `outbox_messages` пишется сообщение «следующий шаг».
2. `OutboxWorker` забирает сообщение (`FOR UPDATE SKIP LOCKED`, поэтому несколько экземпляров не возьмут одно и то же) и вызывает `PipelineProcessor.AdvanceAsync`.
3. Шаги: `VALIDATION` (видим ли обороты; если нет — `NEED_INFO`) → `ENRICHMENT` (параллельный сбор из 5 источников) → `SCORING` (движок решений, см. [architecture.md §2.7](../docs/architecture.md)) → `APPROVED | COUNTER_OFFER | MANUAL_REVIEW | REJECTED`. В паспорте решения — балл, PD, грейд, DSCR, варианты, версии модели и политики.
4. Если источник недоступен, заявка остаётся в `ENRICHMENT`, а сообщение откладывается с backoff (2, 4, 8… до 30 с). Заявка не теряется и не падает.
5. После подписи (`SIGNING`) worker симулирует выдачу → `DISBURSED`.

## Локальный запуск без Docker

Нужны .NET SDK 10.0.401 (зафиксирован в `global.json`) и PostgreSQL.

```bash
cd backend
dotnet tool restore
dotnet run --project src/AlfaVovremya.MockExternal          # :5080
dotnet run --project src/AlfaVovremya.Api                   # :8080, Swagger — /docs
dotnet test --solution AlfaVovremya.slnx                    # 98 тестов
```

Строка подключения — `ConnectionStrings:Postgres` в `appsettings.json` (или переменная окружения `ConnectionStrings__Postgres`).

## Конфигурация

| Ключ | По умолчанию | Назначение |
|---|---|---|
| `ConnectionStrings:Postgres` | `Host=localhost;…` | PostgreSQL |
| `External:BaseUrl` | `http://localhost:5080/` | адрес mock-external |
| `Pipeline:RunWorker` | `true` | запускать worker в этом процессе (можно вынести в отдельный экземпляр) |
| `Pipeline:StepDelayMs` | `1200` | пауза между шагами — чтобы на демо было видно движение |
| `Pipeline:MaxAttempts` | `8` | после этого сообщение уходит в dead letter |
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
- **Повторы при сбое источника не ограничены по времени**: заявка ждёт в ENRICHMENT с backoff до 30 с, dead letter срабатывает только для ошибок шага. Эскалация к аналитику по таймауту — в планах.
- **Подпись без step-up**: в целевом решении это повторное подтверждение в кабинете.
- **Файлы**: хранятся только метаданные, содержимое проверяется и не сохраняется. Целевое хранилище — MinIO/S3 и антивирус.
- **Аудит**: история переходов есть в `application_history`, hash-chain запланирован.
