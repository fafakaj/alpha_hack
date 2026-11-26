# Как расширять кредитный канал

Ниже указаны файлы ручной правки для одного конкретного варианта каждого расширения. Тесты и сгенерированные контракты считаются отдельно. Все пути приведены для релиза J4/J11.

### Добавить аннуитетный продукт

Шесть файлов. В [каталоге](../backend/src/AlfaVovremya.Domain/Products/CreditProduct.cs) добавьте код, диапазоны суммы и срока, ставку, залог и пороги риска. В [подборе](../backend/src/AlfaVovremya.Application/Recommendations/ProductRecommender.cs) укажите цель, скорость и срок по умолчанию. Расширьте [ProductId](../frontend/src/shared/domain/types.ts), короткое имя в [симуляторе](../frontend/src/apps/client/Simulator.tsx) и фильтр [банковских предложений](../frontend/src/apps/bank/BackofficeOffers.tsx). Добавьте код в схему инструмента симуляции в [AssistantTools](../backend/src/AlfaVovremya.Application/Ai/AssistantTools.cs).

Проверьте границы суммы и срока в `ProductEconomicsTests`. Новый продукт должен появиться в `GET /api/v1/products`, в подборе для подходящей компании и в фильтре банка. Для продукта со своим способом начисления потребуется отдельное правило расчёта.

### Добавить стоп-фактор

Два файла и тест. Реализуйте `IStopRule.Check` в [DecisionEngine](../backend/src/AlfaVovremya.Domain/Scoring/DecisionEngine.cs) и зарегистрируйте правило в `DefaultStopRules`. Верните причину отказа при срабатывании. Обновите [версию политики](../backend/src/AlfaVovremya.Domain/Scoring/CreditPolicy.cs). В `ScoringTests` проверьте обе стороны порога и причину решения. Так было добавлено правило просрочки по кредитам своего банка. [Коммит-пример](https://github.com/fafakaj/alpha_hack/commit/de8dbda6739e940181f6a90193440f2659f66a34)

### Добавить фоновую проверку черновика

Четыре файла и интеграционный тест. Добавьте [код проверки](../backend/src/AlfaVovremya.Domain/DraftChecks/DraftCheck.cs), реализуйте [IDraftGate](../backend/src/AlfaVovremya.Application/DraftChecks/DraftGates.cs), укажите тип в [реестре](../backend/src/AlfaVovremya.Application/Agents/DraftGates.cs) и подпись в [панели агента](../frontend/src/apps/agent/ApplicationScreen.tsx). Верните исход, пояснение и действие для агента. До согласия клиента используйте только разрешённые данные. Проверьте исходы и устаревшую редакцию в `J17DraftCheckTests`. Для примера откройте изменение, добавившее `DocsReadyGate`. [Коммит-пример](https://github.com/fafakaj/alpha_hack/commit/c6b3a61240c1d76801c80c55a34e550f1adff17f)

### Подключить внешний источник

Восемь файлов и два тестовых файла для нового GET по ИНН на существующих демоданных. Добавьте DTO и имя источника в [снимок](../backend/src/AlfaVovremya.Domain/Borrowers/BorrowerData.cs). Старые снимки должны читаться при отсутствии нового поля. Добавьте маршрут в [имитатор](../backend/src/AlfaVovremya.MockExternal/Program.cs), разрешённый путь и метку источника в [интеграционный шлюз](../frontend/gateway/integration.conf). В [адаптере](../backend/src/AlfaVovremya.Infrastructure/External/MockExternalGateway.cs) запросите отсутствующее поле и сохраните его в частичный снимок. Зарегистрируйте источник в [предохранителе](../backend/src/AlfaVovremya.Infrastructure/External/ExternalCircuits.cs) и [метрике длительности](../backend/src/AlfaVovremya.Api/ExternalRequestIdHandler.cs). Покажите результат в [трекере заявки](../backend/src/AlfaVovremya.Api/Contracts.cs) и добавьте источник в список допустимых [демосбоев](../backend/src/AlfaVovremya.Api/Endpoints.cs). Обновите `FakeBorrowerGateway` и `ExternalResilienceTests`. При отказе нового источника должен сохраниться частичный снимок. После восстановления повторяется только недостающий запрос.

### Добавить уведомление на переход заявки

Один файл и тест. В [NotificationRules.For](../backend/src/AlfaVovremya.Application/Notifications/NotificationRules.cs) сопоставьте исходный и конечный статус, определите адресата и идентификатор заявки. Проверьте роль инициатора. [Сохранение перехода](../backend/src/AlfaVovremya.Infrastructure/Persistence/AppDbContext.cs) вызывает правила автоматически. В `AgentChannelTests` проверьте получателя, ссылку на заявку и отсутствие уведомления при другом переходе.

### Добавить роль наблюдателя за метриками

Четыре файла приложения, Compose, три тестовых файла и генерируемая матрица. В [BackofficeAuth](../backend/src/AlfaVovremya.Api/BackofficeAuth.cs) добавьте роль в политику входа сотрудников и создайте отдельную политику чтения метрик с прежними читателями и новой ролью. Примените её к GET в [MetricsEndpoints](../backend/src/AlfaVovremya.Api/MetricsEndpoints.cs). Обновите признак роли в [состоянии фронта](../frontend/src/shared/state/store.tsx) и меню и начальный маршрут в [кабинете банка](../frontend/src/apps/bank/BankApp.tsx). Для демо задайте роль в [Compose](../docker-compose.yml), секрет возьмите из окружения. Добавьте учётку в `ApiFactory`, проверьте в `ApiSecurityTests` чтение метрик и отказ при просмотре ленты и принятии решения. Обновите `J05RolesTests`, выполните тест с `UPDATE_DOCS=1` и проверьте [матрицу](roles.md).

### Добавить клиентский канал подачи

Пять файлов и интеграционный тест для мобильного канала с тем же клиентским токеном. Расширьте `ApplicationChannel` в [заявке](../backend/src/AlfaVovremya.Domain/Applications/LoanApplication.cs). Старые вызовы по умолчанию сохраняют канал Direct. В [контракт](../backend/src/AlfaVovremya.Api/Contracts.cs) добавьте необязательный признак мобильного клиента. В [эндпоинте подачи](../backend/src/AlfaVovremya.Api/Endpoints.cs) сопоставьте признак с разрешённым клиентским каналом после проверки прав на ИНН. В [сервисе заявки](../backend/src/AlfaVovremya.Application/Applications/LoanApplicationService.cs) включите канал в сравнение при повторе ключа идемпотентности. В [метриках пилота](../backend/src/AlfaVovremya.Application/Metrics/PilotMetricsService.cs) явно задайте, в какой срез входит канал. Проверьте прежний запрос, новый канал в карточке заявки, повтор с тем же ключом и отказ на чужой ИНН.

### Как считали файлы в примерах

У стоп-фактора узкая правка занимает два файла кода и один файл тестов. У проверки черновика — четыре файла кода и один файл тестов. Ссылки в соответствующих разделах ведут на коммиты, в которых вместе с правилами поставлялись другие изменения.

| Коммит | Что искать в diff | Все изменённые пути в коммите |
|---|---|---:|
| `de8dbda` | Регистрация и реализация `BankOverdueRule` | 32 (22 в backend/src, 8 в backend/tests, 2 в корне) |
| `c6b3a61` | `DocsReadyGate` и проверка загруженных документов | 212 (101 в backend, 25 во frontend, 14 в tests/e2e, 47 в docs, 25 остальных) |

Для повторной сверки выполните `git diff-tree --no-commit-id --name-only -r SHA` и посчитайте строки. Содержимое правила видно по `git show SHA -- путь`.

После изменения публичных контрактов обновите OpenAPI через [скрипт экспорта](../scripts/export_openapi.py) и проверьте документацию командой `python scripts/docs_check.py --summary`.
