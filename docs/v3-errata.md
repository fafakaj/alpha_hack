# Что в документации v3.0 не совпадало с кодом

Пометка жюри **J6**: «V3.0: у нас неверная документация». Здесь — каждое расхождение тега `v3.0` (26.10.2026): что было написано, как было на самом деле, где исправлено. Сам тег не переписываем: это версия, которую видело жюри.

**Как нашли.** `python scripts/docs_check.py --root <копия v3.0>` сравнивает документы тега с кодом этого же тега: 84 расхождения, полный вывод — [`before-j6-v3-docs-check.txt`](jury/raw/before-j6-v3-docs-check.txt). Часть строк ниже (пункты 6–13) найдена чтением, скрипт такое не видит.

| № | Где в v3.0 | Было написано | На самом деле | Исправлено |
|---|---|---|---|---|
| 1 | `docs/architecture.md`, 2.1–2.3 | Модули, паттерны и «набросок ключевых классов» на Java, Spring, JPA | Код на .NET. 62 упоминания имён, которых нет: 50 разных (список ниже) и блок кода на Java | Разделы написаны заново по коду; имена сверяет CI |
| 2 | `docs/architecture.md`, 4 | Моки `/bki/report`, `/accounts/{inn}/transactions`, `/disburse`, `/programs` | Таких маршрутов нет | Раздел 4; маршруты сверяет CI |
| 3 | `docs/architecture.md`, 2.4 | Диаграмма состояний | Не хватало переходов `DRAFT → SUBMITTED` и `DRAFT → CANCELLED` из кода | Диаграмма сверяется с `StatusTransitions` |
| 4 | `docs/architecture.md`, 2.5 | ER-диаграмма | Не было таблиц `client_credentials` и `data_protection_keys` | Таблицы и колонки сверяются с моделью EF |
| 5 | `docs/architecture.md`, 1 | Таблица контейнеров | Не было `ollama-pull` | Сверяется с `docker-compose.yml` |
| 6 | `backend/README.md` и `README.md` | Тестов — 303 и 508 в одном теге | `dotnet test` этой версии мы не перезапускали; числа писали руками | Числа ставит `scripts/docs_facts.py`, CI не пропускает вписанные руками |
| 7 | `README.md` | «Новый ИНН на `/start` — регистрация» | В V3 экран принимал только пять демо-компаний. В текущей версии кабинет принимает новый корректный ИНН при включённом синтетическом реестре | Регистрация, повторный вход и перезагрузка проверяются в Chromium для ООО и ИП (J16-R5) |
| 8 | `docs/architecture.md`, 8 и 9 | `keycloak/realm-export.json`, план работ с Keycloak | Keycloak в проекте нет | Раздел 9 удалён, 8 — по репозиторию |
| 9 | `docs/architecture.md`, 5 | Слабые стороны: Keycloak, фича-флаги, «показываем доверительный интервал» | Ничего из этого нет | Строки удалены или исправлены |
| 10 | `docs/architecture.md`, 7 | Экраны «Центр согласий и команда», «риск-панель», глоссарий; дизайн-система 50.36.0 | Экранов нет; версия 50.34.0 | Раздел 7; версию ставит скрипт |
| 11 | `docs/architecture.md`, 1 | «Любой модуль выносится в сервис без переписывания логики» | Границы модулей внутри слоя не проверяются, модули вызывают друг друга напрямую | Написано честно, решение — J7 |
| 12 | `backend/README.md` | Повтор подачи с тем же ключом — 201; `X-Forwarded-For` доверяем подсети | Повтор — 200 | Исправлено. Про прокси: позже сузили до адреса nginx, документ и нагрузочный стенд отстали — исправлены |
| 13 | Репозиторий | Документы лежат в репозитории | Через 9 часов после тега коммит `abbfa6d` удалил 31 файл, в том числе `architecture.md`, OpenAPI и CI | Возвращены 23–24.11; `docs/business-model.md` больше не ссылается на удалённые файлы |
| 14 | `docs/api/openapi.json` | Только OpenAPI 3.1.1 | Часть инструментов 3.1 не читает | Рядом — `docs/api/openapi-3.0.json`, совпадение с API проверяет `OpenApiContractTests` |
| 15 | `docs/jury.md` | Назван оценкой судейской коллегии | Самооценка с помощью ИИ | В отчёт для жюри не входит; в `business-model.md` названо прямо |

**Имена, которых не было в коде v3.0:** `AnnuityCalculator`, `ApplicationFactory` и `fromCashGap`, `ApplicationSubmitted`, `AuditRecord`, `CachingCompanyRegistry`, `CashGapDetected`, `CompanyMember`, `CompanyProfileUpdated`, `CompanyRegistryPort`, `CreditBureauPort`, `DecisionMade`, `DecisionPolicy`, `Document`, `DocumentType`, `DocumentUploaded`, `EnrichmentCompleted`, `EnrichmentStep` и `execute`, `Explanation`, `ExpressLoanPolicy`, `FactorResult`, `FeedRanker`, `FileScanner`, `FinancialStatementsPort`, `ForecastModel`, `InfoRequested`, `InterestRate`, `LlmExplainer`, `LoanApplicationRepository`, `MockCreditBureauAdapter`, `NbkiAdapter`, `OfferFactory`, `Ogrn`, `Okved`, `OverdraftPolicy`, `ProductLimits`, `ProductPolicyRef`, `RankingSignal`, `ReasonCode`, `RepaymentSchedule`, `RequestedTerms`, `ResilientCreditBureau`, `ScoringFactor`, `SecuredLoanPolicy`, `StopFactorRule`, `TemplateExplainer`, `Term`, `TurnoverPort`, методы `approve()` и `requestInfo()`. В разборе 24.11 проверяли 22 имени и насчитали 21 — скрипт нашёл больше.

## Почему тестов было то 596, то 616

Тесты одни и те же. У овердрафта минимальный и максимальный срок совпадают, поэтому одна теория получала 20 одинаковых случаев: `dotnet test` дубли схлопывал, прямой запуск сборки — нет. Ещё одна теория давала три случая, которые при поиске тестов были видны как один. Обе исправлены: поиск, `dotnet test` и прямой запуск дают одно число.

## Как проверить самому

```bash
git worktree add ../v3 v3.0
python scripts/docs_check.py --root ../v3     # 84 расхождения, код возврата 1
python scripts/docs_check.py                  # 0 расхождений
git worktree remove ../v3
```

**Чего проверка не видит:** смысл. Она ловит несуществующие имена, пути, маршруты, переходы, таблицы и числа, но фразу, которая просто неверна, прочитать должен человек.
