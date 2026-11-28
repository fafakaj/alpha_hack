# Архитектура, модель, безопасность, айдентика

> Состояние на 29.11.2026, финал: агентский канал и агентский договор — раздел 2.8, ИИ-ассистент клиента и возврат 0,5% — раздел 2.9. План работ — [final-plan.md](final-plan.md).
> **Как читать.** Документ описывает то, что есть в коде. Исключения помечены: таблица «Целевая архитектура пилота» в разделе 1 и колонка «Целевая мера» в разделе 3. Что было неверно в версии v3.0 — [v3-errata.md](v3-errata.md).
> Имена, пути, маршруты, статусы, таблицы и контейнеры сверяет с кодом `scripts/docs_check.py`, числа вписывает `scripts/docs_facts.py`; оба работают в CI.

### Реализовано в прототипе

| Слой | Что есть | Где |
|---|---|---|
| Фронт | React 18 + TS + `@alfalab/core-components`; лендинг, вход в одну из пяти демо-компаний, кабинет, бэк-офис, ИИ-ассистент. Живой трекер заявки с фактами из каждого источника, лента с анимированной перестройкой под клиента, воронка конвейера в бэк-офисе, форма условий андеррайтера и вторая подпись, «Требуют внимания» с перезапуском шага, экраны «Метрики пилота» (доля без человека, время до решения, конверсия радара, PSI) и «Лента клиентов» для маркетинга; анимации учитывают `prefers-reduced-motion` | `frontend/` |
| API | ASP.NET Core 10 Minimal API, OpenAPI + Scalar, problem+json, rate limit (X-Forwarded-For только от адреса nginx), CORS, заголовки безопасности, health checks, проверка владельца заявки. **Бэк-офис — вход сотрудника** (bearer-токен, роли underwriter и marketing), автор решения в журнале — из токена | `backend/src/AlfaVovremya.Api` |
| Домен | Агрегат заявки с таблицей переходов, ИНН с контрольной суммой, прогноз денежного потока. Движок решений по слоям (§2.7): стоп-факторы (в т. ч. банкротство, приостановка счетов, ФССП) → **обученная скоркарта** (балл, PD, грейд) → **DSCR** по меньшему из потоков (отраслевая маржа ФНС и фактический поток счёта или разобранной выписки 1С/CSV) с учётом собственных обязательств клиента в банке → кредитная политика продукта (ставка и авторешение по ожидаемым потерям PD × LGD, лимит на клиента, LTV залога, один овердрафт на клиента) → контрпредложение перебором сетки «сумма × срок × поручительство». Решения аналитика от 50 млн ₽ — две подписи | `backend/src/AlfaVovremya.Domain` |
| ML | Генератор синтетики с известными «истинными» коэффициентами, монотонный WoE-биннинг, логрегрессия, шкала PDO. Gini вне времени 0,50 (потолок 0,57), PSI 0,008, калибровка вне времени с тестом Хосмера–Лемешова и биномиальным тестом по грейдам и хвостам (2+ просрочки, нет кредитной истории), совпадение баллов .NET и Python на 300 контрольных заявках. Та же методика проверена на 700 тыс. реальных кредитов SBA 7(a): утечки найдены и исключены, бустинг не лучше скоркарты, кризис 2008 года показывает необходимость мониторинга PSI | `ml/`, отчёты [`ml/report.md`](../ml/report.md), [`ml/sba_report.md`](../ml/sba_report.md) |
| Агентский канал | Кабинет `/agent/`, агентский договор с банком (ИП на УСН «Доходы»), доступы, задачи, заявки, фоновые предпроверки, уведомления и вознаграждение. Клиент подтверждает редакцию и даёт согласия. Агент отдельно подтверждает предложенные ИИ действия. Раздел бэк-офиса «Агенты» показывает договоры и начисления | `Domain/Agents`, `Application/Agents`, `Application/Notifications`, [руководство](agents.md) |
| ИИ-ассистент клиента | Вкладка «ИИ-ассистент»: разбирает сообщение и выписку, задаёт вопросы и собирает досье, отправляет клиент сам. Тему и длину сообщения проверяют правила до модели. После выдачи клиенту начисляется возврат 0,5% на время акции | `Application/AiAgent`, `Domain/Lending`, раздел 2.9 |
| Рекомендатор | Правила допустимости (цель, сумма, залог, госпрограммы) → шанс одобрения тем же движком × ценность для клиента → ранжирование с объяснением и «ничего не подходит». Свободный текст разбирает LLM по JSON-схеме (structured outputs), числа сверяются с правилами | `Application/Recommendations` |
| Конвейер | Transactional outbox в Postgres; worker берёт сообщения в аренду (`LockedUntil`, `FOR UPDATE SKIP LOCKED`), шаги идут параллельно вне транзакции, результат — короткая транзакция с xmin; повтор с backoff, кэш частичного снимка (повтор зовёт только упавшие источники), dead letter → «Требуют внимания» и перезапуск аналитиком; идемпотентные шаги | `Infrastructure/Pipeline` |
| Интеграции | HTTP-адаптер с retry, timeout и circuit breaker к mock-external (ЕГРЮЛ, ПБ, ГИР БО, БКИ, РКО, имитация сбоев) | `Infrastructure/External`, `AlfaVovremya.MockExternal` |
| ИИ | Ollama + Qwen3-4B-Instruct (open weights): роутер инструментов, пересказ проверенного черновика с проверкой фактов, агентный tool calling для нераспознанных вопросов, объяснение решения, сводка андеррайтеру; режим правил без LLM | `Application/Ai`, `Infrastructure/Ai` |
| Данные | На публичном стенде — PostgreSQL 17 (`deploy/compose.state-postgres.yml`), локально — ревизия SQLite в S3 (J10); миграции EF Core, jsonb-снимки, xmin, частичный уникальный индекс «одна открытая заявка на продукт», SHA-256 документов; сами файлы и архив снимков лежат в S3-совместимом хранилище (SeaweedFS) | `Infrastructure/Persistence`, `Infrastructure/Documents`, [хранение данных](data-lifecycle.md) |
| Тесты | <!--f:tests-->1056<!--/f--> тестов бэкенда (xUnit v3), из них <!--f:tests_integration-->212<!--/f--> интеграционных: PostgreSQL в Testcontainers и HTTP-тесты API; <!--f:tests_frontend-->155<!--/f--> тестов фронта (Vitest); <!--f:e2e-->117<!--/f--> e2e-сценариев. Контракт OpenAPI сверяет `OpenApiContractTests` | `backend/tests`, `scripts/`, `docs/api/` |
| Спроектировано, не реализовано | Вход клиента через OIDC и step-up при подписи (сейчас кабинет закрыт паролем компании и токеном с ИНН), OIDC банка вместо демо-учётки аналитика, hash-chain аудит, антивирусная проверка файлов, разбор PDF-выписок, проверка поручительства через API Корпорации МСП, отчёт оценщика залога | §3 |

---

## 0. Принципы решения (стиль, которого держимся везде)

1. **Explainable by design.** Каждое число на экране (лимит, ставка, отказ) объяснимо: у решения есть причины, версия политики и источники данных.
2. **Одна правда.** Клиент, андеррайтер и риск-менеджер смотрят на один и тот же объект заявки в разных проекциях. Симулятор, конвейер и бэктест используют **один и тот же** движок решений.
3. **Человек в контуре.** Правила решают типовое, человек решает нестандартное. LLM ничего не решает, она только объясняет и помогает.
4. **ИИ опционален.** Без LLM весь основной сценарий работает (шаблонные тексты). ИИ — надстройка, а не несущая стена.
5. **Безопасность по умолчанию.** Минимальные права, валидация на границе, аудит каждого перехода, никаких секретов в репозитории.
6. **Воспроизводимость.** `docker compose up` → seed → тестовые учётки → сценарий из README. Без платных API и без интернета (кроме скачивания образов).

## 1. Архитектурный стиль: модульный монолит + гексагональная архитектура

### Почему не микросервисы
Нас трое, срок короткий, проверять будут на обычном ПК. Десять микросервисов дадут сетевую сложность, медленный старт и много точек отказа на демо. При этом банк ждёт, что мы понимаем enterprise. Поэтому выбор такой:

- **Модульный монолит**: один деплой ядра. Внутри — слои с проверяемым направлением зависимостей и модули по папкам (2.1). Шаги заявки идут через outbox; остальные модули вызывают друг друга напрямую, поэтому вынос модуля в сервис потребует работы — честная оценка в J7.
- **Гексагональная архитектура (ports & adapters)** на границе приложения: домен не знает о БД, HTTP и моках. Внешний мир подключается адаптерами.
- Шлюзы отдают фронт независимо от .NET. Доступные маршруты определяет роль процесса API. Worker обрабатывает очередь, jobs выполняет периодические задачи, migrator готовит базу при запуске. Внешние источники и локальная модель работают в своих контейнерах.

### Контейнеры (docker compose, как реализовано)

Шлюзы обслуживают статические файлы четырёх приложений. API принимает команды, worker обрабатывает очередь. Схема включает сети, хранилища, внешние источники и необязательные профили. [Диаграммы C4](c4.md)

| Контейнер | Что внутри и зачем отдельно |
|---|---|
| `gateway-public` | nginx, лендинг, клиент и агент; публичные маршруты API |
| `gateway-bank` | nginx, кабинет сотрудников, служебные маршруты и Grafana |
| `gateway-integration` | внутренний шлюз к имитаторам внешних источников |
| `migrator` | одноразовый (`--migrate`): миграции, лента, демо-данные. Базу готовит один процесс, `api` и `worker` ждут его завершения |
| `api` | Сводный API на localhost для прямых запросов и метрик. Фоновых заданий нет |
| `api-client` | Клиентские маршруты за публичным шлюзом |
| `api-agent` | Маршруты агента за публичным шлюзом |
| `api-bank` | Служебные маршруты за банковским шлюзом |
| `worker` | Забирает задания из outbox через `SKIP LOCKED`. Масштабирование — `docker compose up -d --scale worker=2` |
| `jobs` | Очистка выполненных заданий, сверка кредитов, планирование предложений, сроки хранения и архив снимков |
| `mock-external` | имитация чужих систем с задержками и переключателем сбоев (`/demo/faults`) |
| `storage` | S3-совместимое хранилище состояния приложения и документов (SeaweedFS, Apache-2.0): портов наружу нет, бакет закрыт |
| `storage-init` | одноразовый: создаёт бакет |
| `collector` | только `--profile obs`: OpenTelemetry, принимает трассы и метрики процессов |
| `prometheus` | только `--profile obs`: метрики и алерты (`deploy/obs/alerts.yml`) |
| `tempo` | только `--profile obs`: трассы |
| `loki` | только `--profile obs`: логи |
| `alloy` | только `--profile obs`: собирает логи контейнеров в Loki |
| `grafana` | только `--profile obs`: пять дашбордов за банковским входом |
| `ollama` | только `--profile ai`: базовый запуск не требует гигабайтов весов, ассистент работает на правилах |
| `ollama-pull` | только `--profile ai`, одноразовый: скачивает модель в том `ollama` |

На публичном стенде к ним добавляется `state-postgres` из `deploy/compose.state-postgres.yml`: заявки, история, кредиты и очередь хранятся в PostgreSQL, документы остаются в `storage`. Локально состояние лежит ревизией в `storage`. [Хранение данных](data-lifecycle.md)

Контейнеров — <!--f:containers-->19<!--/f--> и ещё <!--f:containers_ai-->2<!--/f--> в профиле `ai`. Порты — только на `127.0.0.1`, у каждого сервиса `mem_limit` (стенд без ИИ — около 2 ГБ).

### Как идёт заявка (последовательность, как реализовано)

```mermaid
sequenceDiagram
  participant C as Кабинет (SPA)
  participant API as api
  participant DB as БД состояния (+outbox)
  participant W as OutboxWorker
  participant X as mock-external
  C->>API: POST /companies/{inn}/applications (Idempotency-Key)
  API->>DB: заявка SUBMITTED + сообщение outbox (одна транзакция)
  API-->>C: 201 Created (повтор ключа — 200, та же заявка)
  W->>DB: аренда пачки: FOR UPDATE SKIP LOCKED, часы БД
  W->>X: ЕГРЮЛ/ЕГРИП, ГИР БО, ФНС, ЕФРСБ, ФССП, БКИ, обороты
  X-->>W: данные или сбой → повтор с паузой, потом dead letter
  W->>DB: VALIDATION → ENRICHMENT → SCORING → решение + паспорт
  C->>API: GET заявки раз в 1 с, пока она в конвейере
  API-->>C: статус, журнал, паспорт решения
```

На схеме — работа с PostgreSQL, как на публичном стенде. Локально та же транзакция записывается новой ревизией состояния в S3 с условным PUT ([хранение данных](data-lifecycle.md)).

**Ключевые enterprise-приёмы (все есть в коде):**
- **Transactional outbox**: изменение статуса и сообщение пишутся атомарно. Очередь живёт в PostgreSQL (`UPDATE … WHERE Id IN (SELECT … FOR UPDATE SKIP LOCKED)`), аренда и паузы — по `now()` БД. Kafka — шаг масштабирования.
- **Идемпотентность**: `Idempotency-Key` на подаче (повтор — 200 и та же заявка, ключ сверяет цель, залог и согласия), уникальные индексы на ключ и на одну открытую заявку на продукт.
- **Retry + timeout + circuit breaker** (Polly, `AddStandardResilienceHandler`) — свой конвейер и свой предохранитель на каждый источник (`SelectPipelineBy`: egrul, pb, girbo, bki, rko): сбой БКИ не размыкает ЕГРЮЛ. POST повторяется только с `Idempotency-Key` — лишний запрос в БКИ попадёт в кредитную историю. Частичный снимок — повторно опрашиваются только упавшие источники.
- **Optimistic locking** (`xmin`) на агрегате заявки: два аналитика не перезапишут друг друга, конфликт не тратит попытку outbox.
- **Correlation-ID** `X-Request-Id` от nginx до ответа, в scope логов и в `traceId` problem+json.
- **Health/readiness**: `/health/ready` проверяет БД и mock-external (источник недоступен — `Degraded`, 200), `depends_on: condition: service_healthy` в compose.
- **Метрики Prometheus** (`/metrics`): глубина outbox и возраст самого старого сообщения, dead letter — по видам (`kind`), зависшие заявки, состояние предохранителя по источнику, решения по исходам, ответы ИИ и срабатывания гейтов ответа (`alfa_*`).

### Стек (как реализовано)

> **Решение (20.10.2026):** бэкенд — **.NET 10 / ASP.NET Core** вместо Java/Spring: на машине команды есть .NET SDK, C# знаком по курсу ООП, архитектура та же.

| Слой | Выбор | Почему |
|---|---|---|
| Backend | **.NET 10, ASP.NET Core Minimal API**, EF Core + Npgsql, Polly (Microsoft.Extensions.Http.Resilience), Data Protection | Строгая ООП, зрелые библиотеки, быстрый старт в контейнере |
| Сборка и lock | `packages.lock.json` (NuGet, `RestoreLockedMode`), `package-lock.json`, `requirements.txt` | Требование кейса о фиксации версий |
| Frontend | **React 18 + TypeScript + Vite + `@alfalab/core-components`** (MIT) | Нативный вид продукта Альфы, см. §7 |
| БД | PostgreSQL <!--f:postgres-->17.11<!--/f--> | JSONB для снимков ответов внешних источников, `SKIP LOCKED` для очереди |
| Файлы | S3-совместимое хранилище SeaweedFS (Apache-2.0), в PostgreSQL метаданные и SHA-256; если `Documents:Store` не `s3` (так в тестах), файлы пишутся в `document_contents` | База не растёт от файлов (J10), бакет закрыт снаружи |
| Auth | Бэк-офис: вход сотрудника, bearer-токен Data Protection, роли `underwriter`, `manager`, `marketing`. Агент: свой вход и токен роли `agent`. Кабинет: пароль компании → токен роли `client` с ИНН | Кейс запрещает SMS; подробно — §3 |
| ИИ | Ollama + Qwen3-4B-Instruct (Apache 2.0), ответ по JSON-схеме; без модели — правила | Только open-weights (ограничение кейса) |
| ML | Python 3.13, scikit-learn, scipy: WoE + логрегрессия, валидация на SBA | `ml/`, воспроизводится `ml/train.py` |
| Тесты | xUnit v3, Testcontainers (PostgreSQL), WebApplicationFactory, Vitest, pytest + Playwright для e2e (изолированные компании, четыре потока, chaos), коллекция Postman | См. §6 |

Проектные решения для банковского контура и условия перехода приведены в [целевой схеме C4](c4.md).

## 2. Доменная модель

### 2.1 Модули и слои

Один процесс, четыре проекта. Направление зависимостей держит компилятор: `Domain` не ссылается ни на кого, `Application` — только на `Domain`, `Infrastructure` — на `Application`, `Api` — на `Infrastructure`. Отдельного архитектурного теста на границы модулей внутри слоя пока нет (J7-R5).

| Модуль | Что делает | Главные типы | Папки |
|---|---|---|---|
| Заявка | Жизненный цикл от черновика до выдачи, вторая подпись, журнал | `LoanApplication` (корень агрегата), `StatusTransitions`, `ConsentSet`, `PendingDecision`, `ClientHistory`, `NextSteps`, `LoanApplicationService` | `Domain/Applications`, `Application/Applications` |
| Решение | Стоп-факторы, скоркарта, политика, контрпредложение | `DecisionEngine`, `IStopRule`, `Scorecard`, `IScoringFeature`, `CreditPolicy`, `DebtCapacity`, `Decision`, `Offer`, `LimitReason` | `Domain/Scoring` |
| Продукты | Параметры и пороги продуктов, залог | `CreditProduct`, `ProductCatalog`, `Pledge` | `Domain/Products` |
| Заёмщик | Данные источников и их снимок | `EnrichmentSnapshot`, `PartialSnapshot`, `BureauReport`, `AccountProfile`, `StatementSummary` | `Domain/Borrowers` |
| Денежный поток | Прогноз остатка, разрыв, предложение радара, калькулятор | `CashflowForecaster`, `CashGap`, `LoanFlow`, `CompanyInsightsService`, `GapCoverage` | `Domain/Cashflow`, `Application/Companies` |
| Выписка и файлы | Проверка файла, разбор 1С и CSV | `DocumentPolicy`, `StatementParser`, `IDocumentStore` | `Application/Applications` |
| Конвейер | Один шаг заявки, очередь, аренда, повторы | `PipelineProcessor`, `IOutboxHandler`, `OutboxWorker`, `OutboxCleaner`, `OutboxMessage` | `Application/Pipeline`, `Infrastructure/Pipeline` |
| Кредиты | Кредит после выдачи: график, платежи, просрочка, портфель; имитация времени на демо. Остаток и просрочка входят в лимиты, стоп-факторы и прогноз | `Loan`, `AnnuitySchedule`, `LendingPolicy`, `LoanSimulation`, `LoanService`, `LoanDayHandler`, `LoanCashflow`, `LoanBackfill` | `Domain/Lending`, `Application/Lending`, `Infrastructure/Persistence` |
| Подбор | Разбор текста и ранжирование продуктов | `NeedParser`, `ProductRecommender` | `Application/Recommendations` |
| Лента и метрики | Персональная лента, воронка, контрольная группа, PSI | `FeedService`, `FeedCard`, `RadarControlGroup`, `PilotMetricsService` | `Application/Feed`, `Application/Metrics` |
| Агентский канал | Договор с агентом, доступы, черновики, вознаграждение | `AgentAgreement`, `AgentAgreementService`, `AgentMandate`, `AgentCommission`, `AgentMandateService`, `AgentDraftService` | `Domain/Agents`, `Application/Agents` |
| ИИ-ассистент клиента | Досье из сообщения и выписки, проверка темы, возврат клиенту | `AiCreditAgent`, `AiAgentGuard`, `ClientCashback`, `CashbackPolicy` | `Application/AiAgent`, `Domain/Lending` |
| Уведомления | Кому и что показать внутри продукта | `Notification`, `NotificationRules`, `NotificationService` | `Application/Notifications` |
| ИИ | Ассистент, объяснения, сводка аналитику, подсказка агенту | `CreditAssistant`, `DecisionExplainer`, `UnderwriterCopilot`, `AgentCopilot`, `ILlmClient`, `FactGuard`, `AnswerGate`, `ScopedToolRunner` | `Application/Ai`, `Infrastructure/Ai` |

Доменных событий три: `ApplicationStatusChanged`, `PipelineResumed`, `MandateChanged`. Их забирает `AppDbContext` при сохранении: в той же транзакции пишет шаг конвейера в outbox, уведомления, вознаграждение агента и возврат клиенту. Подписчиков в отдельных процессах нет.

### 2.2 Принципы и приёмы: где они в коде

| Приём | Где | Что даёт |
|---|---|---|
| Инкапсуляция | Статус `LoanApplication` меняют только её методы (`ConfirmByClient`, `ApplyAutomaticDecision`, `DecideManually`, `AcceptOffer`, `Sign`); все они проходят через `StatusTransitions` | Недопустимый переход невозможен в коде, а не «по договорённости» |
| Value object | `Inn` с контрольной суммой, `Pledge` с LTV, `ConsentSet`, `Offer` | Проверка в одном месте, неверное значение не создать |
| Таблица состояний | `StatusTransitions` — словарь разрешённых переходов | Диаграмма 2.4 сверяется с ней автоматически |
| Правила как классы | `IStopRule` — <!--f:stop_rules-->11<!--/f--> реализаций; `IScoringFeature` — <!--f:features-->7<!--/f--> | Новое правило или признак — новый класс и строка в списке, движок не меняется |
| Данные вместо ветвлений | Пороги и ставки — поля `CreditProduct`, баллы — файл `scorecard.json` | Продукт или модель меняются без правок движка. Отдельных классов политики на продукт нет |
| Ports & Adapters | Порты `IBorrowerDataGateway`, `ILoanApplicationRepository`, `IDocumentStore`, `ILlmClient`, `IAgentDirectory` в `Application`. Адаптеры `MockExternalGateway`, `EfLoanApplicationRepository`, `EfDocumentStore`, `OllamaLlmClient`, `ConfigAgentDirectory`. | Замена мока на настоящую систему — новый адаптер того же порта |
| Устойчивость вокруг адаптера | Polly (`AddStandardResilienceHandler`) на HTTP-клиенте, свой предохранитель на источник — `ExternalCircuits` | Повторы и таймауты не вписаны в код источников |
| Запасной вариант | `DisabledLlmClient` и тексты по правилам, `FactGuard` и `AnswerGate` отбрасывают ответ модели с чужими числами, обещанием одобрения, чужими данными или выдуманным действием | Основной сценарий не зависит от ИИ |
| Фабричные методы | `LoanApplication.Submit`, `LoanApplication.CreateDraft`, `DecisionEngine.MakeOffer` | Объект создаётся сразу правильным |
| Transactional outbox | `AppDbContext` и `OutboxWorker` | Смена статуса и шаг конвейера записаны вместе |
| Одна правда | Калькулятор, заявка, радар и аналитик вызывают один `DecisionEngine`; экран стоимость не считает — `RevolvingCost` и `CounterOfferPreview` приходят с сервера | Нельзя пообещать одно, а решить другое |

### 2.3 Ключевые классы

```mermaid
classDiagram
  class AggregateRoot {
    +DomainEvents
  }
  class LoanApplication {
    +Status
    +Submit()
    +CreateDraft()
    +ConfirmByClient()
    +ApplyAutomaticDecision()
    +DecideManually()
    +PreviewCounterOffer()
    +AcceptOffer()
    +Sign()
  }
  class AgentMandate {
    +Status
    +Rights
  }
  class DecisionEngine {
    +Decide()
    +MakeOffer()
  }
  class Scorecard {
    +Evaluate()
  }
  class IStopRule {
    <<interface>>
    +Check()
  }
  class IScoringFeature {
    <<interface>>
    +Value()
    +Explain()
  }
  class CreditPolicy {
    <<static>>
    +RateFor()
    +DebtService()
  }
  class AgentAgreement {
    +Rate
    +MaxAmount
    +Sign()
    +PayoutDue()
  }
  class AiCreditAgent {
    +GetAsync()
    +TurnAsync()
  }
  class AiAgentGuard {
    <<static>>
    +Classify()
  }
  class ClientCashback {
    +Amount
    +For()
  }
  class IBorrowerDataGateway {
    <<interface>>
    +CollectAsync()
    +CollectMissingAsync()
  }
  AggregateRoot <|-- LoanApplication
  AggregateRoot <|-- AgentMandate
  LoanApplication --> StatusTransitions
  LoanApplication --> Decision
  DecisionEngine --> IStopRule
  DecisionEngine --> Scorecard
  DecisionEngine --> CreditPolicy
  Scorecard --> IScoringFeature
  DecisionEngine ..> Decision
  Decision --> Offer
  Decision --> LimitReason
  IBorrowerDataGateway <|.. MockExternalGateway
  AgentAgreement ..> AgentCommission : ставка и срок выплаты
  AiCreditAgent --> AiAgentGuard
  AiCreditAgent --> NeedParser
  AiCreditAgent ..> LoanApplication : черновик AiAgent
  ClientCashback ..> LoanApplication : после выдачи
```

| Класс | Файл | За что отвечает |
|---|---|---|
| `LoanApplication` | `LoanApplication.cs` | Агрегат заявки: переходы, черновик агента, ручное решение, вторая подпись, журнал |
| `DecisionEngine` | `DecisionEngine.cs` | Решение по слоям, варианты, причина ограничения суммы |
| `CreditPolicy` | `CreditPolicy.cs` | Ставка, стресс, EL, LTV, лимит на клиента; версия <!--f:policy-->policy-2026.11.25<!--/f--> |
| `Scorecard` | `ScoringFeatures.cs`, `ScorecardModel.cs` | Балл, PD, грейд по обученной модели |
| `CashflowForecaster` | `CashflowForecaster.cs` | История и прогноз остатка на 60 дней, разрыв, плата и проценты овердрафта |
| `PipelineProcessor` | `PipelineProcessor.cs` | Один шаг заявки: проверка, сбор данных, решение, выдача |
| `OutboxWorker` | `OutboxWorker.cs` | Аренда сообщений, параллельные шаги, повторы, dead letter |
| `AppDbContext` | `AppDbContext.cs` | Модель данных и запись outbox в транзакции |

### 2.4 Диаграмма состояний заявки (как реализовано)

Строго по таблице `StatusTransitions` (`backend/src/AlfaVovremya.Domain/Applications/ApplicationStatus.cs`), статусов — <!--f:statuses-->15<!--/f-->. Статусы, которые двигает конвейер (worker через outbox): SUBMITTED, VALIDATION, ENRICHMENT, SCORING, SIGNING. Остальные — действия клиента или андеррайтера.

```mermaid
stateDiagram-v2
  [*] --> SUBMITTED: клиент отправил (согласия, Idempotency-Key)
  [*] --> DRAFT: клиент или агент сохранил черновик
  DRAFT --> SUBMITTED: клиент проверил свой черновик и дал согласия
  DRAFT --> AWAITING_CLIENT: агент отправил клиенту
  AWAITING_CLIENT --> DRAFT: клиент вернул или агент изменил условия
  AWAITING_CLIENT --> SUBMITTED: клиент подтвердил и дал согласия
  DRAFT --> CANCELLED: агент удалил
  AWAITING_CLIENT --> CANCELLED: клиент отклонил или отозвал доступ
  SUBMITTED --> VALIDATION: конвейер
  VALIDATION --> ENRICHMENT: обороты видны
  VALIDATION --> NEED_INFO: нет данных об оборотах
  NEED_INFO --> VALIDATION: клиент загрузил выписку
  ENRICHMENT --> ENRICHMENT: источник недоступен, повтор с backoff
  ENRICHMENT --> SCORING: ЕГРЮЛ, ПБ, ГИР БО, БКИ, РКО
  SCORING --> APPROVED
  SCORING --> COUNTER_OFFER: сумма выше лимита
  SCORING --> MANUAL_REVIEW: выше авто-лимита или серая зона
  SCORING --> REJECTED: стоп-фактор или низкий балл
  MANUAL_REVIEW --> APPROVED: андеррайтер
  MANUAL_REVIEW --> COUNTER_OFFER: андеррайтер
  MANUAL_REVIEW --> NEED_INFO: андеррайтер запросил документы
  NEED_INFO --> MANUAL_REVIEW: клиент загрузил документ по запросу аналитика
  MANUAL_REVIEW --> REJECTED: андеррайтер
  APPROVED --> OFFER_ACCEPTED: клиент принял
  COUNTER_OFFER --> OFFER_ACCEPTED: клиент принял
  OFFER_ACCEPTED --> SIGNING: клиент подписал
  SIGNING --> DISBURSED: АБС (симуляция)
  SUBMITTED --> CANCELLED
  VALIDATION --> CANCELLED
  NEED_INFO --> CANCELLED
  ENRICHMENT --> CANCELLED
  MANUAL_REVIEW --> CANCELLED: клиент отозвал
  APPROVED --> CANCELLED: клиент отказался
  COUNTER_OFFER --> CANCELLED: клиент отказался
  OFFER_ACCEPTED --> CANCELLED
  DISBURSED --> [*]
  REJECTED --> [*]
  CANCELLED --> [*]
```

Клиент может сразу отправить заявку или сохранить черновик. Сохранение создаёт `DRAFT` без согласий. Правка повышает редакцию и запускает её проверки. Клиент отправляет проверенную редакцию с явными согласиями. Идентификатор заявки сохраняется. Агент передаёт подготовленную заявку клиенту через `AWAITING_CLIENT`. Банк получает её после подтверждения. Оба канала используют один конвейер после `SUBMITTED`. Просроченная оферта закрывается в `CANCELLED`.

### 2.5 Модель данных (как реализовано)

Таблиц — <!--f:tables-->28<!--/f-->, миграций — <!--f:migrations-->27<!--/f-->, последняя — <!--f:last_migration-->AiAgentCashback<!--/f-->.

```mermaid
erDiagram
  loan_applications ||--o{ application_history : "история переходов"
  loan_applications ||--o{ application_documents : "документы, метаданные"
  loan_applications ||--o{ outbox_messages : "шаги конвейера, без внешнего ключа"
  loan_applications ||--o| loans : "кредит после выдачи, один"
  loans ||--o{ loan_schedule_items : "график с версиями"
  loans ||--o{ loan_operations : "журнал, только добавление"
  loans ||--o{ loan_signals : "ранние сигналы"
  loans ||--o{ restructurings : "запросы нового графика"
  loans ||--o{ loan_bucket_moves : "переходы между корзинами просрочки"
  loans ||--o{ tranches : "план и выдача частями"
  loans ||--o{ tranche_documents : "основания и подтверждения трат"
  loan_applications ||--o{ draft_checks : "проверки черновика агента"
  loan_applications ||--o| bank_offers : "заявка по предложению банка"
  offer_campaigns ||--o{ bank_offers : "кампания"
  application_documents ||--o| document_objects : "ключ в хранилище, хеш"
  application_documents ||--o| document_contents : "файл"
  feed_cards ||--o{ feed_events : "показы и клики"
  loan_applications ||--o| agent_commissions : "вознаграждение, одно"
  loan_applications ||--o{ draft_checks : "результаты проверок по редакциям"
  ai_actions }o--o| loan_applications : "предложение и подтверждение агента"
  loan_applications ||--o{ client_cashbacks : "возврат клиенту, по траншам"
  agent_agreements ||--o{ agent_commissions : "по AgentId, без внешнего ключа"
  agent_agreements {
    uuid Id PK
    varchar AgentId "unique"
    varchar Number "номер договора"
    date SignedOn
    varchar LegalName "ИП агента"
    varchar Inn
    varchar Ogrnip
    varchar TaxRegime "УСН «Доходы»"
    numeric Rate
    numeric MaxAmount
    int PayoutDay "выплата до этого числа"
  }
  client_cashbacks {
    uuid Id PK
    uuid ApplicationId FK "unique вместе с траншем"
    varchar CompanyInn
    int TrancheNo
    numeric BaseAmount
    numeric Rate
    numeric Amount
    timestamptz AccruedAt
  }
  draft_checks {
    uuid Id PK
    uuid ApplicationId FK
    int Revision
    varchar Gate
    varchar Status
  }
  ai_actions {
    uuid Id PK
    varchar AgentId
    uuid ApplicationId
    varchar Tool
    int Level
  }
  loan_applications {
    uuid Id PK
    bigint Number "номер A-1001"
    varchar CompanyInn "индекс"
    varchar Product
    numeric Amount
    int TermMonths
    varchar Status "индекс"
    varchar Source "в т. ч. AiAgent"
    numeric CashbackRate "обещанный возврат, только у досье ассистента"
    bool Consents_CreditBureau
    bool Consents_PersonalData
    bool Consents_TaxData
    jsonb Snapshot "снимок источников"
    jsonb Decision "паспорт решения"
    varchar CollateralType "REAL_ESTATE или EQUIPMENT"
    numeric CollateralValue "оценка залога"
    jsonb PartialSnapshot "ответы источников до сбоя"
    jsonb PendingDecision "первая подпись от 50 млн"
    timestamptz StalledAt "dead letter"
    varchar StallReason
    varchar IdempotencyKey "unique вместе с ИНН"
    varchar Channel "Direct или Agent"
    varchar AgentId "кто подготовил"
    int DraftRevision "редакция черновика"
    timestamptz SubmittedAt "ушла в банк, пусто у черновика"
    xid xmin "оптимистичная блокировка"
  }
  application_history {
    bigint Id PK
    uuid ApplicationId FK
    timestamptz At
    varchar From
    varchar To
    varchar Actor
    varchar Note
    varchar Role "Client, Agent, Underwriter, System"
    varchar ActorId "внутренний, клиенту не отдаётся"
  }
  agent_mandates {
    uuid Id PK
    varchar AgentId "один незакрытый на пару с ИНН"
    varchar CompanyInn
    int Rights "просмотр, подготовка, документы"
    varchar Status "Pending, Active, Revoked, Expired"
    timestamptz ValidUntil
    varchar DecidedBy
    xid xmin
  }
  agent_commissions {
    uuid Id PK
    uuid ApplicationId FK "unique"
    varchar AgentId
    numeric BaseAmount
    numeric Rate
    numeric Amount
  }
  notifications {
    uuid Id PK
    varchar Role "Client, Agent, Bank"
    varchar RecipientId "ИНН, ID агента, у банка пусто"
    varchar Title
    uuid ApplicationId
    uuid MandateId
    timestamptz ReadAt
  }
  application_documents {
    uuid Id PK
    uuid ApplicationId FK
    varchar FileName
    varchar Kind
    bigint SizeBytes
    jsonb Statement "разбор выписки"
  }
  document_contents {
    uuid Id PK
    uuid ApplicationId
    bytea Content
    varchar Sha256
  }
  feed_cards {
    varchar Id PK
    varchar Kind
    varchar Title
    int Priority
    bool Enabled
    jsonb Audience "кому показывать"
    jsonb Boosts "сигналы ранжирования"
    date StartsOn
    date EndsOn
    varchar UpdatedBy
  }
  feed_events {
    bigint Id PK
    varchar CompanyInn
    varchar CardId
    varchar Kind "показ, клик, заявка"
    uuid ApplicationId
  }
  client_credentials {
    varchar Inn PK
    varchar PasswordHash "PBKDF2"
    timestamptz CreatedAt
  }
  data_protection_keys {
    int Id PK
    text FriendlyName
    text Xml "ключи токенов входа"
  }
  loans {
    uuid Id PK
    bigint Number "номер К-1001"
    uuid ApplicationId FK "unique"
    varchar CompanyInn "индекс"
    varchar Product
    varchar AgentId
    numeric ApprovedAmount "у овердрафта — лимит"
    numeric Rate
    int TermMonths
    varchar Status "Active, Overdue, Restructured, Default, Closed"
    date OpenedOn
    date BusinessDate "дата кредита, не часы сервера"
    date ClosedOn
    numeric PrincipalOutstanding "остатки равны сумме операций"
    numeric InterestDue
    numeric FeeDue
    numeric PenaltyDue
    numeric AdvanceBalance "заплачено вперёд"
    int DaysPastDue
    int ScheduleVersion
    xid xmin
  }
  loan_schedule_items {
    uuid Id PK
    uuid LoanId FK
    int ScheduleVersion "unique вместе с номером"
    int No
    date DueOn
    numeric Principal
    numeric Interest
    numeric Fee
    numeric PaidPrincipal
    numeric PaidInterest
    numeric PaidFee
  }
  loan_operations {
    uuid Id PK
    uuid LoanId FK
    int No "unique в кредите"
    date BusinessDate
    varchar Kind "Disbursement, Accrual, Penalty, Payment, AdvanceApplied, EarlyRepayment, Draw, Reversal, AccountIncome, Refund"
    numeric Amount
    varchar Actor
    varchar Role
    varchar IdempotencyKey "unique в кредите"
  }
  loan_signals {
    uuid Id PK
    uuid LoanId FK
    varchar Code "открытый одного вида — один"
    varchar Level
    timestamptz ResolvedAt
  }
  restructurings {
    uuid Id PK
    uuid LoanId FK
    int GraceMonths
    int ExtendMonths
    varchar Status "открытый запрос — один"
  }
  loan_bucket_moves {
    uuid Id PK
    uuid LoanId FK
    varchar From
    varchar To
  }
  tranches {
    uuid Id PK
    uuid LoanId FK
    int No "unique в кредите"
    numeric Amount
    varchar Status
  }
  tranche_documents {
    uuid Id PK
    uuid LoanId FK
    int TrancheNo
    varchar Kind
  }
  bank_offers {
    uuid Id PK
    varchar CompanyInn "открытое одно на продукт"
    varchar Product
    varchar Trigger
    varchar Status
    jsonb Internal "PD, грейд, DSCR — только для аудита"
    uuid ApplicationId
  }
  offer_preferences {
    varchar CompanyInn PK
    bool Enabled
    bool SoftBureau
  }
  offer_campaigns {
    uuid Id PK
    varchar Name
    varchar Status
  }
  draft_checks {
    uuid Id PK
    uuid ApplicationId FK
    int Revision "unique с гейтом"
    varchar Gate
    varchar Status
  }
  ai_actions {
    uuid Id PK
    varchar ActorId
    varchar Tool
    int Level
    varchar Status "что решил человек"
  }
  document_objects {
    uuid Id PK
    varchar Key "ключ в хранилище, без ИНН и имени файла"
    varchar Sha256
    bigint SizeBytes
  }
  outbox_messages {
    bigint Id PK
    varchar Kind "Pipeline, LoanDay и другие виды"
    uuid SubjectId "заявка, кредит или компания"
    timestamptz AvailableAt
    int Attempts
    timestamptz ProcessedAt
    text LastError
    varchar Step "у конвейера — статус, для которого шаг"
    varchar LockedBy "аренда"
    timestamptz LockedUntil
  }
```

- **Снимок данных** (`Snapshot`, jsonb) — неизменяемый ответ ЕГРЮЛ, «Прозрачного бизнеса», ГИР БО, БКИ и РКО на момент решения. **Паспорт решения** (`Decision`, jsonb) — балл, класс риска, причины, стоп-факторы, лимит, оферта, советы, версия политики, кто решил. Решение воспроизводимо.
- Уникальный частичный индекс `ux_loan_applications_open_product (CompanyInn, Product)` по открытым статусам (черновики агента не в счёт): две одновременные подачи без `Idempotency-Key` не создают две заявки.
- Компании, продукты и персоны в прототипе не хранятся в БД: компании — во «внешних системах» (mock-external, `seed/personas.json`), продукты — в коде (`ProductCatalog`).
- **Целевая модель** (при подключении реальных систем): отдельные таблицы `company`, `company_member` (роли, МЧД), `consent` (центр согласий с отзывом), `audit_record` (hash-chain), `policy_version`.

### 2.6 API (как реализовано, `/api/v1`)

Полная спецификация — [`docs/api/openapi.json`](api/openapi.json) (OpenAPI 3.1; живая — `/openapi/v1.json`, UI — `/docs`) и [`docs/api/openapi-3.0.json`](api/openapi-3.0.json) для инструментов, которые 3.1 не читают (живая — `/openapi/v1-3.0.json`), коллекция запросов — [`docs/api/alfa-vovremya.postman_collection.json`](api/alfa-vovremya.postman_collection.json).

Методов — <!--f:api_methods-->142<!--/f-->. Таблицу строит `scripts/docs_facts.py` из контракта. Маршруты кабинета агента входят в контракт. Полномочия каждой роли перечислены в `docs/roles.md`.

<!--b:api-->
| Метод | Путь | Вход | Что делает |
|---|---|---|---|
| GET | `/agent/agreement` | агент, действующий доступ | Агентский договор с банком: сторона, налоговый режим, ставка, потолок и день выплаты |
| GET | `/agent/applications` | агент, действующий доступ | Свои заявки по действующим доступам |
| GET | `/agent/clients` | агент, действующий доступ | Клиенты и состояние доступа |
| GET | `/agent/clients/{inn}` | агент, действующий доступ | Реквизиты клиента по действующему доступу |
| POST | `/agent/clients/{inn}/applications` | агент, действующий доступ | Создать черновик заявки |
| POST | `/agent/clients/{inn}/applications/{applicationId}/proposals` | агент, действующий доступ | Подготовить повтор проверки или напоминание клиенту о документе |
| GET | `/agent/clients/{inn}/applications/{id}` | агент, действующий доступ | Карточка заявки агента |
| PUT | `/agent/clients/{inn}/applications/{id}` | агент, действующий доступ | Изменить условия черновика |
| POST | `/agent/clients/{inn}/applications/{id}/cancel` | агент, действующий доступ | Отменить свой черновик |
| GET | `/agent/clients/{inn}/applications/{id}/checks` | агент, действующий доступ | Проверки текущей редакции черновика |
| POST | `/agent/clients/{inn}/applications/{id}/checks/retry` | агент, действующий доступ | Повторить проверки черновика с замечаниями |
| PUT | `/agent/clients/{inn}/applications/{id}/contact` | агент, действующий доступ | Записать, перенести или завершить ожидание ответа по конкретной заявке |
| POST | `/agent/clients/{inn}/applications/{id}/documents` | агент, действующий доступ | Загрузить документ по запросу банка |
| GET | `/agent/clients/{inn}/applications/{id}/hint` | агент, действующий доступ | Что подготовить по заявке |
| GET | `/agent/clients/{inn}/applications/{id}/loan` | агент, действующий доступ | Статус выданного кредита для агента |
| POST | `/agent/clients/{inn}/applications/{id}/send` | агент, действующий доступ | Отправить просмотренную редакцию с результатами последней проверки |
| GET | `/agent/clients/{inn}/proposals` | агент, действующий доступ | Журнал предложений и решений агента по этому клиенту |
| POST | `/agent/clients/{inn}/proposals` | агент, действующий доступ | Подобрать и сохранить предложение условий для подтверждения агентом |
| POST | `/agent/clients/{inn}/proposals/{id}/confirm` | агент, действующий доступ | Выполнить сохранённое предложение после подтверждения агента |
| POST | `/agent/clients/{inn}/proposals/{id}/reject` | агент, действующий доступ | Отклонить предложение агента |
| POST | `/agent/clients/{inn}/proposals/{id}/undo` | агент, действующий доступ | Отменить созданный ИИ черновик до первой отправки клиенту |
| POST | `/agent/clients/{inn}/recommendations` | агент, действующий доступ | Подобрать продукт клиенту по его потребности |
| POST | `/agent/clients/{inn}/simulations` | агент, действующий доступ | Предварительный расчёт условий |
| POST | `/agent/clients/{inn}/tranche-advice` | агент, действующий доступ | Рассчитать и объяснить клиенту план траншей |
| POST | `/agent/clients/{inn}/tranche-advice/impressions` | агент, действующий доступ | Учесть видимый агенту совет по траншам |
| GET | `/agent/commissions` | агент, действующий доступ | Начисленные вознаграждения агента и срок выплаты по акту за месяц начисления |
| POST | `/agent/login` | без входа | Вход в кабинет агента |
| POST | `/agent/mandates` | агент, действующий доступ | Запросить доступ у действующего клиента банка |
| POST | `/agent/mandates/{id}/renewals` | агент, действующий доступ | Запросить продление действующего доступа |
| GET | `/agent/me` | агент, действующий доступ | Профиль агента |
| GET | `/agent/notifications` | агент, действующий доступ | Уведомления агента |
| POST | `/agent/notifications/read` | агент, действующий доступ | Прочитать все уведомления |
| POST | `/agent/notifications/{id}/read` | агент, действующий доступ | Прочитать уведомление |
| GET | `/agent/offers` | агент, действующий доступ | Действующие предложения банка, порученные этому агенту |
| GET | `/agent/tasks` | агент, действующий доступ | Задачи агента по срочности |
| GET | `/ai/status` | без входа | Доступна ли локальная LLM (иначе ассистент работает в режиме правил) |
| GET | `/backoffice/agents` | сотрудник банка | Агенты банка: агентский договор, налоговый режим, клиенты с доступом и вознаграждение по текущему акту |
| GET | `/backoffice/ai-actions` | сотрудник банка | Журнал автономии: что предложил ИИ, на каком уровне и что решил человек |
| GET | `/backoffice/applications` | сотрудник банка | Очередь заявок: сначала задержанные конвейером и ожидающие аналитика |
| GET | `/backoffice/applications/attention` | сотрудник банка | Требуют внимания: конвейер исчерпал повторы шага (dead letter), заявка ждёт перезапуска |
| GET | `/backoffice/applications/{id}` | сотрудник банка | Карточка заявки со снимком данных источников |
| GET | `/backoffice/applications/{id}/copilot` | сотрудник банка | Сводка рисков для андеррайтера. Решение остаётся за человеком |
| POST | `/backoffice/applications/{id}/decision` | сотрудник банка | Решение андеррайтера по заявке в статусе MANUAL_REVIEW |
| POST | `/backoffice/applications/{id}/decision/preview` | сотрудник банка | Предпросмотр контроферты: платёж, минимальная ставка и причина отказа. Ничего не меняет |
| GET | `/backoffice/applications/{id}/documents/{documentId}` | сотрудник банка | Скачать загруженный клиентом документ (выписку) — аналитик сверяет её с итогами разбора |
| POST | `/backoffice/applications/{id}/retry` | сотрудник банка | Повторить задержанный шаг конвейера: новый шаг для текущего статуса, счётчик повторов с нуля |
| GET | `/backoffice/campaigns` | сотрудник банка | Кампании |
| POST | `/backoffice/campaigns` | сотрудник банка | Черновик кампании: сегмент по продукту, поводу и приоритету |
| POST | `/backoffice/campaigns/{id}/launch` | сотрудник банка | Запустить (роль marketing) |
| GET | `/backoffice/campaigns/{id}/preview` | сотрудник банка | Сколько клиентов и кого отсеют частота и контрольная группа |
| POST | `/backoffice/campaigns/{id}/stop` | сотрудник банка | Остановить: неоткрытые предложения отзываются (роль marketing) |
| GET | `/backoffice/feed/cards` | сотрудник банка | Материалы ленты с условиями показа и настройками банка |
| POST | `/backoffice/feed/cards/{id}` | сотрудник банка | Включить или выключить карточку и задать базовый приоритет 0–100 (роль marketing) |
| GET | `/backoffice/loans` | сотрудник банка | Портфель: сводка, корзины и миграция между ними, запросы клиентов, кредиты по фильтру (status; delay: NONE \| UP_TO30 \| UP_TO60 \| BEFORE_DEFAULT \| DEFAULT; signal) |
| GET | `/backoffice/loans/{id}` | сотрудник банка | Карточка кредита: график, операции, сигналы, сверка остатков, запросы клиента |
| POST | `/backoffice/loans/{id}/account-incomes` | сотрудник банка | Учесть проводку поступления на счёт компании и погасить задолженность по овердрафту. Остаток остаётся на счёте |
| GET | `/backoffice/loans/{id}/documents/{documentId}` | сотрудник банка | Скачать документ транша |
| GET | `/backoffice/loans/{id}/export` | сотрудник банка | График (kind=schedule) или операции (kind=operations) в CSV |
| POST | `/backoffice/loans/{id}/operations/{oid}/reversal` | сотрудник банка | Сторно платежа новой операцией со ссылкой на прежнюю; причина обязательна |
| POST | `/backoffice/loans/{id}/plan-changes` | сотрудник банка | Предложить клиенту изменение плана траншей по договору |
| POST | `/backoffice/loans/{id}/restructurings/{rid}/decision` | сотрудник банка | Решение по новому графику. DSCR считает движок решений; от 50 млн ₽ — две подписи |
| POST | `/backoffice/loans/{id}/tranches/{no}/decision` | сотрудник банка | Решение по траншу: APPROVE \| REQUEST_INFO \| DECLINE. От 50 млн ₽ или при красном сигнале — две подписи |
| POST | `/backoffice/login` | без входа | Вход аналитика: выдаёт bearer-токен на 8 часов (демо-учётка — в README) |
| GET | `/backoffice/me` | сотрудник банка | Кто вошёл в бэк-офис |
| GET | `/backoffice/metrics` | сотрудник банка | Метрики пилота: воронка по каналам, доля автоматических решений, время до решения, одобрение, отказы по причинам, заявки, требующие внимания |
| GET | `/backoffice/notifications` | сотрудник банка | Уведомления аналитиков — общая очередь: прочитал один, прочитали все |
| POST | `/backoffice/notifications/read` | сотрудник банка | Отметить все уведомления прочитанными |
| POST | `/backoffice/notifications/{id}/read` | сотрудник банка | Отметить уведомление прочитанным |
| GET | `/backoffice/offers` | сотрудник банка | Возможности: предложения по приоритету. Без PD, балла и снимка |
| GET | `/backoffice/offers/metrics` | сотрудник банка | Воронка по каналам, поводам и продуктам; контрольная группа; просрочка выданного по предложениям |
| POST | `/backoffice/offers/scan` | сотрудник банка | Пересчитать предложения: компания или все демо-компании. Почему нет — в ответе |
| GET | `/backoffice/offers/{id}` | сотрудник банка | Карточка: почему сейчас, аргументы, ответы на возражения, история контактов |
| POST | `/backoffice/offers/{id}/assign` | сотрудник банка | Передать агенту: только с действующим доступом к клиенту и правом готовить заявки |
| POST | `/backoffice/offers/{id}/postpone` | сотрудник банка | Отложить на days дней |
| POST | `/backoffice/offers/{id}/send` | сотрудник банка | Показать клиенту. Не больше пяти за 30 дней; контрольной группе — нельзя |
| POST | `/backoffice/offers/{id}/withdraw` | сотрудник банка | Отозвать |
| GET | `/backoffice/products` | сотрудник банка | Каталог продуктов в кабинете банка |
| GET | `/companies` | без входа | Демо-компании (синтетические персоны) |
| GET | `/companies/{inn}` | клиент, своя компания | Профиль компании для автозаполнения: ЕГРЮЛ + обороты |
| GET | `/companies/{inn}/ai-agent` | клиент, своя компания | Условия акции, заявки через ИИ-агента и начисленные возвраты |
| GET | `/companies/{inn}/ai-agent/dossiers/{draftId}` | клиент, своя компания | Досье, которое собирает ИИ-агент: поля, источники и чего не хватает |
| POST | `/companies/{inn}/ai-agent/dossiers/{draftId}/messages` | клиент, своя компания | Сообщение ИИ-агенту: текст и/или файл (выписка 1С/CSV читается сразу). Агент обновляет досье и задаёт вопросы; сам ничего не отправляет |
| GET | `/companies/{inn}/applications` | клиент, своя компания | Заявки компании |
| POST | `/companies/{inn}/applications` | клиент, своя компания | Отправить заявку (поддерживает заголовок Idempotency-Key) |
| GET | `/companies/{inn}/applications/{id}` | клиент, своя компания | Заявка компании: статус, журнал, паспорт решения, проверки источников |
| POST | `/companies/{inn}/applications/{id}/cancel` | клиент, своя компания | Отменить заявку |
| GET | `/companies/{inn}/applications/{id}/checks` | клиент, своя компания | Что банк проверил в заявке агента: комплектность, условия, дубли. Без внутренних сообщений |
| POST | `/companies/{inn}/applications/{id}/confirm` | клиент, своя компания | Подтвердить заявку, которую подготовил агент: согласия и редакция (agent.revision), которую видел клиент; редакция устарела — 409 |
| POST | `/companies/{inn}/applications/{id}/documents` | клиент, своя компания | Загрузить документ (PDF/JPG/PNG/CSV/TXT до 5 МБ); kind: BANK_STATEMENT \| OTHER |
| PUT | `/companies/{inn}/applications/{id}/draft` | клиент, своя компания | Сохранить клиентский черновик |
| GET | `/companies/{inn}/applications/{id}/draft-checks` | клиент, своя компания | Итог предпроверок агентской заявки для клиента |
| GET | `/companies/{inn}/applications/{id}/draft/checks` | клиент, своя компания | Проверки клиентского черновика |
| POST | `/companies/{inn}/applications/{id}/draft/checks/retry` | клиент, своя компания | Повторить проверки клиентского черновика |
| GET | `/companies/{inn}/applications/{id}/explanation` | клиент, своя компания | Решение по заявке простыми словами (только по reason codes паспорта решения) |
| POST | `/companies/{inn}/applications/{id}/offer/accept` | клиент, своя компания | Принять оферту (одобрение или контрпредложение) |
| POST | `/companies/{inn}/applications/{id}/return` | клиент, своя компания | Вернуть заявку агенту с комментарием. Отклонить совсем — POST …/cancel |
| POST | `/companies/{inn}/applications/{id}/sign` | клиент, своя компания | Подписать оферту (в прототипе без step-up подтверждения) |
| POST | `/companies/{inn}/assistant` | клиент, своя компания | Кредитный ассистент: LLM с инструментами (прогноз, симулятор, заявки, черновик). Ничего не отправляет сам |
| GET | `/companies/{inn}/cashflow` | клиент, своя компания | Остаток: история 60 дней + прогноз 60 дней, кассовый разрыв и предложение радара |
| GET | `/companies/{inn}/demo-statement` | клиент, своя компания | Демо-выписка компании в формате 1CClientBankExchange за 6 месяцев (как выгрузка из банк-клиента) |
| GET | `/companies/{inn}/feed` | клиент, своя компания | Персональная лента: сигналы профиля и карточки с причинами «почему я это вижу» |
| POST | `/companies/{inn}/feed/events` | клиент, своя компания | События ленты: IMPRESSION, CLICK, DISMISS (карточка больше не показывается), APPLY (заявка из карточки, applicationId) |
| GET | `/companies/{inn}/loans` | клиент, своя компания | Кредиты компании: остаток, ближайший платёж, просрочка |
| GET | `/companies/{inn}/loans/{id}` | клиент, своя компания | Кредит: график, операции, доступные действия |
| POST | `/companies/{inn}/loans/{id}/draws` | клиент, своя компания | Занять из лимита овердрафта. Проценты — за дни и только на занятое |
| POST | `/companies/{inn}/loans/{id}/early-repayment` | клиент, своя компания | Погасить досрочно на показанных условиях. Комиссии нет. Idempotency-Key обязателен |
| POST | `/companies/{inn}/loans/{id}/early-repayment/quote` | клиент, своя компания | Расчёт досрочного погашения до подтверждения: сколько спишем, сколько сэкономит, новый график. Ничего не меняет |
| GET | `/companies/{inn}/loans/{id}/export` | клиент, своя компания | График (kind=schedule) или операции (kind=operations) в CSV |
| POST | `/companies/{inn}/loans/{id}/payments` | клиент, своя компания | Внести платёж со счёта. Idempotency-Key обязателен: повтор с тем же ключом второй раз не спишет. Лишнее — аванс до даты платежа |
| POST | `/companies/{inn}/loans/{id}/plan-changes/{proposal}/sign` | клиент, своя компания | Подписать указанную редакцию плана оставшихся траншей |
| POST | `/companies/{inn}/loans/{id}/restructurings` | клиент, своя компания | Попросить новый график; у овердрафта — продление лимита на 12 мес. Решает аналитик |
| POST | `/companies/{inn}/loans/{id}/restructurings/preview` | клиент, своя компания | Каким станет график: отсрочка основного долга и продление. Ничего не меняет |
| POST | `/companies/{inn}/loans/{id}/restructurings/{rid}/cancel` | клиент, своя компания | Отозвать запрос нового графика |
| POST | `/companies/{inn}/loans/{id}/tranches/{no}/cancel` | клиент, своя компания | Отказаться от невыданного транша: плата за него больше не начисляется |
| GET | `/companies/{inn}/loans/{id}/tranches/{no}/checks` | клиент, своя компания | Условия выдачи транша: что выполнено и что сделать |
| POST | `/companies/{inn}/loans/{id}/tranches/{no}/documents` | клиент, своя компания | Документ транша: BASIS — основание, USAGE_PROOF — подтверждение трат этого транша |
| POST | `/companies/{inn}/loans/{id}/tranches/{no}/request` | клиент, своя компания | Запросить выдачу транша: все условия должны быть выполнены |
| GET | `/companies/{inn}/mandates` | клиент, своя компания | Доступы агентов: запросы, действующие, отозванные и истёкшие — с номером агентского договора банка |
| PUT | `/companies/{inn}/mandates/{id}` | клиент, своя компания | Изменить права или срок доступа агента |
| POST | `/companies/{inn}/mandates/{id}/confirm` | клиент, своя компания | Подтвердить доступ агента: срок считается с этого момента |
| POST | `/companies/{inn}/mandates/{id}/renewals/{renewalId}` | клиент, своя компания | Подтвердить или отклонить продление доступа агента |
| POST | `/companies/{inn}/mandates/{id}/revoke` | клиент, своя компания | Отклонить запрос или отозвать доступ: действует со следующего запроса агента, его неподтверждённые заявки закрываются |
| GET | `/companies/{inn}/notifications` | клиент, своя компания | Уведомления клиента: последние 50 и число непрочитанных |
| POST | `/companies/{inn}/notifications/read` | клиент, своя компания | Отметить все уведомления прочитанными |
| POST | `/companies/{inn}/notifications/{id}/read` | клиент, своя компания | Отметить уведомление прочитанным |
| GET | `/companies/{inn}/offer-preferences` | клиент, своя компания | Получать предложения и мягкий запрос в бюро — согласие клиента |
| PUT | `/companies/{inn}/offer-preferences` | клиент, своя компания | Изменить. Отключили — открытые предложения отзываются |
| GET | `/companies/{inn}/offers` | клиент, своя компания | Предварительно одобренные предложения: сумма, ставка, платёж, почему сейчас |
| POST | `/companies/{inn}/offers/{id}/dismiss` | клиент, своя компания | «Неинтересно» с причиной: этот продукт не предлагаем 60 дней |
| POST | `/companies/{inn}/offers/{id}/view` | клиент, своя компания | Клиент открыл предложение (для воронки) |
| POST | `/companies/{inn}/recommendations` | клиент, своя компания | Подбор продуктов: текст разбирает локальная LLM по JSON-схеме (или правила), ранжирование P(одобрения) × ценность для клиента |
| POST | `/companies/{inn}/registration` | без входа | Регистрация кабинета новой компании: первый вход задаёт пароль (от 8 символов), дальше вход только с ним; занятый ИНН — 409 |
| POST | `/companies/{inn}/session` | без входа | Вход в кабинет компании по паролю: bearer-токен клиента на 8 часов, привязанный к ИНН (у демо-компаний — пароль стенда) |
| POST | `/companies/{inn}/simulations` | клиент, своя компания | Симулятор «а что если»: тот же движок решений, ничего не сохраняется |
| POST | `/companies/{inn}/tranche-advice` | клиент, своя компания | Частями или одной суммой: совет по правилам, план и выгода в рублях. 204 — продукт только одной суммой |
| POST | `/companies/{inn}/tranche-advice/impressions` | клиент, своя компания | Учесть видимый клиенту совет по траншам |
| POST | `/demo/companies` | сотрудник банка | Добавить компанию по образцу демо-персоны (template: coffee \| logistics \| construction \| retail \| factory) |
| POST | `/demo/faults` | сотрудник банка | Имитация сбоя внешнего источника (source: bki\|egrul\|pb\|girbo\|rko; mode: ok\|down\|slow) |
| POST | `/demo/income` | сотрудник банка | Поступления компании за 30 дней — доля от обычных (0,6 — упали на 40%; 1 — вернуть) и spent — сколько денег кредита потрачено на цель. Флаг Demo:AllowTimeTravel и роль аналитика |
| POST | `/demo/loans/{id}/advance` | сотрудник банка | Имитация времени по кредиту: {days \| months, behaviour: PAY \| MISS \| PARTIAL}. Флаг Demo:AllowTimeTravel и роль аналитика; флаг выключен — 404 |
| POST | `/demo/reset` | сотрудник банка | Сбросить демо-данные: заявка завода в очереди, доступы и заявки демо-агентов на разных этапах |
| GET | `/products` | без входа | Кредитные продукты для МСБ |
<!--/b-->

Ошибки — **RFC 9457 `application/problem+json`**, без стектрейсов.

### 2.7 Движок решений (как реализовано, после объединения с ресёрчем команды)

Схема — из исследования команды: модель оценивает риск, решение принимает политика.

```mermaid
flowchart LR
  A[Заявка + снимок источников] --> S{Стоп-факторы}
  S -- сработал --> R[REJECTED + план]
  S -- нет --> M[Скоркарта WoE + LR<br/>балл → PD → грейд]
  M --> D[DSCR = поток / все платежи<br/>поток = min: оборот × маржа ФНС,<br/>поток счёта или выписки]
  D --> P{Политика продукта<br/>PD ≤ порога, EL в аппетите, DSCR ≥ 1,25,<br/>сумма ≤ лимита, LTV, лимит на клиента}
  P -- проходит --> AP[APPROVED / MANUAL_REVIEW]
  P -- нет --> G[Перебор сетки:<br/>сумма × срок × поручительство]
  G -- есть варианты --> CO[COUNTER_OFFER + варианты]
  G -- нет --> R
```

| Слой | Класс | Что важно |
|---|---|---|
| Стоп-факторы | `IStopRule` (<!--f:stop_rules-->11<!--/f--> правил) | Ликвидация, банкротство (ЕФРСБ), приостановка счетов, текущая просрочка, налоговый долг, ФССП > 5% выручки, срок бизнеса, нет обязательного залога, залога не хватает на минимум продукта, уже есть овердрафт в банке |
| Модель | `Scorecard` + `ScorecardModel` (scorecard.json из `ml/train.py`) | Признак = класс `IScoringFeature`: значение и объяснение; баллы — из обученной модели. Версия модели в паспорте решения |
| Ёмкость | `DebtCapacity`, `CreditPolicy.DebtService` | DSCR и максимальный платёж по стрессовой ставке (ставка на пороге PD продукта + 1 п. п.); у овердрафта — проценты на лимит, без аннуитета |
| Политика | `CreditPolicy` (<!--f:policy-->policy-2026.11.25<!--/f-->), поля `MaxPdAuto`/`MaxPdManual` продукта | EL = PD × LGD (45% без залога, 35% с залогом, поручительство МСП закрывает 50%); авторешение — EL в аппетите продукта, одобрение только за счёт поручительства — к аналитику; ставка = база + (EL − 0,9%) × 1,5; DSCR ≥ 1,25 для всех; долг клиента ≤ 4 × годовой поток и ≤ 150 млн ₽; LTV 70% недвижимость, 50% оборудование; плавающие ставки кредитов из БКИ — в стрессе +1 п. п.; контрпредложение без человека — только если вариант прошёл бы авторешение (лимит, EL, поручительство), иначе заявка у аналитика, а варианты — подсказка ему; в долг клиента входят и заявки в работе на другие продукты; выписка другого банка: месяцы вне выписки — по худшему месяцу, без переводов со своих счетов и выдач кредитов, приход без НДС выше 1,3 × выручки — к аналитику, выписка без отчётности для сверки — к аналитику, лизинг из выписки — расход; оферта действует 30 дней; авторешение равно решению без залога и поручительства со слов клиента (иначе — аналитик); лимит авторешения и «четыре глаза» (от 50 млн) — по совокупному долгу клиента в банке |
| Контрпредложение | `DecisionEngine.Assessment.CounterOffers` | Каждый вариант заново проходит модель и политику. Основной вариант — сама оферта; среди других показываются только те, что дают больше денег. `LimitReason` называет, что ограничило сумму: поток, оборот, залог, лимит клиента, максимум продукта или риск |

### 2.8 Агентский канал (как реализовано)

Агент за вознаграждение помогает **действующему** клиенту банка оформить кредит. Готовит агент, решает клиент, рассматривает банк. Агент — ИП на УСН «Доходы» 6% по агентскому договору с банком (гл. 52 ГК РФ): действует от имени банка, клиент ему не платит, доступ к компании — согласие клиента. Самозанятым такой договор не подходит (422-ФЗ). Подробнее — [руководство по агенту](agents.md).

```mermaid
sequenceDiagram
  participant A as Агент
  participant C as Клиент
  participant B as Банк
  B->>A: агентский договор: ставка 0,5%, до 150 000 ₽, выплата до 10-го числа
  A->>C: запрос доступа (права, срок), номер договора виден клиенту
  C->>A: подтвердил — доступ действует до срока
  A->>A: черновик: подбор, расчёт, условия
  A->>C: отправил на подтверждение (редакция N)
  alt условия не подходят
    C->>A: вернул с комментарием
    A->>C: исправил и отправил (редакция N+1)
  end
  C->>B: подтвердил редакцию и дал согласия
  B->>B: конвейер, скоринг, аналитик
  B->>C: оферта
  C->>B: принял и подписал
  B->>A: после выдачи — вознаграждение, одно на заявку, налог агент платит сам
```

**Права** — проверяются на сервере:

| Действие | Агент | Клиент | Аналитик |
|---|---|---|---|
| Запросить доступ к клиенту банка | да | — | — |
| Подтвердить, отклонить, отозвать доступ | нет | да | — |
| Подготовить, изменить, отправить, удалить черновик | свой, по действующему доступу | — | — |
| Подтвердить или вернуть заявку, дать согласия | нет | да | — |
| Загрузить документ по запросу банка | по своей заявке | да | — |
| Приложить документ к черновику | по своей заявке с правом загрузки | — | — |
| Скачать документ | нет | — | да |
| Принять оферту, подписать | нет | да | — |
| Видеть PD, балл, грейд, снимок источников | нет | нет | да |
| Видеть причины отказа | нет | да | да |
| Видеть черновик до отправки клиенту | свой | нет | нет |
| Видеть вознаграждение | своё | факт, без суммы | да, в метриках |

| Что | Как устроено | Где |
|---|---|---|
| Доступ | `Pending → Active → Revoked / Expired`. Запрос ждёт 14 дней, доступ — 90 дней по умолчанию, до 365. Истечение считается по времени при каждой проверке. Отзыв закрывает неподтверждённые заявки агента, ушедшие в банк не трогает | `AgentMandate`, `AgentMandateService` |
| Редакция | Каждая правка увеличивает `DraftRevision`; правка отправленной заявки возвращает её в черновик. Подтверждение другой редакции — 409, одновременная правка — конфликт xmin | `LoanApplication` |
| Черновик не мешает | Не входит в `OwnExposures`, частичный индекс, очередь и метрики банка. Дубль по продукту проверяется при подтверждении | `OwnExposures`, `EfLoanApplicationRepository` |
| Чей ход | Сервер считает шаг по статусу и журналу: ход у трёх ролей совпадает, различаются текст и действие. Поле `nextStep` в заявке | `NextSteps` |
| Уведомления | Пишутся в одной транзакции с событием, автора действия не уведомляют, оценок банка не содержат | `NotificationRules`, `AppDbContext` |
| Вознаграждение | 0,5% от выданной суммы, не больше 150 000 ₽ — **гипотеза**. Не зависит от ставки: агенту не выгодно продавать дорогое. Начисляется в транзакции выдачи, уникальный индекс по заявке. Ставка и потолок фиксируются в договоре при подписании, выплата — до `PayoutDay` следующего месяца | `CommissionPolicy`, `AgentCommission`, `AgentAgreement` |
| Метрики | Отправлено, подтверждено, возвраты, отказы, время до подтверждения — всего и по агентам | `AgentChannelMetrics` |
| Запрос доступа | ИНН вне реестра и компания, которая не обслуживается в банке, дают один и тот же 404 с одним текстом. Настоящая причина — только в журнале банка. Лимит `mandates` — 20 в минуту на агента, а не на адрес. Удачный запрос перебором не скрыть: клиент сразу видит его в кабинете | `AgentMandateService`, `Program.cs` |
| Расчёт условий | Агент получает ставку и платёж, только если банк согласен ровно на введённые сумму и срок. Контроферта, «до N ₽» и срок контроферты не уходят агенту — вместо них подсказка «банк предложит условия после рассмотрения». Иначе заведомо большая сумма раскрывала бы лимит клиента. Да или нет по сумме перебором остаётся, его ограничивает лимит `simulations` | `AgentSimulationDto`, `AgentOffer` |
| Подсказка агенту | Что подготовить. Правила; LLM только переписывает, выдуманные цифры или потерянный пункт — показываем правила. Причин отказа и оценок банка на входе нет | `AgentCopilot` |

**Реализовано, смоделировано, в планах**

| Реализовано (код и тесты) | Смоделировано | В работе и планах |
|---|---|---|
| Вход агента, три кабинета, агентский договор и схема «клиент — агент — банк» в каждом кабинете, доступ по ИНН, черновики и проверки, подтверждение редакции клиентом, следующий шаг, уведомления, комиссия со сроком выплаты, журнал предложений ИИ и подтверждённых действий | Две демо-учётки и их договоры с условными ИНН и ОГРНИП, подготовленные сценарии (`DemoData`), ставка вознаграждения и выплата | Банковский OIDC, подписание договора с новым агентом, перечисление денежных средств и привязка черновика к предложению банка |

### 2.9 ИИ-ассистент клиента (как реализовано)

Вкладка «ИИ-ассистент» (`/app/ai-agent`) заменяет агента-посредника. Клиент пишет, что нужно бизнесу, и прикладывает выписку 1С или CSV. Ассистент читает файл, находит пробелы и собирает досье — обычный черновик клиента с источником `AiAgent`. Отправляет досье и даёт согласия клиент, решает банк. Агенту банк платит 0,5% выдачи, ассистент работает без комиссии, поэтому на время акции эти 0,5% (до 150 000 ₽) возвращаются клиенту после выдачи. `AiAgent:CashbackRate=0` выключает акцию.

```mermaid
sequenceDiagram
  participant C as Клиент
  participant G as AiAgentGuard
  participant A as AiCreditAgent
  participant B as Банк
  C->>A: сообщение до 500 символов и файл
  A->>G: тема и длина
  alt не о кредите или попытка сменить правила
    G-->>C: подсказка, что написать, модель не вызывается
  else о кредите
    A->>A: NeedParser (модель или правила), разбор выписки, расчёт движком
    A-->>C: досье, чего не хватает, платёж и сумма возврата
  end
  C->>B: отправил досье с согласиями
  B->>B: конвейер, скоринг, аналитик
  B-->>C: решение, ассистент пересказывает его в чате
  B->>C: после выдачи — возврат 0,5%, по траншам — с каждого
```

| Что | Как устроено | Где |
|---|---|---|
| Границы | Сообщение длиннее 500 символов — 422 с длиной, управляющие символы убираются. Не о кредите или попытка поменять правила — ответ `mode=guard` без модели, досье не меняется | `AiAgentGuard` |
| Числа | Сумму, срок и цель разбирает `NeedParser`, платёж считает движок решений. Сумма и срок вне продукта поправляются с объяснением | `AiCreditAgent`, `CompanyInsightsService` |
| Досье | Черновик клиента (`Source = AiAgent`), правка повышает редакцию. Выписка прикладывается к досье тем же кодом, что у формы | `LoanApplicationService`, `StatementParser` |
| Возврат | Ставка обещается досье при создании (`CashbackRate`), начисляется в транзакции выдачи, по траншам — нарастающим итогом с потолком на заявку. **Гипотеза пилота**, не тариф банка | `ClientCashback`, `CashbackPolicy`, `AppDbContext` |

## 3. Безопасность

> **Как читать.** Колонка «В прототипе» — то, что есть в коде и проверяется тестами или e2e. Колонка «Целевая мера» — что нужно для пилота в банке; этого в коде **нет**. Кабинет клиента закрыт паролем (26.10.2026): кейс запрещает SMS и внешние каналы, поэтому вход — по паролю компании; демо-компании входят сами с демо-паролем, и жюри проходит сценарий без ввода учётных данных.

Ориентиры: **OWASP ASVS L1**, **OWASP API Security Top 10**, **OWASP Top 10 for LLM Apps**, **ГОСТ Р 57580.1** (обязателен для банков через 851-П), **152-ФЗ**.

| Угроза / требование | В прототипе (есть в коде) | Целевая мера (нет в коде) |
|---|---|---|
| **Аутентификация** | Бэк-офис: вход сотрудника, bearer-токен ASP.NET Core, пароль сравнивается за постоянное время, лимит попыток входа (rate limit `login`). Кабинет клиента: `POST /companies/{inn}/session` по паролю выдаёт токен роли `client` с ИНН на 8 ч; регистрация нового ИНН задаёт пароль (PBKDF2 в `client_credentials`, от 8 символов); лимит попыток (`client-login`) | OIDC банка (Authorization Code + PKCE), ИНН — из токена; для сотрудников — AD/Keycloak |
| **Step-up для критичных действий** | Нет: подпись оферты — кнопка | Подпись и принятие условий — повторное подтверждение (TOTP или ЭП) |
| **Авторизация (BOLA, API1)** | Каждый метод `/companies/{inn}/…` сверяет ИНН токена с ИНН в пути: без токена — 401, токен другой компании — 403 (тест и e2e). Заявка адресуется только через компанию: чужая — 404 (e2e). Клиентский DTO без балла, PD и грейда. Роли бэк-офиса `underwriter` и `marketing` проверяются на сервере (401/403); автор решения — из токена | RBAC клиента (владелец, бухгалтер), МЧД; роли риск-менеджера и администратора |
| **Агент и клиент (BFLA, API5)** | Права агента проверяются на сервере по записи доступа в БД на каждый запрос, а не по токену: отзыв действует сразу. Нет доступа, истёк, отозван, чужой клиент или чужая заявка — одинаковый 404. Подтвердить, принять оферту, подписать и скачать документ агент не может: таких методов у него нет. Клиент подтверждает ровно ту редакцию, которую видел (409, xmin). Черновик банку не виден. Матрица «метод × роль» — тест `AgentChannelApiTests` | Вход агента через OIDC, МЧД клиента, лимиты на агента |
| **Разделение обязанностей** | «Четыре глаза»: решение от 50 млн ₽ подтверждает второй сотрудник на тех же условиях (тест и e2e); контроферта выше лимита движка — 422 «кредитный комитет» | Запрет решать по своей заявке; лимиты полномочий по сумме |
| **Валидация ввода** | DTO на границе, value objects (`Inn` с контрольной суммой), доменные проверки сумм и сроков; запросы к БД параметризованы (EF Core); лимит размера запроса и файла (413) | — |
| **Загрузка файлов** | Проверка сигнатуры (а не расширения), лимит размера, безопасное имя; выписка разбирается и сверяется с ИНН владельца счёта; содержимое — в БД с SHA-256; скачивание аналитиком — `attachment` | Объектное хранилище, антивирус (ClamAV) |
| **Транспорт и заголовки** | nginx: CSP, `X-Content-Type-Options`, `frame-ancestors 'none'`, `Referrer-Policy`; CORS только для своего origin; API опубликован только на 127.0.0.1 | TLS и HSTS на прокси банка |
| **Токены в браузере** | Токены сотрудника и клиента — в `sessionStorage` вкладки | BFF: httpOnly cookie + CSRF, токены не попадают в браузер |
| **Rate limiting** | Встроенный rate limiter ASP.NET Core на каждом анонимном и клиентском методе: кабинет — 300 в минуту на адрес и ИНН, чтение — 600, каталог — 1200 (и `Cache-Control`), отдельно подача, симуляции, ассистент и вход; ответ LLM — не дольше 30 с; `X-Forwarded-For` — только от прокси | Лимиты на прокси банка, защита от массового сбора данных по ИНН |
| **Идемпотентность и гонки** | `Idempotency-Key`, уникальные индексы (ключ; одна открытая заявка на продукт), xmin; гонки проверяются на PostgreSQL в Testcontainers | — |
| **Персональные данные (152-ФЗ)** | Данные синтетические; без трёх согласий заявка не принимается; паспортные данные не собираются | Центр согласий с отзывом, сроки хранения, маскирование ПДн в логах, шифрование полей |
| **Аудит (57580)** | `application_history`: каждый переход — время, откуда, куда, кто, роль и идентификатор автора, комментарий; API изменения истории нет | Append-only журнал с hash-chain, correlation-id, отдельная роль на чтение |
| **Секреты** | Только env, `.env.example` без боевых значений | Хранилище секретов, разные учётки БД для приложения и миграций (сейчас одна) |
| **Supply chain** | Lock-файлы (`packages.lock.json`, `package-lock.json`, `requirements.txt`), образы с фиксированными тегами; CI в GitHub Actions на каждый push: restore по lock-файлам, тесты с Testcontainers, сборка фронта и образов, воспроизводимость скоркарты, Trivy (HIGH, CRITICAL) | SBOM (CycloneDX), Renovate |
| **Контейнеры** | API и mock — non-root, `read_only`, `no-new-privileges`; БД наружу не публикуется | Сканирование образов в CI, лимиты ресурсов в оркестраторе |
| **Ошибки и логи** | problem+json без стектрейсов | Структурированные JSON-логи без ПДн, трассировка (OpenTelemetry) |
| **LLM-риски** | Модель локальная; инструменты ассистента только читают; ответ проверяется по цифрам черновика; действия — только кнопками в UI | — |
| **Fraud-сигналы** | Нет | Velocity-проверки, несовпадение заявителя с руководителем по ЕГРЮЛ без доверенности → аналитик |

## 4. Данные и интеграции (моки)

| Источник | Мок (`mock-external`) | Что имитируем для демо |
|---|---|---|
| ЕГРЮЛ/ЕГРИП | `GET /egrul/{inn}` | статус (действующая, ликвидация), дата регистрации, ОКВЭД, руководитель |
| ГИР БО (бухотчётность) | `GET /girbo/{inn}` | выручка, прибыль, активы за 2 года |
| «Прозрачный бизнес» | `GET /pb/{inn}` | массовый адрес, недостоверность, налоговая задолженность |
| БКИ | `POST /bki/reports` (`kind`: мягкий запрос калькулятора или полный — заявки) | обязательства, просрочки, запросы за 30 дней |
| РКО (обороты) | `GET /rko/{inn}/profile` | остаток, средний дневной приход, сезонность, регулярные платежи — из них API строит историю и прогноз |
| Реестр демо-компаний | `GET /registry/companies` | 5 синтетических компаний для лендинга и демо-панели |
| Подпись и выдача | — (шаги конвейера внутри API) | подпись — переход статуса с записью в журнал, выдача — шаг outbox; в целевой версии — адаптеры к ЭП и АБС за теми же портами |

**Fault injection**: `GET /admin/faults` — текущие сбои, `POST /admin/faults {source, mode}` — уронить или восстановить источник. Кнопка «БКИ недоступно» в демо-панели показывает отказоустойчивость вживую.

**Синтетические данные**: детерминированные (фиксированный seed) — 5 «сюжетных» компаний в mock-external; для обучения скоркарты — генератор `ml/generator.py` на 40 000 заявок.

## 5. Сильные и слабые стороны решения

### Сильные
| | Почему это сильно для жюри |
|---|---|
| **Проактивность (радар → лента → заявка)** | Закрывает «от возникновения потребности» (слайд 2) и обязательную ленту (слайд 7) одной механикой. На рынке такого связного решения нет, у Альфы это только в планах «Альфа-Интеллекта» |
| **Один движок для калькулятора, конвейера и радара** | Прямо закрывает критерий «согласованность модулей»; невозможно «обещать в калькуляторе одно, а решить другое» |
| **Объяснимость** | Банку нужно объяснять отказы; клиенту нужно понимать. Паспорт решения + версия политики + снимки данных |
| **Enterprise без оверинжиниринга** | Outbox, идемпотентность, повторы, журнал действий, роли и проверка владельца, CI с Trivy, при этом один `docker compose up` |
| **Расширение классами** | Новый стоп-фактор, признак или адаптер — новый класс; параметры продукта — данные |
| **Нативный вид Альфы** | `@alfalab/core-components`: прототип выглядит как часть их экосистемы |
| **ИИ там, где он полезен, с fallback** | Не «чат ради чата»; работает и без GPU |

### Слабые (и как закрываем)
| Слабость | Риск | Митигация |
|---|---|---|
| Скоркарта обучена на синтетике | «Модель ничего не знает о реальных заёмщиках» | Генератор с заданными коэффициентами доказывает, что конвейер обучения их восстанавливает; на реальных данных тот же `ml/train.py` обучается на истории выдач, `ml/report.md` — основа валидации |
| Синтетические обороты делают прогноз «идеальным» | Радар выглядит подстроенным | В данных есть шум и нерегулярные платежи; прогноз — точечный, без доверительного интервала, об этом говорим прямо |
| Модульный монолит, а не микросервисы | «Не масштабируется» | Архитектурные тесты проверяют границы модулей. Клиентский, агентский и банковский API, worker и jobs развёртываются отдельными процессами. Они совместно используют PostgreSQL |
| LLM тяжёлая для ПК жюри | Медленно или не запускается | Модель — только в профиле `ai` (4B), без неё ответы по правилам |
| Шрифт и логотип Альфы — их собственность | Юридическая аккуратность | Только MIT-компоненты; фирменный шрифт не встраиваем (fallback-шрифт); пометка «прототип для Альфа Хак» |
| Нет реальной ЭП и HSM | Безопасность «не до конца» | Явно в README: что симулировано, что в roadmap |

## 6. Качество и тесты

Как реализовано (`backend/tests`, `scripts/`):
- **Доменные** (`AlfaVovremya.Domain.Tests`): таблица переходов статусов, стоп-факторы, признаки скоркарты и монотонность, политика (EL, ставка, стресс, LTV, лимит на клиента), совпадение баллов .NET и Python на 300 контрольных заявках.
- **Прикладные** (`AlfaVovremya.Application.Tests`): конвейер для каждой персоны на фейках, ручное решение, «четыре глаза», выписка, рекомендатор, идемпотентность.
- **Интеграционные** (`AlfaVovremya.Integration.Tests`, Testcontainers, PostgreSQL 17): outbox в той же транзакции, аренда и два worker-а, xmin, гонки подач, dead letter → retry, миграции на старых данных, старт на пустой базе.
- **Фронт** (`frontend/tests`, Vitest): правила калькулятора, причины недоступности.
- **Документы** (`scripts/docs_check.py`, `scripts/docs_facts.py`): имена, пути, маршруты, статусы, таблицы, контейнеры, ссылки, команды и числа.
- **Сквозные** (`tests/e2e`): <!--f:e2e-->117<!--/f--> тестовых функций против поднятого стенда, включая BOLA (чужая заявка — 404, токен другой компании — 403, без токена — 401), 401 бэк-офиса, подмену файла, сбой БКИ и сверку живого OpenAPI с файлом и с Postman.
- **Коллекция Postman** (`docs/api/`) — генерируется `scripts/make_postman.py`, проверки на каждый запрос.
- **Нагрузочные** (`scripts/load_test.py`, только стандартная библиотека): 200 компаний подают заявки по 20 параллельно, результат — ниже.
- **Не сделано:** архитектурные тесты границ модулей, проверки в браузере в CI (они делались вручную скриптами Playwright: `docs/jury/tools`).

### Нагрузочный прогон конвейера (26.10.2026)

Сценарий: 200 синтетических компаний — клоны кофейни (ИП, овердрафт 0,5 млн), магазина (ИП, клиент другого банка: NEED_INFO → загрузка выписки 1С) и логистики (ООО, развитие 25 млн), по 67/67/66. Клиенты подают заявки по 20 параллельно, каждый десятый — двойным кликом (два одновременных запроса с одним Idempotency-Key). Затем клиенты раз в секунду смотрят свои заявки, как экран трекера. Время до решения — по журналу заявки (время сервера): от SUBMITTED до решения, без времени, когда заявка ждала выписку от клиента.

Стенд: `docker compose` (api, postgres, mock-external, web с лимитами памяти из compose), ноутбук AMD Ryzen 5 7535HS (6 ядер / 12 потоков), 7 ГБ ОЗУ, Docker 29.9. Worker — один экземпляр, настройки по умолчанию: `BatchSize` 20, `Concurrency` 4. Mock-external отвечает за миллисекунды: задержек реальных БКИ и ФНС в цифрах нет.

| Режим | Заявок | Отправка p50 / p95 | До решения p50 / p95 / max | Все 200 решены за | Пропускная способность | Dead letter | Дубли | 429 |
|---|---|---|---|---|---|---|---|---|
| Пауза между шагами 0 мс (как на проде), прогон 1 | 200 | 32 / 59 мс | 2,03 / 2,08 / 2,10 с | 2,8 с | ≈ 4 250 заявок/мин | 0 | 0 | 0 |
| То же, прогон 2 | 200 | 20 / 29 мс | 1,74 / 1,87 / 1,90 с | 2,5 с | ≈ 4 800 заявок/мин | 0 | 0 | 0 |
| То же, прогон 3 | 200 | 23 / 34 мс | 1,55 / 1,70 / 1,75 с | 2,3 с | ≈ 5 170 заявок/мин | 0 | 0 | 0 |
| Демо-пауза 1200 мс на шаг (как на демо-стенде) | 200 | 29 / 96 мс | 6,01 / 7,51 / 7,55 с | 8,4 с | ≈ 1 430 заявок/мин | 0 | 0 | 0 |

Итоги во всех прогонах одинаковые: кофейни и магазины — APPROVED (67 + 67, магазины — после выписки), логистика — COUNTER_OFFER (66). Все 200 заявок вышли из конвейера, ни одной в dead letter. У каждой компании ровно одна заявка: 20 двойных кликов вернули ту же заявку (16 из них дошли до уникального индекса БД, и он отбил вторую вставку). Пик ресурсов (прогон 1): api — 219 % CPU и 176 МиБ, PostgreSQL — 187 % CPU и 94 МиБ, mock-external — 67 % CPU и 43 МиБ.

Как читать: 200 заявок приходят за 0,4 с, это очередь. Worker берёт сообщения по порядку (FIFO), поэтому заявки идут по шагам почти вместе, и p50 близко к p95. Одна заявка без очереди проходит конвейер за 0,2–0,3 с (прогон на 12 заявках). Узкое место — один worker с `Concurrency` 4. Масштабирование — второй экземпляр worker-а: экземпляры делят очередь через `SKIP LOCKED` (§1, `backend/README.md`).

Повторить (свой стенд, не демо-стенд: в БД остаются синтетические заявки):

```bash
python scripts/load_test.py seed                                   # scripts/load/personas.load.json: демо + 200 клонов
COMPOSE_SUBNET=172.31.252.0/24 WEB_PROXY_IP=172.31.252.250 WEB_PORT=3100 API_PORT=8100 docker compose -p alfa-c3 -f docker-compose.yml -f scripts/load/compose.load.yml up -d --build --wait
python scripts/load_test.py run http://127.0.0.1:8100 --reset      # LOAD_STEP_DELAY_MS=1200 при up — демо-пауза
docker compose -p alfa-c3 down -v
```

Rate limit (20 заявок в минуту с одного IP) не выключали. 200 компаний — 200 разных клиентов: скрипт идёт в API напрямую (порт только на 127.0.0.1) и даёт каждому клиенту свой `X-Forwarded-For`; нагрузочный стенд доверяет своей подсети, обычный — только nginx. На 429 скрипт ждёт `Retry-After`. В этих прогонах 429 не было.

## 7. Айдентика и UX

Название — **«Альфа Вовремя»**: кредит, который приходит вовремя.

### Визуальный стиль
- **Дизайн-система Альфы `@alfalab/core-components`**: открыта под **MIT**, версия <!--f:core_components-->50.34.0<!--/f-->, React <!--f:react-->18.3.1<!--/f-->. Иконки — `@alfalab/icons-glyph`. Выглядим как «родной» модуль Альфа-Бизнеса, и жюри видит, что мы встроимся в их экосистему без переделки.
- Палитра: белый и графитовый фон, **фирменный красный только как акцент** (главная кнопка, важные статусы). Цвета статусов: зелёный (одобрено), янтарный (нужно действие), серый (в работе), красный (отказ) + иконка и текст, а не только цвет (доступность).
- Шрифт: фирменный Styrene проприетарный, его не встраиваем; используем то, что даёт конфиг core-components, иначе системный sans-serif или Inter.
- Логотип Альфы не используем как свой; в шапке пишем «прототип для Альфа Хак 2026».

### Тон и UX-правила
- Обращаемся на «вы», простым языком, без жаргона. Недоступное действие объясняет, что сделать: текстом под кнопкой и тултипом.
- **Одно главное действие на экран**; прогресс виден всегда; каждое число объяснено («почему 3,5 млн?»).
- Пустые состояния, ошибки и ожидания — это тоже контент: «ждём ответ кредитного бюро, обычно до 2 минут».
- Адаптивный веб (это не мобильное приложение, оно запрещено кейсом), клавиатурная навигация, контраст AA.

### Ключевые экраны
1. **Главная**: персональная лента, остаток и прогноз с радаром, активные заявки.
2. **Подбор**: «зачем вам деньги?» — свободный текст или плитки целей, продукты с объяснением.
3. **Калькулятор**: ползунки до лимита клиента, живое решение, причина ограничения, стоимость овердрафта одной таблицей.
4. **Заявка**: 3 шага, данные компании подставлены, согласия ставит клиент.
5. **Трекер**: этапы «как у доставки» с фактами из источников.
6. **Паспорт решения и оферта**: факторы, варианты, график платежей, подпись.
7. **Бэк-офис**: очередь, карточка со сводкой и формой контроферты, метрики пилота, лента; **демо-панель** — смена компании и сбой БКИ.

Экранов агента, центра согласий, команды компании и риск-панели нет.

### Бюджет размещения пилота

Плановая нагрузка — 100 одновременно активных агентов, 500 клиентов, серия из 200 заявок и 8 генераций в минуту на экземпляр LLM. Пороги задержки, очереди и загрузки для добавления API, worker и GPU приведены в [таблице C4](c4.md#границы-пилота).

| Ресурс (24×7) | ₽/месяц | млн ₽/год |
|---|---:|---:|
| CPU для API и worker, PostgreSQL, S3, резервные копии и наблюдаемость | 400 000 | 4,8 |
| Два GPU-сервера для модели с открытыми весами, по 300 000 ₽ | 600 000 | 7,2 |
| Итого | 1 000 000 | 12,0 |

**[Допущение]** Распределение бюджета на 26.11.2026. **Базовый бюджет пилота — работа по правилам, примерно 400 000 ₽/месяц**; два GPU — опция после пилота, если модель подтвердит пользу (расчёт — в разделе «Масштаб LLM» ниже). Дополнительная GPU-реплика увеличит бюджет на 300 000 ₽/месяц. Для пилота подставим внутренние тарифы банка и замеренную загрузку. В `infra_cost` модели заложен полный 1 млн ₽/мес вместе с GPU — NPV посчитан с запасом. Команда сопровождения учтена отдельно, 30 млн ₽/год. [Параметры модели](../business/model.py)

### Масштаб LLM (P11)

**Что уже в коде.** `OllamaLlmClient` держит `MaxConcurrent = 2` слота на экземпляр API и тайм-аут `TimeoutSeconds = 30`. Очереди к модели нет: если оба слота заняты, ответ сразу строится по правилам («Модель занята. Используем ответ по правилам»), а после сбоя модель на `CooldownSeconds` не вызывается. Методы с LLM закрыты лимитом `assistant` — 30 обращений в минуту на адрес. Поэтому рост нагрузки на модель снижает долю ответов модели, но не останавливает сценарий.

**Измерено.** На стенде организаторов (8 CPU, без GPU) Qwen3 4B Instruct не укладывается в тайм-аут: 0 из 40 ответов дала модель, все 40 — правила. На RTX 4050 — 28 из 40, p95 2,40 с ([J17](jury/J17.md)). Поэтому на стенде организаторов ИИ работает в режиме правил.

**Расчёт пика [допущение].** 100 агентов × 10 обращений к модели в день (подбор, подсказка, предложение условий) и 500 клиентов × 2 вопроса ассистенту в день — 2 000 генераций в день. Агенты работают 8 часов, клиенты — 12, в пиковый час — втрое больше среднего:

| Кто | Генераций в день | Среднее в минуту | Пик в минуту |
|---|---:|---:|---:|
| Агенты | 1 000 | 2,1 | 6,3 |
| Клиенты | 1 000 | 1,4 | 4,2 |
| **Итого** | 2 000 | 3,5 | **10,5** |

При плане 8 генераций в минуту на экземпляр ([C4](c4.md#границы-пилота)) пику пилота нужны **2 экземпляра** — это два GPU в бюджете выше. Для 1 000 агентов пик ≈ 75 в минуту, то есть 10 экземпляров. Столько GPU не держим, а снижаем нагрузку:

1. **Кэш по шаблонам.** Подсказка агенту строится из набора проверок черновика: одинаковый набор → один пересказ. Ключ — состав и статусы проверок, без данных клиента.
2. **Очередь для неспешного.** Сводка аналитику и объяснение решения не нужны мгновенно: их можно считать в worker и показывать, когда готовы.
3. **Режим правил как основной.** Решение, суммы и шаги не зависят от модели. При нехватке GPU модель отвечает только там, где пересказ полезнее шаблона.
4. **Лимит на агента.** Сейчас `assistant` считает запросы на адрес. Для пилота разделить лимит по агенту, как `mandates`.

**Стоимость.** GPU-сервер — 300 000 ₽ в месяц, при 8 генерациях в минуту 24×7 это до 345 600 генераций, ≈ 0,9 ₽ за генерацию при полной загрузке. При нагрузке пилота (≈ 60 000 генераций в месяц на два сервера) — ≈ 10 ₽ за генерацию, **≈ 10 ₽ за обращение, 10 000 ₽ за тысячу**. Поэтому базовый бюджет пилота — 400 тыс. ₽/мес без LLM. GPU (600 тыс. ₽/мес) — опция после пилота, если замер покажет, что пересказ моделью нужен агентам и клиентам.

## 8. Структура репозитория

```
alpha_hack/
├── README.md                 # запуск, роли, проверка сценариев
├── THIRD_PARTY_NOTICES.md
├── docker-compose.yml        # шлюзы, API, worker, jobs, S3, mock-external; профили ai и obs
├── .env.example
├── .github/workflows/ci.yml
├── deploy/                   # TLS, PostgreSQL публичного стенда, наблюдаемость, резервные копии
├── backend/
│   ├── src/                  # Domain, Application, Infrastructure, Api, MockExternal
│   └── tests/                # Domain, Application, Integration, TestKit
├── frontend/                 # React + TS + Vite + core-components; tests — Vitest
├── ml/                       # обучение и проверка скоркарты
├── business/                 # экономика решения
├── marketing/                # баннеры, афиши, дизайн карт
├── scripts/                  # e2e, нагрузка, OpenAPI, Postman, сверка документов с кодом
├── seed/                     # демо-компании (персоны)
└── docs/                     # архитектура, бизнес-модель, расхождения v3.0, план, жюри, API, презентация
```

## Источники
- [`@alfalab/core-components` на npm (MIT)](https://www.npmjs.com/package/@alfalab/core-components), [GitHub core-ds/core-components](https://github.com/core-ds/core-components), [jsDelivr](https://www.jsdelivr.com/package/npm/@alfalab/core-components?tab=files)
- [Sostav: новый логотип и шрифт Альфа-Банка (Styrene)](https://www.sostav.ru/publication/alfa-bank-ofitsialno-predstavil-novyj-logo-i-firmennyj-shrift-37056.html)
- [Положение ЦБ № 851-П (ссылается на ГОСТ Р 57580.1)](https://www.kontur-extern.ru/info/normativ/document/1/491056-polozhenie-tsb-rf-ot-30-01-2025-n-851-p), [Yandex Cloud: ГОСТ Р 57580](https://yandex.cloud/ru/security/standards/gost-p-57580)
- [OWASP API Security Top 10 (рус.)](https://owasp.org/API-Security/editions/2019/ru/0x01-about-owasp/), [OWASP ASVS (обзор)](https://secureframe.com/frameworks-glossary/owasp-asvs.md)
- [Habr: микросервисы в банке, Java/Kotlin](https://habr.com/ru/hubs/java/articles/page84)
