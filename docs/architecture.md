# Архитектура, ООП, безопасность, айдентика

> Состояние на 24.11.2026, финал: агентский канал — раздел 2.8. План работ — [final-plan.md](final-plan.md).
> **Как читать.** Блок «Реализовано», раздел 1 (кроме таблицы «Целевая архитектура пилота»), разделы 2.4–2.8, 3 (колонка «В прототипе»), 6 и 8 описывают то, что есть в коде. Разделы 2.1–2.3 и 9 — план команды от 20.10.2026, до выбора .NET; там встречаются Spring-названия.

### Реализовано в прототипе

| Слой | Что есть | Где |
|---|---|---|
| Фронт | React 18 + TS + `@alfalab/core-components`; лендинг, регистрация по ИНН, кабинет, бэк-офис, ИИ-ассистент. Живой трекер заявки с фактами из каждого источника, лента с анимированной перестройкой под клиента, воронка конвейера в бэк-офисе, форма условий андеррайтера и вторая подпись, «Требуют внимания» с перезапуском шага, экраны «Метрики пилота» (доля без человека, время до решения, конверсия радара, PSI) и «Лента клиентов» для маркетинга; анимации учитывают `prefers-reduced-motion` | `frontend/` |
| API | ASP.NET Core 10 Minimal API, OpenAPI + Scalar, problem+json, rate limit (X-Forwarded-For только от внутренней сети), CORS, заголовки безопасности, health checks, проверка владельца заявки. **Бэк-офис — вход сотрудника** (bearer-токен, роли underwriter и marketing), автор решения в журнале — из токена | `backend/src/AlfaVovremya.Api` |
| Домен | Агрегат заявки с таблицей переходов, ИНН с контрольной суммой, прогноз денежного потока. Движок решений по слоям (§2.7): стоп-факторы (в т. ч. банкротство, приостановка счетов, ФССП) → **обученная скоркарта** (балл, PD, грейд) → **DSCR** по меньшему из потоков (отраслевая маржа ФНС и фактический поток счёта или разобранной выписки 1С/CSV) с учётом собственных обязательств клиента в банке → кредитная политика продукта (ставка и авторешение по ожидаемым потерям PD × LGD, лимит на клиента, LTV залога, один овердрафт на клиента) → контрпредложение перебором сетки «сумма × срок × поручительство». Решения аналитика от 50 млн ₽ — две подписи | `backend/src/AlfaVovremya.Domain` |
| ML | Генератор синтетики с известными «истинными» коэффициентами, монотонный WoE-биннинг, логрегрессия, шкала PDO. Gini вне времени 0,50 (потолок 0,57), PSI 0,008, калибровка вне времени с тестом Хосмера–Лемешова и биномиальным тестом по грейдам и хвостам (2+ просрочки, нет кредитной истории), совпадение баллов .NET и Python на 300 контрольных заявках. Та же методика проверена на 700 тыс. реальных кредитов SBA 7(a): утечки найдены и исключены, бустинг не лучше скоркарты, кризис 2008 года показывает необходимость мониторинга PSI | `ml/`, отчёты [`ml/report.md`](../ml/report.md), [`ml/sba_report.md`](../ml/sba_report.md) |
| Агентский канал | **На сервере готово:** черновик агента и подтверждение клиентом (`LoanApplication`), доступ агента к клиенту (`AgentMandate`), права на каждое действие (`AgentMandateService`), «чей ход» для трёх ролей (`NextSteps`), уведомления, вознаграждение, метрики агентов, подсказка агенту. **Заглушки:** вход агента и методы `/agent` (401/403/501). **Нет:** кабинет агента и экраны клиента для заявок агента | `Domain/Agents`, `Application/Agents`, `Application/Notifications`, раздел 2.8 |
| Рекомендатор | Правила допустимости (цель, сумма, залог, госпрограммы) → шанс одобрения тем же движком × ценность для клиента → ранжирование с объяснением и «ничего не подходит». Свободный текст разбирает LLM по JSON-схеме (structured outputs), числа сверяются с правилами | `Application/Recommendations` |
| Конвейер | Transactional outbox в Postgres; worker берёт сообщения в аренду (`LockedUntil`, `FOR UPDATE SKIP LOCKED`), шаги идут параллельно вне транзакции, результат — короткая транзакция с xmin; повтор с backoff, кэш частичного снимка (повтор зовёт только упавшие источники), dead letter → «Требуют внимания» и перезапуск аналитиком; идемпотентные шаги | `Infrastructure/Pipeline` |
| Интеграции | HTTP-адаптер с retry, timeout и circuit breaker к mock-external (ЕГРЮЛ, ПБ, ГИР БО, БКИ, РКО, имитация сбоев) | `Infrastructure/External`, `AlfaVovremya.MockExternal` |
| ИИ | Ollama + Qwen3-4B-Instruct (open weights): роутер инструментов, пересказ проверенного черновика с проверкой фактов, агентный tool calling для нераспознанных вопросов, объяснение решения, сводка андеррайтеру; режим правил без LLM | `Application/Ai`, `Infrastructure/Ai` |
| Данные | PostgreSQL 17, миграции EF Core, jsonb-снимки, xmin, частичный уникальный индекс «одна открытая заявка на продукт», содержимое документов с SHA-256 | `Infrastructure/Persistence` |
| Тесты | 596 тестов (xUnit v3), из них 60 интеграционных: PostgreSQL в Testcontainers и HTTP-тесты API; 11 e2e-сценариев, включая сверку живого OpenAPI с файлом и с Postman | `backend/tests`, `scripts/`, `docs/api/` |
| Спроектировано, не реализовано | Вход клиента через OIDC и step-up при подписи (сейчас кабинет закрыт паролем компании и токеном с ИНН), OIDC банка вместо демо-учётки аналитика, hash-chain аудит, объектное хранилище для файлов, разбор PDF-выписок, проверка поручительства через API Корпорации МСП, отчёт оценщика залога | §3 |
> Рабочее название продукта: **«Альфа Вовремя»** (кредит, который приходит вовремя); варианты см. в §7.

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

- **Модульный монолит**: один деплой ядра. Внутри строгие модули (bounded contexts) с явными публичными API, общаются **доменными событиями через outbox**. Любой модуль потом выносится в отдельный сервис без переписывания логики.
- **Гексагональная архитектура (ports & adapters)** в каждом модуле: домен не знает о БД, HTTP и моках. Внешний мир подключается адаптерами.
- **Отдельные процессы только там, где это оправдано**: моки внешних систем (имитируют чужие системы) и локальная LLM (другой рантайм и гигабайты весов, профиль `ai`).

### Контейнеры (docker compose, как реализовано)

```mermaid
flowchart LR
  subgraph Browser
    WC[Кабинет клиента<br/>React + TS + @alfalab/core-components]
    BO[Бэк-офис: андеррайтер, маркетинг<br/>тот же SPA, вход сотрудника]
  end
  GW[web: nginx-unprivileged<br/>статика SPA, прокси /api, X-Request-Id,<br/>заголовки безопасности]
  subgraph Core["api: ASP.NET Core, модульный монолит"]
    direction TB
    EP[Api: Minimal API, роли, rate limit,<br/>problem+json, OpenAPI]
    APP[Application: сервисы заявок, ленты,<br/>метрик, подбора, ассистента]
    DOM[Domain: агрегат заявки + state machine,<br/>DecisionEngine, CreditPolicy, скоркарта]
    INF[Infrastructure: EF Core, outbox,<br/>OutboxWorker, OutboxCleaner, адаптеры]
  end
  MK[mock-external<br/>ЕГРЮЛ/ЕГРИП, ГИР БО, ФНС, ЕФРСБ, ФССП,<br/>БКИ, РКО + имитация сбоев]
  AI[ollama, профиль ai<br/>Qwen3-4B-Instruct]
  PG[(PostgreSQL 17<br/>заявки, outbox, документы,<br/>лента, ключи Data Protection)]
  WC & BO --> GW --> EP
  EP --> APP --> DOM
  APP --> INF
  INF --> PG
  INF -- HTTP + Polly: retry, timeout,<br/>circuit breaker --> MK
  INF -. JSON-схема, при сбое — правила .-> AI
```

| Контейнер | Что внутри и зачем отдельно |
|---|---|
| `web` | nginx без root (uid 101), файловая система только для чтения; отдаёт SPA и проксирует `/api` |
| `api` | API и фоновый `OutboxWorker` в одном процессе (`Pipeline:RunWorker`). Worker можно поднять вторым экземпляром: экземпляры делят очередь через `SKIP LOCKED` |
| `mock-external` | имитация чужих систем с задержками и переключателем сбоев (`/demo/faults`) |
| `postgres` | все данные, включая файлы документов (`document_contents`) и ключи Data Protection |
| `ollama` | только `--profile ai`: базовый запуск не требует гигабайтов весов, ассистент работает на правилах |

Порты — только на `127.0.0.1`, у каждого сервиса `mem_limit` (стенд без ИИ — около 1,7 ГБ).

### Как идёт заявка (последовательность, как реализовано)

```mermaid
sequenceDiagram
  participant C as Кабинет (SPA)
  participant API as api
  participant DB as PostgreSQL (+outbox)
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

**Ключевые enterprise-приёмы (все есть в коде):**
- **Transactional outbox**: изменение статуса и сообщение пишутся атомарно. Очередь живёт в PostgreSQL (`UPDATE … WHERE Id IN (SELECT … FOR UPDATE SKIP LOCKED)`), аренда и паузы — по `now()` БД. Kafka — шаг масштабирования.
- **Идемпотентность**: `Idempotency-Key` на подаче (повтор — 200 и та же заявка, ключ сверяет цель, залог и согласия), уникальные индексы на ключ и на одну открытую заявку на продукт.
- **Retry + timeout + circuit breaker** (Polly, `AddStandardResilienceHandler`) — свой конвейер и свой предохранитель на каждый источник (`SelectPipelineBy`: egrul, pb, girbo, bki, rko): сбой БКИ не размыкает ЕГРЮЛ. POST повторяется только с `Idempotency-Key` — лишний запрос в БКИ попадёт в кредитную историю. Частичный снимок — повторно опрашиваются только упавшие источники.
- **Optimistic locking** (`xmin`) на агрегате заявки: два аналитика не перезапишут друг друга, конфликт не тратит попытку outbox.
- **Correlation-ID** `X-Request-Id` от nginx до ответа, в scope логов и в `traceId` problem+json.
- **Health/readiness**: `/health/ready` проверяет БД и mock-external (источник недоступен — `Degraded`, 200), `depends_on: condition: service_healthy` в compose.
- **Метрики Prometheus** (`/metrics`): глубина outbox и возраст самого старого сообщения, dead letter, зависшие заявки, состояние предохранителя по источнику, решения по исходам (`alfa_*`).

### Стек (как реализовано)

> **Решение (20.10.2026):** бэкенд — **.NET 10 / ASP.NET Core** вместо Java/Spring: на машине команды есть .NET SDK, C# знаком по курсу ООП, архитектура та же.

| Слой | Выбор | Почему |
|---|---|---|
| Backend | **.NET 10, ASP.NET Core Minimal API**, EF Core + Npgsql, Polly (Microsoft.Extensions.Http.Resilience), Data Protection | Строгая ООП, зрелые библиотеки, быстрый старт в контейнере |
| Сборка и lock | `packages.lock.json` (NuGet, `RestoreLockedMode`), `package-lock.json`, `requirements.txt` | Требование кейса о фиксации версий |
| Frontend | **React 18 + TypeScript + Vite + `@alfalab/core-components`** (MIT) | Нативный вид продукта Альфы, см. §7 |
| БД | PostgreSQL 17 | JSONB для снимков ответов внешних источников, `SKIP LOCKED` для очереди |
| Файлы | В PostgreSQL (`document_contents`, SHA-256) | Один сервис данных на демо; в пилоте — S3-совместимое хранилище |
| Auth | Бэк-офис: вход сотрудника, bearer-токен Data Protection, роли `underwriter`, `marketing`. Кабинет: пароль компании → токен роли `client` с ИНН | Кейс запрещает SMS; подробно — §3 |
| ИИ | Ollama + Qwen3-4B-Instruct (Apache 2.0), ответ по JSON-схеме; без модели — правила | Только open-weights (ограничение кейса) |
| ML | Python 3.13, scikit-learn, scipy: WoE + логрегрессия, валидация на SBA | `ml/`, воспроизводится `ml/train.py` |
| Тесты | xUnit v3, Testcontainers (PostgreSQL), WebApplicationFactory, e2e-скрипт, Postman/newman, Playwright-проверки вручную | См. §6 |

### Целевая архитектура пилота (ещё не сделано)

| Что | Зачем |
|---|---|
| OIDC банка (Keycloak или корпоративный IdP) вместо пароля компании, step-up на подпись | Сейчас клиент входит по паролю компании: SMS кейс запрещает |
| S3-совместимое хранилище документов, антивирус | Файлы растут, в БД им не место |
| Kafka вместо outbox-очереди в PostgreSQL | Масштаб выше одного кластера БД |
| OpenTelemetry, Grafana; алерты по метрикам `/metrics` (глубина outbox, dead letter) | Метрики уже есть, нет трассировки, дашбордов и алертов |
| CI: gitleaks, SBOM (CycloneDX), e2e и браузерные проверки в CI | Сейчас CI — build, тесты с Testcontainers, фронт, скоркарта, compose, Trivy |

## 2. Доменная модель и ООП

### 2.1 Модули (bounded contexts) и их ответственность

| Модуль | Агрегаты / главные классы | Публикует события |
|---|---|---|
| `company` | `Company`, `Inn`, `Ogrn`, `Okved`, `CompanyMember` (роль и полномочия, МЧД) | `CompanyProfileUpdated` |
| `product-catalog` | `CreditProduct`, `ProductLimits`, `ProductPolicyRef` | — |
| `application` | **`LoanApplication`** (корень агрегата), `ApplicationStatus`, `RequestedTerms`, `ConsentSet` | `ApplicationSubmitted`, `ApplicationStatusChanged`, `InfoRequested` |
| `enrichment` | `EnrichmentStep`, `CompanyRegistryPort`, `CreditBureauPort`, `TurnoverPort`, `FinancialStatementsPort`, `EnrichmentSnapshot` | `EnrichmentCompleted` |
| `decision-engine` | `Scorecard`, `ScoringFactor`, `DecisionPolicy`, `StopFactorRule`, `Decision`, `ReasonCode`, `PolicyVersion` | `DecisionMade` |
| `offer` | `Offer`, `OfferFactory`, `RepaymentSchedule`, `AnnuityCalculator` | `OfferAccepted` |
| `cashflow` | `CashflowForecast`, `ForecastModel`, `CashGap` | `CashGapDetected` |
| `feed` | `FeedItem`, `FeedRanker`, `RankingSignal`, `Explanation` | — |
| `documents` | `Document`, `DocumentType`, `FileScanner` | `DocumentUploaded` |
| `audit` | `AuditRecord` (hash chain) | — |

Модули видят друг друга **только через публичные интерфейсы** (`*.api`-пакеты). В прототипе это соблюдается слоями проектов .NET (Domain не ссылается на Application и Infrastructure — проверяет компилятор); отдельного архитектурного теста (NetArchTest) пока нет — он в плане, см. §6.

### 2.2 Где какие принципы и паттерны (для защиты на питче)

| Принцип или паттерн | Где применяем | Что это даёт |
|---|---|---|
| **Инкапсуляция** | `LoanApplication` не имеет сеттера статуса: только методы `submit()`, `requestInfo()`, `approve()`, `reject()`, которые проверяют допустимость перехода | Невалидный переход невозможен на уровне кода, а не «по договорённости» |
| **Value Objects** (неизменяемые) | `Money`, `Inn` (с проверкой контрольной суммы), `Ogrn`, `Term`, `InterestRate`, `Percent` | Нельзя сложить рубли со сроком; валидация в одном месте |
| **State** | `ApplicationStatus` + таблица допустимых переходов | Диаграмма состояний из ТЗ = код |
| **Strategy** | `DecisionPolicy` на продукт (`ExpressLoanPolicy`, `OverdraftPolicy`, `SecuredLoanPolicy`); `ForecastModel`; `FeedRanker` | «Одна оценка риска → разные условия для разных продуктов» (слайд 14) |
| **Composite** | `Scorecard` = набор `ScoringFactor` | Новый фактор = новый класс, движок не меняется (**OCP**) |
| **Chain of Responsibility / Specification** | `StopFactorRule` (ликвидация, текущая просрочка, бизнес < N мес.) | Правила независимы, их легко тестировать и включать в конфиг |
| **Ports & Adapters** | `CreditBureauPort` ← `MockCreditBureauAdapter` / (будущий) `NbkiAdapter` | **DIP**: домен зависит от абстракции; моки заменяются на реальные без правок домена |
| **Decorator** | `ResilientCreditBureau` (retry/circuit breaker) поверх любого адаптера; `CachingCompanyRegistry` | Надёжность добавляется, а не вшивается |
| **Null Object / Fallback** | `TemplateExplainer` вместо `LlmExplainer` при недоступности ИИ | Основной сценарий не зависит от ИИ |
| **Factory** | `OfferFactory` (из `Decision` + `CreditProduct`), `ApplicationFactory.fromCashGap(...)` | Сложное создание в одном месте |
| **Observer / Domain Events** | `ApplicationStatusChanged` → лента, уведомления, аудит | Модули не связаны напрямую |
| **Template Method** | `EnrichmentStep.execute()`: общий каркас (таймаут, снимок, аудит) + абстрактный `fetch()` | Одинаковое поведение всех источников |
| **Repository** | `LoanApplicationRepository` (интерфейс в домене, JPA-реализация в инфраструктуре) | Домен не знает о БД |
| **SRP / ISP** | Узкие порты: `CompanyRegistryPort` ≠ `FinancialStatementsPort` | Мок реализует только нужное |
| **LSP** | Любой `ScoringFactor` возвращает `FactorResult` в одном контракте; тест-контракт общий для всех реализаций | Подстановка без сюрпризов |

### 2.3 Набросок ключевых классов

```java
// Value object: неизменяемый, валидирует себя сам
public record Inn(String value) {
    private static final int[] K10 = {2, 4, 10, 3, 5, 9, 4, 6, 8};
    private static final int[] K11 = {7, 2, 4, 10, 3, 5, 9, 4, 6, 8};
    private static final int[] K12 = {3, 7, 2, 4, 10, 3, 5, 9, 4, 6, 8};

    public Inn {
        if (value == null || !value.matches("\\d{10}|\\d{12}") || !checksumOk(value))
            throw new InvalidInnException(value);
    }

    public boolean isIndividualEntrepreneur() { return value.length() == 12; }

    private static boolean checksumOk(String v) {
        if (v.length() == 10) return digit(v, K10) == v.charAt(9) - '0';
        return digit(v, K11) == v.charAt(10) - '0' && digit(v, K12) == v.charAt(11) - '0';
    }

    private static int digit(String v, int[] k) {
        int s = 0;
        for (int i = 0; i < k.length; i++) s += k[i] * (v.charAt(i) - '0');
        return s % 11 % 10;
    }
}

// Корень агрегата: статус меняется только через поведение
public class LoanApplication {
    private final ApplicationId id;
    private final CompanyId companyId;
    private ApplicationStatus status = ApplicationStatus.DRAFT;
    private RequestedTerms terms;
    private final List<DomainEvent> events = new ArrayList<>();
    @Version private long version;

    public void submit(ConsentSet consents, Clock clock) {
        if (!consents.covers(Consent.CREDIT_BUREAU, Consent.PERSONAL_DATA))
            throw new MissingConsentException();
        moveTo(ApplicationStatus.SUBMITTED, clock);
    }

    public void applyDecision(Decision decision, Clock clock) {
        moveTo(decision.outcome().targetStatus(), clock);
    }

    private void moveTo(ApplicationStatus next, Clock clock) {
        status.assertCanMoveTo(next);            // таблица переходов в enum
        var prev = status;
        status = next;
        events.add(new ApplicationStatusChanged(id, prev, next, clock.instant()));
    }
}

// Strategy + Composite: скоринг расширяется новыми классами, а не if-ами
public interface ScoringFactor {
    FactorResult evaluate(ScoringContext ctx);   // баллы + ReasonCode
}

public interface DecisionPolicy {
    boolean supports(CreditProduct product);
    Decision decide(ScoreResult score, ScoringContext ctx, PolicyVersion version);
}
```

### 2.4 Диаграмма состояний заявки (как реализовано)

Строго по таблице `StatusTransitions` (`backend/src/AlfaVovremya.Domain/Applications/ApplicationStatus.cs`). Статусы, которые двигает конвейер (worker через outbox): SUBMITTED, VALIDATION, ENRICHMENT, SCORING, SIGNING. Остальные — действия клиента или андеррайтера.

```mermaid
stateDiagram-v2
  [*] --> SUBMITTED: клиент отправил (согласия, Idempotency-Key)
  [*] --> DRAFT: агент создал черновик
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

Заявка клиента создаётся сразу отправленной (`SUBMITTED`), заявка агента начинается с `DRAFT`. До подтверждения (`DRAFT`, `AWAITING_CLIENT`) она не занимает лимит и продукт клиента, не видна банку и не идёт в конвейер; после `SUBMITTED` конвейер один для обоих каналов. Просроченная оферта закрывается в `CANCELLED`. **Целевое (не реализовано):** `EXPIRED` для неакцептованной оферты, эскалация в `MANUAL_REVIEW` при долгой недоступности источника.

### 2.5 Модель данных (как реализовано, миграции `Initial` … `AgentChannel`)

```mermaid
erDiagram
  loan_applications ||--o{ application_history : "история переходов"
  loan_applications ||--o{ application_documents : "документы, метаданные"
  loan_applications ||--o{ outbox_messages : "шаги конвейера"
  application_documents ||--o| document_contents : "файл"
  feed_cards ||--o{ feed_events : "показы и клики"
  loan_applications ||--o| agent_commissions : "вознаграждение, одно"
  loan_applications {
    uuid Id PK
    bigint Number "номер A-1001"
    varchar CompanyInn "индекс"
    varchar Product
    numeric Amount
    int TermMonths
    varchar Status "индекс"
    varchar Source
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
  outbox_messages {
    bigint Id PK
    uuid ApplicationId
    timestamptz AvailableAt
    int Attempts
    timestamptz ProcessedAt
    text LastError
    varchar Step "статус, для которого шаг"
    varchar LockedBy "аренда"
    timestamptz LockedUntil
  }
```

- **Снимок данных** (`Snapshot`, jsonb) — неизменяемый ответ ЕГРЮЛ, «Прозрачного бизнеса», ГИР БО, БКИ и РКО на момент решения. **Паспорт решения** (`Decision`, jsonb) — балл, класс риска, причины, стоп-факторы, лимит, оферта, советы, версия политики, кто решил. Решение воспроизводимо.
- Уникальный частичный индекс `ux_loan_applications_open_product (CompanyInn, Product)` по открытым статусам (черновики агента не в счёт): две одновременные подачи без `Idempotency-Key` не создают две заявки.
- Компании, продукты и персоны в прототипе не хранятся в БД: компании — во «внешних системах» (mock-external, `seed/personas.json`), продукты — в коде (`ProductCatalog`).
- **Целевая модель** (при подключении реальных систем): отдельные таблицы `company`, `company_member` (роли, МЧД), `consent` (центр согласий с отзывом), `audit_record` (hash-chain), `policy_version`.

### 2.6 API (как реализовано, `/api/v1`)

Полная спецификация — [`docs/api/openapi.json`](api/openapi.json) (живая — `/openapi/v1.json`, UI — `/docs`), коллекция запросов — [`docs/api/alfa-vovremya.postman_collection.json`](api/alfa-vovremya.postman_collection.json).

| Метод | Путь | Кто |
|---|---|---|
| GET | `/products`, `/companies`, `/companies/{inn}` | клиент: каталог, демо-компании, профиль для автозаполнения |
| GET | `/companies/{inn}/cashflow` | клиент: прогноз остатка 60 дней, разрыв, предложение радара |
| GET, POST | `/companies/{inn}/feed`, `/feed/events` | клиент: лента «Для вас», собранная на сервере; показы и клики |
| POST | `/companies/{inn}/simulations` | клиент: симулятор (тот же движок, мягкий запрос БКИ, ничего не сохраняет) |
| POST | `/companies/{inn}/recommendations` | клиент: подбор продуктов по тексту или цели — разбор LLM по JSON-схеме, ранжирование P(одобрения) × ценность |
| GET, POST | `/companies/{inn}/applications` | клиент: список своих заявок, подача (`Idempotency-Key`) |
| GET | `/companies/{inn}/applications/{id}` | клиент: своя заявка; **чужая → 404** |
| POST | `/companies/{inn}/applications/{id}/documents`, `/offer/accept`, `/sign`, `/cancel` | клиент, с проверкой владельца |
| GET | `/companies/{inn}/applications/{id}/explanation` | клиент: решение простыми словами (ИИ или правила) |
| POST | `/companies/{inn}/assistant` | клиент: ИИ-ассистент |
| GET, POST | `/companies/{inn}/mandates`, `/{id}/confirm`, `/{id}/revoke` | клиент: доступы агентов — список, подтвердить, отклонить или отозвать |
| POST | `/companies/{inn}/applications/{id}/confirm`, `/return` | клиент: подтвердить заявку агента (редакция и согласия; устаревшая редакция — 409) или вернуть с комментарием |
| GET, POST | `/companies/{inn}/notifications`, `/{id}/read`, `/read` | клиент: уведомления |
| GET, POST | `/backoffice/notifications`, `/{id}/read`, `/read` | андеррайтер: уведомления, общая очередь |
| — | `/agent/…` | **заглушка:** 17 маршрутов закрыты (вход — 501), в OpenAPI не публикуются |
| GET | `/backoffice/applications`, `/backoffice/applications/{id}`, `/{id}/copilot` | андеррайтер: очередь, карточка со снимком, сводка |
| POST | `/backoffice/applications/{id}/decision` | андеррайтер: APPROVE / COUNTER_OFFER / REQUEST_INFO / REJECT; от 50 млн — вторая подпись другого сотрудника |
| GET, POST | `/backoffice/applications/attention`, `/{id}/retry` | андеррайтер: заявки после dead letter, перезапуск шага |
| GET | `/backoffice/applications/{id}/documents/{documentId}` | андеррайтер: файл выписки |
| GET | `/backoffice/metrics`, `/backoffice/me` | сотрудник: метрики пилота и PSI; свои роли |
| GET, POST | `/backoffice/feed/cards`, `/feed/cards/{id}` | маркетинг: карточки ленты |
| GET | `/ai/status` | состояние локальной LLM |
| POST, GET | `/demo/faults`, `/demo/reset`, `/demo/statements/{inn}` | только демо-стенд (`Demo:AllowReset`, по умолчанию выключено); демо-выписка 1С |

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
  G -- есть варианты --> CO[COUNTER_OFFER + до 3 вариантов]
  G -- нет --> R
```

| Слой | Класс | Что важно |
|---|---|---|
| Стоп-факторы | `IStopRule` (10 правил) | Ликвидация, банкротство (ЕФРСБ), приостановка счетов, текущая просрочка, налоговый долг, ФССП > 5% выручки, срок бизнеса, нет обязательного залога, залога не хватает на минимум продукта, уже есть овердрафт в банке |
| Модель | `Scorecard` + `ScorecardModel` (scorecard.json из `ml/train.py`) | Признак = класс `IScoringFeature`: значение и объяснение; баллы — из обученной модели. Версия модели в паспорте решения |
| Ёмкость | `DebtCapacity`, `CreditPolicy.DebtService` | DSCR и максимальный платёж по стрессовой ставке (ставка на пороге PD продукта + 1 п. п.); у овердрафта — проценты на лимит, без аннуитета |
| Политика | `CreditPolicy` (`policy-2026.10.10`), поля `MaxPdAuto`/`MaxPdManual` продукта | EL = PD × LGD (45% без залога, 35% с залогом, поручительство МСП закрывает 50%); авторешение — EL в аппетите продукта, одобрение только за счёт поручительства — к аналитику; ставка = база + (EL − 0,9%) × 1,5; DSCR ≥ 1,25 для всех; долг клиента ≤ 4 × годовой поток и ≤ 150 млн ₽; LTV 70% недвижимость, 50% оборудование; плавающие ставки кредитов из БКИ — в стрессе +1 п. п.; контрпредложение без человека — только если вариант прошёл бы авторешение (лимит, EL, поручительство), иначе заявка у аналитика, а варианты — подсказка ему; в долг клиента входят и заявки в работе на другие продукты; выписка другого банка: месяцы вне выписки — по худшему месяцу, без переводов со своих счетов и выдач кредитов, приход без НДС выше 1,3 × выручки — к аналитику, выписка без отчётности для сверки — к аналитику, лизинг из выписки — расход; оферта действует 30 дней; авторешение равно решению без залога и поручительства со слов клиента (иначе — аналитик); лимит авторешения и «четыре глаза» (от 50 млн) — по совокупному долгу клиента в банке |
| Контрпредложение | `DecisionEngine.Assessment.CounterOffers` | Каждый вариант заново проходит модель и политику; показываются только варианты, которые дают больше денег, чем основной |

### 2.8 Агентский канал (как реализовано)

Агент за вознаграждение помогает **действующему** клиенту банка оформить кредит. Готовит агент, решает клиент, рассматривает банк.

```mermaid
sequenceDiagram
  participant A as Агент
  participant C as Клиент
  participant B as Банк
  A->>C: запрос доступа (права, срок)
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
  B->>A: после выдачи — вознаграждение, одно на заявку
```

**Права** — проверяются на сервере:

| Действие | Агент | Клиент | Аналитик |
|---|---|---|---|
| Запросить доступ к клиенту банка | да | — | — |
| Подтвердить, отклонить, отозвать доступ | нет | да | — |
| Подготовить, изменить, отправить, удалить черновик | свой, по действующему доступу | — | — |
| Подтвердить или вернуть заявку, дать согласия | нет | да | — |
| Загрузить документ по запросу банка | по своей заявке | да | — |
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
| Вознаграждение | 0,5% от выданной суммы, не больше 150 000 ₽ — **гипотеза**. Не зависит от ставки: агенту не выгодно продавать дорогое. Начисляется в транзакции выдачи, уникальный индекс по заявке | `CommissionPolicy`, `AgentCommission` |
| Метрики | Отправлено, подтверждено, возвраты, отказы, время до подтверждения — всего и по агентам | `AgentChannelMetrics` |
| Подсказка агенту | Что подготовить. Правила; LLM только переписывает, выдуманные цифры или потерянный пункт — показываем правила. Причин отказа и оценок банка на входе нет | `AgentCopilot` |

**Реализовано, смоделировано, в планах**

| Реализовано (код и тесты) | Смоделировано | В работе и планах |
|---|---|---|
| Доступы, черновики, подтверждение, редакции, права, «чей ход», уведомления, вознаграждение, метрики, подсказка; API клиента и банка | Каталог агентов (`StubAgentDirectory`: два агента в коде), действия агентов в демо-данных (`DemoData`), ставка вознаграждения, выплата агенту | Вход агента (A4), методы `/agent` (A5), кабинет агента (B1–B5), экраны клиента (B6), колокольчик (B9); в пилоте — OIDC, договор с агентом, выплаты |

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
| **Один движок для симулятора, конвейера и бэктеста** | Прямо закрывает критерий «согласованность модулей»; невозможно «обещать в калькуляторе одно, а решить другое» |
| **Объяснимость** | Банку нужно объяснять отказы; клиенту нужно понимать. Паспорт решения + версия политики + снимки данных |
| **Enterprise без оверинжиниринга** | Outbox, идемпотентность, retry, аудит, RBAC/BOLA, CI с Trivy, при этом один `docker compose up` |
| **Чистая ООП-модель** | Расширение через новые классы (факторы, политики, адаптеры), это легко защищать и показывать в коде |
| **Нативный вид Альфы** | `@alfalab/core-components`: прототип выглядит как часть их экосистемы |
| **ИИ там, где он полезен, с fallback** | Не «чат ради чата»; работает и без GPU |

### Слабые (и как закрываем)
| Слабость | Риск | Митигация |
|---|---|---|
| Скоркарта обучена на синтетике | «Модель ничего не знает о реальных заёмщиках» | Генератор с заданными коэффициентами доказывает, что конвейер обучения их восстанавливает; на реальных данных тот же `ml/train.py` обучается на истории выдач, `ml/report.md` — основа валидации |
| Синтетические обороты делают прогноз «идеальным» | Радар выглядит подстроенным | Добавляем шум и нерегулярные платежи; показываем доверительный интервал и честно говорим об ограничении |
| Модульный монолит, а не микросервисы | «Не масштабируется» | Показываем границы модулей (проекты Domain → Application → Infrastructure), события через outbox и план выноса (cashflow и decision-engine первыми) |
| Широкий скоуп у команды из 3 человек | Не успеть P0 | Жёсткие приоритеты P0 → P1 → P2; фича-флаги, чтобы недоделанное скрывалось, а не ломало демо |
| LLM тяжёлая для ПК жюри | Медленно или не запускается | `--profile ai`, модель ≤ 8B Q4, шаблонный fallback; демо-видео как запасной вариант |
| Keycloak утяжеляет запуск | Долгий старт | Realm import, healthcheck; в README точное время старта |
| Шрифт и логотип Альфы — их собственность | Юридическая аккуратность | Только MIT-компоненты; фирменный шрифт не встраиваем (fallback-шрифт); пометка «прототип для Альфа Хак» |
| Нет реальной ЭП и HSM | Безопасность «не до конца» | Явно в README: что симулировано, что в roadmap |

## 6. Качество и тесты

Как реализовано (`backend/tests`, `scripts/`):
- **Доменные** (`AlfaVovremya.Domain.Tests`): таблица переходов статусов, стоп-факторы, признаки скоркарты и монотонность, политика (EL, ставка, стресс, LTV, лимит на клиента), совпадение баллов .NET и Python на 300 контрольных заявках.
- **Прикладные** (`AlfaVovremya.Application.Tests`): конвейер для каждой персоны на фейках, ручное решение, «четыре глаза», выписка, рекомендатор, идемпотентность.
- **Интеграционные** (`AlfaVovremya.Integration.Tests`, Testcontainers, PostgreSQL 17): outbox в той же транзакции, аренда и два worker-а, xmin, гонки подач, dead letter → retry, миграции на старых данных, старт на пустой базе.
- **Сквозные** (`scripts/e2e_smoke.py`): 11 сценариев против поднятого стенда, включая BOLA (чужая заявка — 404, токен другой компании — 403, без токена — 401), 401 бэк-офиса, подмену файла, сбой БКИ и сверку живого OpenAPI с файлом и с Postman.
- **Коллекция Postman** (`docs/api/`) — генерируется `scripts/make_postman.py`, проверки на каждый запрос.
- **Нагрузочные** (`scripts/load_test.py`, только стандартная библиотека): 200 компаний подают заявки по 20 параллельно, результат — ниже.
- **Не сделано:** архитектурные тесты зависимостей слоёв, e2e в браузере в CI (браузерная проверка 390/1440 и axe делались вручную скриптами Playwright).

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
WEB_PORT=3100 API_PORT=8100 docker compose -p alfa-c3 -f docker-compose.yml -f scripts/load/compose.load.yml up -d --build --wait
python scripts/load_test.py run http://127.0.0.1:8100 --reset      # LOAD_STEP_DELAY_MS=1200 при up — демо-пауза
docker compose -p alfa-c3 down -v
```

Rate limit (20 заявок в минуту с одного IP) не выключали. 200 компаний — 200 разных клиентов: скрипт идёт в API напрямую (порт только на 127.0.0.1, запрос приходит из сети docker, а это доверенный прокси) и даёт каждому клиенту свой `X-Forwarded-For`. На 429 скрипт ждёт `Retry-After`. В этих прогонах 429 не было.

## 7. Айдентика и UX

### Название (на выбор команды)
- **«Альфа Вовремя»**: кредит, который приходит вовремя (главная идея радара).
- **«Альфа Навигатор»**: подбор, симулятор и сопровождение.
- **«Пульс бизнеса»**: акцент на денежном потоке и ленте.

### Визуальный стиль
- **Дизайн-система Альфы `@alfalab/core-components`**: открыта под **MIT**, версия 50.36.0 обновлена 19.10.2026, поддерживает React 16–19. Иконки берём из `@alfalab/icons`. Выглядим как «родной» модуль Альфа-Бизнеса, и жюри видит, что мы встроимся в их экосистему без переделки.
- Палитра: белый и графитовый фон, **фирменный красный только как акцент** (главная кнопка, важные статусы). Цвета статусов: зелёный (одобрено), янтарный (нужно действие), серый (в работе), красный (отказ) + иконка и текст, а не только цвет (доступность).
- Шрифт: фирменный Styrene проприетарный, его не встраиваем; используем то, что даёт конфиг core-components, иначе системный sans-serif или Inter.
- Логотип Альфы не используем как свой; в шапке пишем «прототип для Альфа Хак 2026».

### Тон и UX-правила
- Обращаемся на «вы», простым языком, без жаргона. Банковские термины (ПСК, аннуитет, ковенант) снабжаем подсказкой-глоссарием по наведению.
- **Одно главное действие на экран**; прогресс виден всегда; каждое число объяснено («почему 3,5 млн?»).
- Пустые состояния, ошибки и ожидания — это тоже контент: «ждём ответ кредитного бюро, обычно до 2 минут».
- Адаптивный веб (это не мобильное приложение, оно запрещено кейсом), клавиатурная навигация, контраст AA.

### Ключевые экраны
1. **Главная**: персональная лента + виджет денежного потока с радаром + активные заявки.
2. **Подбор**: «зачем вам деньги?» (свободный текст или плитки целей) → 2–3 продукта с объяснением.
3. **Симулятор**: ползунки + живой исход + факторы.
4. **Заявка**: 3 шага, предзаполнено, счётчик «вы ввели 4 поля из 38».
5. **Трекер**: таймлайн как у доставки + чек-лист «нужно от вас».
6. **Паспорт решения + оферта**: факторы, сравнение вариантов, график платежей, подписание.
7. **Центр согласий и команда компании**.
8. **Бэк-офис**: очередь, карточка с копилотом, решение; **риск-панель**: политика и бэктест; **режим демо**: fault injection, переключение персон.

## 8. Структура репозитория

```
alpha_hack/
├── README.md                 # запуск, роли, проверка сценариев
├── THIRD_PARTY_NOTICES.md
├── docker-compose.yml        # postgres, mock-external, api, web; профиль ai — ollama
├── .env.example
├── .github/workflows/ci.yml
├── backend/
│   ├── src/                  # Domain, Application, Infrastructure, Api, MockExternal
│   └── tests/                # Domain, Application, Integration, TestKit
├── frontend/                 # React + TS + Vite + core-components, package-lock.json
├── ml/                       # обучение и проверка скоркарты
├── business/                 # экономика решения
├── marketing/                # баннеры, афиши, дизайн карт
├── scripts/                  # e2e, нагрузка, выгрузка OpenAPI, генерация Postman
├── seed/                     # демо-компании (персоны)
└── docs/                     # architecture, business-model, final-plan, jury-report, api, presentation
```

## 9. Распределение на троих и порядок работ

| Кто | Зона |
|---|---|
| **A: бэкенд-ядро** | `application` (агрегат, state machine), outbox и воркер, `enrichment`, моки, безопасность (Keycloak, RBAC, BOLA), аудит |
| **B: фронтенд и UX** | SPA на core-components: кабинет клиента, трекер, симулятор, лента, бэк-офис; Playwright |
| **C: решения, данные и ИИ** | `decision-engine` (scorecard, политики, бэктест), `cashflow` (радар), `feed` (ранжирование), seed-генератор, ai-service, документация и питч |

**Порядок (без привязки к датам, дедлайн уточнить):**
1. **Скелет**: compose со всеми контейнерами, Keycloak с учётками, пустые модули, CI. Цель: «hello world» сквозь все слои.
2. **Ходячий скелет конвейера**: заявка DRAFT → DISBURSED на заглушечном решении, UI с таймлайном. **После этого шага у нас всегда есть рабочее демо.**
3. **Настоящий движок решений + моки + персонажи** → все 5 исходов.
4. **Лента + радар + симулятор** (P1).
5. **Бэк-офис, копилот, бэктест, fault injection** (P2).
6. **Документация для сдачи**: README, OpenAPI, коллекция, диаграммы, THIRD_PARTY_NOTICES, тег версии.
7. **Репетиция демо** на чистой машине: `git clone` → `docker compose up` → сценарий.

---

## Источники
- [`@alfalab/core-components` на npm (MIT)](https://www.npmjs.com/package/@alfalab/core-components), [GitHub core-ds/core-components](https://github.com/core-ds/core-components), [jsDelivr](https://www.jsdelivr.com/package/npm/@alfalab/core-components?tab=files)
- [Sostav: новый логотип и шрифт Альфа-Банка (Styrene)](https://www.sostav.ru/publication/alfa-bank-ofitsialno-predstavil-novyj-logo-i-firmennyj-shrift-37056.html)
- [Положение ЦБ № 851-П (ссылается на ГОСТ Р 57580.1)](https://www.kontur-extern.ru/info/normativ/document/1/491056-polozhenie-tsb-rf-ot-30-01-2025-n-851-p), [Yandex Cloud: ГОСТ Р 57580](https://yandex.cloud/ru/security/standards/gost-p-57580)
- [OWASP API Security Top 10 (рус.)](https://owasp.org/API-Security/editions/2019/ru/0x01-about-owasp/), [OWASP ASVS (обзор)](https://secureframe.com/frameworks-glossary/owasp-asvs.md)
- [Habr: микросервисы в банке, Java/Kotlin](https://habr.com/ru/hubs/java/articles/page84)
