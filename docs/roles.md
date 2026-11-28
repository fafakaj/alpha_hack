# Роли и права

> Файл собирает тест `J5_R6_roles_document_equals_the_code` из маршрутов API и реестров действий. Вручную не править: `UPDATE_DOCS=1 dotnet test --solution AlfaVovremya.slnx`.

Чужую компанию клиент не откроет и со своей ролью: путь сверяется с токеном (403), чужой объект — 404. Права агента на клиента дополнительно проверяются по записи доступа в базе при каждом запросе.

## Действия

| Действие | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| Заявка: Подтвердить заявку агента |  | ✅ |  |  |  |  |
| Заявка: Принять оферту |  | ✅ |  |  |  |  |
| Заявка: Подписать |  | ✅ |  |  |  |  |
| Заявка: Загрузить документ |  | ✅ | ✅ |  |  |  |
| Заявка: Отменить заявку |  | ✅ |  |  |  |  |
| Заявка: Изменить черновик |  |  | ✅ |  |  |  |
| Заявка: Отправить клиенту |  |  | ✅ |  |  |  |
| Заявка: Решение по заявке |  |  |  | ✅ |  |  |
| Заявка: Перезапустить проверку |  |  |  | ✅ |  |  |
| Кредит: Внести платёж |  | ✅ |  |  |  |  |
| Кредит: Погасить досрочно |  | ✅ |  |  |  |  |
| Кредит: Попросить новый график |  | ✅ |  |  |  |  |
| Кредит: Занять из лимита |  | ✅ |  |  |  |  |
| Кредит: Запросить транш |  | ✅ |  |  |  |  |
| Кредит: Решить по новому графику |  |  |  | ✅ |  |  |
| Кредит: Решить по траншу |  |  |  | ✅ |  |  |
| Кредит: Сторно платежа |  |  |  | ✅ |  |  |
| Кредит: Имитация времени (демо) |  |  |  | ✅ |  |  |

## Методы API

Без отметки — 401 (нет входа) или 403 (другая роль).

### Агент

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /agent/applications` |  |  | ✅ |  |  |  |
| `GET /agent/clients` |  |  | ✅ |  |  |  |
| `GET /agent/clients/{inn}/` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/applications` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/applications/{applicationId:guid}/proposals` |  |  | ✅ |  |  |  |
| `GET /agent/clients/{inn}/applications/{id:guid}/` |  |  | ✅ |  |  |  |
| `PUT /agent/clients/{inn}/applications/{id:guid}/` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/applications/{id:guid}/cancel` |  |  | ✅ |  |  |  |
| `GET /agent/clients/{inn}/applications/{id:guid}/checks/` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/applications/{id:guid}/checks/retry` |  |  | ✅ |  |  |  |
| `PUT /agent/clients/{inn}/applications/{id:guid}/contact` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/applications/{id:guid}/documents` |  |  | ✅ |  |  |  |
| `GET /agent/clients/{inn}/applications/{id:guid}/hint` |  |  | ✅ |  |  |  |
| `GET /agent/clients/{inn}/applications/{id:guid}/loan` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/applications/{id:guid}/send` |  |  | ✅ |  |  |  |
| `GET /agent/clients/{inn}/proposals` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/proposals` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/proposals/{id:guid}/confirm` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/proposals/{id:guid}/reject` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/proposals/{id:guid}/undo` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/recommendations` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/simulations` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/tranche-advice` |  |  | ✅ |  |  |  |
| `POST /agent/clients/{inn}/tranche-advice/impressions` |  |  | ✅ |  |  |  |
| `GET /agent/commissions` |  |  | ✅ |  |  |  |
| `POST /agent/login` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `POST /agent/mandates` |  |  | ✅ |  |  |  |
| `POST /agent/mandates/{id:guid}/renewals` |  |  | ✅ |  |  |  |
| `GET /agent/me` |  |  | ✅ |  |  |  |
| `GET /agent/notifications` |  |  | ✅ |  |  |  |
| `POST /agent/notifications/read` |  |  | ✅ |  |  |  |
| `POST /agent/notifications/{id:guid}/read` |  |  | ✅ |  |  |  |
| `GET /agent/offers` |  |  | ✅ |  |  |  |
| `GET /agent/tasks` |  |  | ✅ |  |  |  |

### Агенты клиента

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /companies/{inn}/applications/{id:guid}/checks` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/applications/{id:guid}/confirm` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/applications/{id:guid}/draft-checks` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/applications/{id:guid}/return` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/mandates/` |  | ✅ |  |  |  |  |
| `PUT /companies/{inn}/mandates/{id:guid}` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/mandates/{id:guid}/confirm` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/mandates/{id:guid}/renewals/{renewalId:guid}` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/mandates/{id:guid}/revoke` |  | ✅ |  |  |  |  |

### Бэк-офис

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /backoffice/applications` |  |  |  | ✅ |  |  |
| `GET /backoffice/applications/attention` |  |  |  | ✅ |  |  |
| `GET /backoffice/applications/{id:guid}` |  |  |  | ✅ |  |  |
| `POST /backoffice/applications/{id:guid}/decision` |  |  |  | ✅ |  |  |
| `POST /backoffice/applications/{id:guid}/decision/preview` |  |  |  | ✅ |  |  |
| `GET /backoffice/applications/{id:guid}/documents/{documentId:guid}` |  |  |  | ✅ |  |  |
| `POST /backoffice/applications/{id:guid}/retry` |  |  |  | ✅ |  |  |
| `GET /backoffice/feed/cards` |  |  |  | ✅ |  | ✅ |
| `POST /backoffice/feed/cards/{id}` |  |  |  |  |  | ✅ |
| `GET /backoffice/loans/` |  |  |  | ✅ |  |  |
| `GET /backoffice/loans/{id:guid}` |  |  |  | ✅ |  |  |
| `POST /backoffice/loans/{id:guid}/account-incomes` |  |  |  | ✅ |  |  |
| `GET /backoffice/loans/{id:guid}/documents/{documentId:guid}` |  |  |  | ✅ |  |  |
| `GET /backoffice/loans/{id:guid}/export` |  |  |  | ✅ |  |  |
| `POST /backoffice/loans/{id:guid}/operations/{oid:guid}/reversal` |  |  |  | ✅ |  |  |
| `POST /backoffice/loans/{id:guid}/plan-changes` |  |  |  | ✅ |  |  |
| `POST /backoffice/loans/{id:guid}/restructurings/{rid:guid}/decision` |  |  |  | ✅ |  |  |
| `POST /backoffice/loans/{id:guid}/tranches/{no:int}/decision` |  |  |  | ✅ |  |  |
| `POST /backoffice/login` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `GET /backoffice/me` |  |  |  | ✅ | ✅ | ✅ |
| `GET /backoffice/metrics` |  |  |  | ✅ |  | ✅ |

### Демо

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /companies/{inn}/demo-statement` |  | ✅ |  |  |  |  |
| `POST /demo/companies` |  |  |  | ✅ |  |  |
| `POST /demo/faults` |  |  |  | ✅ |  |  |
| `POST /demo/income` |  |  |  | ✅ |  |  |
| `POST /demo/loans/{id:guid}/advance` |  |  |  | ✅ |  |  |
| `POST /demo/reset` |  |  |  | ✅ |  |  |

### Заявки

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /companies/{inn}/applications` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/applications` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/applications/{id:guid}/` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/applications/{id:guid}/cancel` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/applications/{id:guid}/documents` |  | ✅ |  |  |  |  |
| `PUT /companies/{inn}/applications/{id:guid}/draft` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/applications/{id:guid}/draft/checks` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/applications/{id:guid}/draft/checks/retry` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/applications/{id:guid}/offer/accept` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/applications/{id:guid}/sign` |  | ✅ |  |  |  |  |

### ИИ

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /ai/status` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `GET /backoffice/ai-actions` |  |  |  | ✅ |  |  |
| `GET /backoffice/applications/{id:guid}/copilot` |  |  |  | ✅ |  |  |
| `GET /companies/{inn}/applications/{id:guid}/explanation` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/assistant` |  | ✅ |  |  |  |  |

### Каталог

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /backoffice/products` |  |  |  | ✅ | ✅ | ✅ |
| `GET /products` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |

### Компании

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /companies/` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `GET /companies/{inn}` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/cashflow` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/recommendations` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/registration` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `POST /companies/{inn}/session` | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ |
| `POST /companies/{inn}/simulations` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/tranche-advice` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/tranche-advice/impressions` |  | ✅ |  |  |  |  |

### Кредиты

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /companies/{inn}/loans/` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/loans/{id:guid}` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/draws` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/early-repayment` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/early-repayment/quote` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/loans/{id:guid}/export` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/payments` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/plan-changes/{proposal:guid}/sign` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/restructurings` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/restructurings/preview` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/restructurings/{rid:guid}/cancel` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/tranches/{no:int}/cancel` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/loans/{id:guid}/tranches/{no:int}/checks` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/tranches/{no:int}/documents` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/loans/{id:guid}/tranches/{no:int}/request` |  | ✅ |  |  |  |  |

### Лента

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /companies/{inn}/feed/` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/feed/events` |  | ✅ |  |  |  |  |

### Предложения

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /backoffice/campaigns/` |  |  |  | ✅ | ✅ | ✅ |
| `POST /backoffice/campaigns/` |  |  |  | ✅ | ✅ | ✅ |
| `POST /backoffice/campaigns/{id:guid}/launch` |  |  |  |  |  | ✅ |
| `GET /backoffice/campaigns/{id:guid}/preview` |  |  |  | ✅ | ✅ | ✅ |
| `POST /backoffice/campaigns/{id:guid}/stop` |  |  |  |  |  | ✅ |
| `GET /backoffice/offers/` |  |  |  | ✅ | ✅ | ✅ |
| `GET /backoffice/offers/metrics` |  |  |  | ✅ | ✅ | ✅ |
| `POST /backoffice/offers/scan` |  |  |  | ✅ | ✅ |  |
| `GET /backoffice/offers/{id:guid}` |  |  |  | ✅ | ✅ | ✅ |
| `POST /backoffice/offers/{id:guid}/assign` |  |  |  | ✅ | ✅ |  |
| `POST /backoffice/offers/{id:guid}/postpone` |  |  |  | ✅ | ✅ |  |
| `POST /backoffice/offers/{id:guid}/send` |  |  |  | ✅ | ✅ |  |
| `POST /backoffice/offers/{id:guid}/withdraw` |  |  |  | ✅ | ✅ |  |
| `GET /companies/{inn}/offer-preferences` |  | ✅ |  |  |  |  |
| `PUT /companies/{inn}/offer-preferences` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/offers` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/offers/{id:guid}/dismiss` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/offers/{id:guid}/view` |  | ✅ |  |  |  |  |

### Уведомления

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /backoffice/notifications/` |  |  |  | ✅ |  |  |
| `POST /backoffice/notifications/read` |  |  |  | ✅ |  |  |
| `POST /backoffice/notifications/{id:guid}/read` |  |  |  | ✅ |  |  |
| `GET /companies/{inn}/notifications/` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/notifications/read` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/notifications/{id:guid}/read` |  | ✅ |  |  |  |  |

### Учебный сбор

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /companies/{inn}/collection/` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/collection/` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/collection/{id:guid}` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/collection/{id:guid}/confirm` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/collection/{id:guid}/messages` |  | ✅ |  |  |  |  |
| `GET /companies/{inn}/collection/{id:guid}/sources/{sourceId:guid}` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/collection/{id:guid}/sources/{sourceId:guid}/remove` |  | ✅ |  |  |  |  |
| `POST /companies/{inn}/collection/{id:guid}/withdraw` |  | ✅ |  |  |  |  |

### Учебный сбор агента

| Метод | Без входа | Клиент | Агент | Аналитик | Менеджер | Маркетинг |
|---|---|---|---|---|---|---|
| `GET /agent/collection/` |  |  | ✅ |  |  |  |
| `GET /agent/collection/{id:guid}` |  |  | ✅ |  |  |  |
| `POST /agent/collection/{id:guid}/decisions` |  |  | ✅ |  |  |  |
| `GET /agent/collection/{id:guid}/sources/{sourceId:guid}` |  |  | ✅ |  |  |  |
