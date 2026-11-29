# Связь требований с проверками

Источник требований — [ТЗ жюри](jury-spec.md). Таблица собирается по меткам в именах тестов и комментариям `# verifies:`. Ссылка ведёт к проверке. Результаты запусков и ручная приёмка находятся в карточке соответствующего замечания.

## J1

[Карточка и результаты](jury/J01.md)

| Требование | Проверка |
|---|---|
| J1-R1. Обработчик `OfferScan` для каждого клиента: все продукты × сетка сумм через **тот же** `DecisionEngine`. Результат — лучшее предложение по каждому продукту, которое движок одобрил бы без человека или с пометкой «решит аналитик». | [J01OfferTests, строка 402](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L402) |
| J1-R2. Запуск: раз в сутки, по событию и вручную. События: найден кассовый разрыв; кредит погашен на 50%; кредит закрыт; выручка выросла на 15%; истекает лимит; отказ снят (выполнен план из паспорта решения). | [J01OfferTests, строка 62](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L62) |
| J1-R3. `bank_offers`: `Id, CompanyInn, Product, Amount, TermMonths, Rate, MonthlyPayment, Trigger, Reasons, Priority, Status, ValidUntil, Channel, AgentId, SentBy, SentAt, ViewedAt, ApplicationId, PolicyVersion, ModelVersion, Internal(jsonb: PD, грейд, DSCR)`. Одно открытое на `(CompanyInn, Product)`. | Нет отмеченного теста. Требуется сверка. |
| J1-R4. Статусы: `New → Sent → Viewed → Applied → Disbursed`, ветви `Dismissed, Declined, Expired, Withdrawn`. Срок 30 дней. | Нет отмеченного теста. Требуется сверка. |
| J1-R5. Не предлагаем: просрочка или красный сигнал; открытая заявка на продукт; стоп-фактор; структурный отток; клиент закрыл предложение этого продукта меньше 60 дней назад; клиент отключил предложения; больше пяти предложений за 30 дней. **[допущение]** | [J01OfferTests, строка 255](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L255) · [J01OfferTests, строка 300](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L300) · [J01OfferTests, строка 324](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L324) |
| J1-R6. Приоритет прозрачен: `шанс одобрения × ценность клиенту × срочность`, составляющие видны менеджеру. Доход банка в приоритет **не входит**: предлагаем нужное, а не дорогое. | [test_sales, строка 30](../tests/e2e/test_sales.py#L30) |
| J1-R7. Мягкий запрос БКИ — только при согласии клиента, данном при регистрации; без него — по данным банка с пометкой. | Нет отмеченного теста. Требуется сверка. |
| J1-R8. Клиент: блок «Для вас одобрено предварительно» на главной и страница «Предложения»: сумма, ставка, платёж, почему сейчас, срок, «Оформить», «Неинтересно» с причиной. Переключатель «Не получать предложения». | [test_sales, строка 105](../tests/e2e/test_sales.py#L105) |
| J1-R9. «Оформить» открывает заявку с подставленными условиями и `offerId`. Сервер проверяет владельца, срок и статус; `ApplicationSource.BankOffer`. Решение принимает конвейер заново; если хуже предложенного — объясняем, какие данные изменились. | [J01OfferTests, строка 234](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L234) |
| J1-R10. Агент: задача «Предложите клиенту», **только при действующем доступе** с правом готовить заявки. Черновик создаётся с этими условиями. Без доступа агент о предложении не узнаёт. | [J01OfferTests, строка 374](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L374) |
| J1-R11. Ассистент отвечает «что банк может мне предложить» по тем же записям. | [test_sales, строка 44](../tests/e2e/test_sales.py#L44) |
| J1-R12. Новая роль `manager` (учётка `manager` / `alfa-demo`), токен бэк-офиса. Видит предложения и каналы; **не видит** PD, балл, снимок и не решает по заявкам. | [J01OfferTests, строка 207](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L207) |
| J1-R13. «Возможности»: список с фильтрами (повод, продукт, отрасль, статус), карточка клиента: почему сейчас, аргументы, ответы на возражения, история контактов. Действия: отправить, отозвать, передать агенту, отложить. | [test_sales, строка 73](../tests/e2e/test_sales.py#L73) |
| J1-R14. «Кампании»: сегмент → предпросмотр и число клиентов → запуск → остановка. Права на запуск — `marketing`. Частотные ограничения R5 действуют всегда. | [J01OfferTests, строка 355](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L355) |
| J1-R15. Причины отказа клиентов — отчёт. | [test_sales, строка 113](../tests/e2e/test_sales.py#L113) |
| J1-R16. Контрольная группа 10% по ИНН (есть `RadarControlGroup`): предложение рассчитано, но не показано. Эффект = разница долей заявок; до достаточного числа наблюдений пишем «данных мало». | [J01OfferTests, строка 341](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L341) |
| J1-R17. Воронка: рассчитано → отправлено → просмотрено → заявка → одобрено → выдано, суммы и время, по каналам, поводам, продуктам. Отдельно — просрочка выданного по предложениям (J3): продажа не должна ухудшать портфель. | [J01OfferTests, строка 114](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L114) |
| J1-R18. В `business/model.py` — рычаг «предложения банка» с допущениями. | Нет отмеченного теста. Требуется сверка. |

## J2

[Карточка и результаты](jury/J02.md)

| Требование | Проверка |
|---|---|
| J2-R1. План траншей в заявке: 1–4, у каждого сумма, ожидаемый месяц, цель, нужный документ. Сумма траншей = сумме заявки, минимальный транш — 10% и не меньше минимума продукта. Овердрафт и экспресс — без траншей. | [J02TrancheTests, строка 63](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L63) |
| J2-R2. План вводят клиент в заявке и агент в черновике, аналитик меняет в контроферте; входит в оферту и её отпечаток, который подписывает клиент. | [J02TrancheTests, строка 80](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L80) |
| J2-R3. `tranches`: `Id, LoanId, No, Amount, PlannedOn, Purpose, Status, RequestedAt, DecidedBy, DisbursedOn, Comment, xmin`. Статусы: `Planned → Requested → Approved → Disbursed`, ветви `NeedInfo`, `Declined`, `Cancelled`, `Expired`. | Нет отмеченного теста. Требуется сверка. |
| J2-R4. Первый транш — при подписании. Период выборки 12 мес. **[допущение]**, затем невыбранное аннулируется. | [J02TrancheTests, строка 200](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L200) |
| J2-R5. Проверки перед каждым следующим: нет просрочки; предыдущий транш подтверждён документом; документ на этот приложен; стоп-факторы по свежим данным; лимит и LTV с учётом остатка; оферта не истекла; нет второго запроса в работе. Каждая показывается клиенту как «выполнено / что сделать». | [J02TrancheTests, строка 138](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L138) · [J02TrancheTests, строка 161](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L161) |
| J2-R6. Решает аналитик: одобрить, запросить документ, отклонить. Транш от 50 млн ₽ или решение при красном сигнале — две подписи. | [J02TrancheTests, строка 172](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L172) |
| J2-R7. График пересчитывается от выданного; срок окончания не меняется. Внутри неполного периода проценты за фактические дни / 365. | [J02TrancheTests, строка 90](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L90) · [J02TrancheTests, строка 103](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L103) |
| J2-R8. Плата за невыбранный лимит 0,5% годовых **[допущение]**: в оферте, калькуляторе и графике, одинаково. | Нет отмеченного теста. Требуется сверка. |
| J2-R9. DSCR, лимит на клиента и `OwnExposures` считают **полный** утверждённый лимит до его аннулирования. | [J03LinksTests, строка 64](../backend/tests/AlfaVovremya.Application.Tests/J03LinksTests.cs#L64) |
| J2-R10. Вознаграждение агента — с каждого выданного транша. Индекс `AppDbContext.cs:230` → `(ApplicationId, TrancheNo)`. Потолок 150 000 ₽ — на заявку суммарно. | [J02TrancheTests, строка 256](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L256) |
| J2-R11. Калькулятор: «Одной суммой / Частями», сравнение процентов за срок. | Нет отмеченного теста. Требуется сверка. |
| J2-R12. Договор фиксирует план; изменение плана после подписания — через аналитика и новую подпись клиента. | [J02TrancheTests, строка 40](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L40) · [J03ServicingApiTests, строка 174](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L174) |
| J2-R13. `TrancheAdvisor` в домене, **правила, без ИИ**. Ответ: `частями / одной суммой / без разницы`, предложенный план, выгода в рублях, причины. | [J02TrancheTests, строка 271](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L271) · [J02TrancheTests, строка 282](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L282) |
| J2-R14. Выгода = проценты при одной сумме − проценты при траншах − плата за невыбранный лимит. Считает сервер тем же графиком, что и договор (J3-R5, J2-R7). Пример для проверки порядка величины, без погашения долга: 45 млн под 21%, транши 20 сразу, 15 через 3 мес., 10 через 6 мес. → проценты меньше на 1 837 500 ₽, плата за невыбранное 43 750 ₽, выгода около **1,79 млн ₽**. | [J02TrancheTests, строка 301](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L301) |
| J2-R15. Даты этапов вводит клиент или агент. Не введены — совет помечен «пример», дат система не придумывает. | [J02TrancheTests, строка 289](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L289) |
| J2-R16. Где видно: калькулятор и заявка клиента; подготовка черновика у агента (с текстом «как объяснить клиенту»); карточка аналитика. Один расчёт — одни числа у всех троих. | [J03ServicingApiTests, строка 260](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L260) |
| J2-R17. Агент может применить совет, изменить или отклонить; отклонение — с причиной в журнал. Клиент видит совет сам и подтверждает план в редакции черновика. Без его подтверждения плана нет. | Нет отмеченного теста. Требуется сверка. |
| J2-R18. Агенту невыгодно дробить или склеивать: сумма вознаграждения по траншам равна вознаграждению одной выдачи, потолок общий (J2-R10). Тест на равенство, в том числе около потолка. | [J02TrancheTests, строка 234](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L234) |
| J2-R19. ИИ (ассистент, подсказка агенту) только пересказывает совет; числа проходят `FactGuard`. Совета нет — ИИ его не даёт. | [AgentChannelTests, строка 398](../backend/tests/AlfaVovremya.Application.Tests/AgentChannelTests.cs#L398) · [AiTests, строка 92](../backend/tests/AlfaVovremya.Application.Tests/AiTests.cs#L92) · [tranche-advice-metrics.test, строка 19](../frontend/tests/tranche-advice-metrics.test.ts#L19) |
| J2-R20. Метрики: показано советов, применено, изменено, отклонено с причинами, средняя выгода. | [PilotMetricsTests, строка 64](../backend/tests/AlfaVovremya.Application.Tests/PilotMetricsTests.cs#L64) · [tranche-advice-metrics.test, строка 14](../frontend/tests/tranche-advice-metrics.test.ts#L14) · [test_agent, строка 83](../tests/e2e/test_agent.py#L83) · [test_browser, строка 124](../tests/e2e/test_browser.py#L124) · [test_lending, строка 157](../tests/e2e/test_lending.py#L157) |

## J3

[Карточка и результаты](jury/J03.md)

| Требование | Проверка |
|---|---|
| J3-R1. Агрегат `Domain/Lending/Loan`, отдельно от заявки. Создаётся в той же транзакции, что переход в `DISBURSED` (место — `AppDbContext.SaveChangesAsync`, рядом с вознаграждением). Уникальный индекс по `ApplicationId`. | Нет отмеченного теста. Требуется сверка. |
| J3-R2. Миграция создаёт `Loan` для уже выданных заявок: дата — из истории, график — по оферте. | Нет отмеченного теста. Требуется сверка. |
| J3-R3. Статусы и переходы — таблица, как у заявки: `Active, Overdue, Restructured, Default, Closed`. Диаграмма — в [jury-notes.md](jury-notes.md), J3. | Нет отмеченного теста. Требуется сверка. |
| J3-R4. Остатки в `loans` равны сумме операций. Ежедневная сверка; расхождение — метрика и «Требуют внимания». | [J03ServicingApiTests, строка 159](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L159) |
| J3-R5. График аннуитетный, тот же `Finance.AnnuityPayment`: платёж на экране оферты и в графике совпадает до копейки. Сумма основного долга равна выданному. | Нет отмеченного теста. Требуется сверка. |
| J3-R6. Очерёдность зачисления **[допущение]**: просроченные проценты → просроченный долг → текущие проценты → текущий долг → пени. Переплата остаётся как аванс до ближайшего платежа. | Нет отмеченного теста. Требуется сверка. |
| J3-R7. Пени **[допущение]** 0,05% в день на просроченную сумму, без капитализации. | Нет отмеченного теста. Требуется сверка. |
| J3-R8. `DaysPastDue` — от самого старого неоплаченного платежа. 1–89 — `Overdue`, 90 — `Default` **[допущение]**. | Нет отмеченного теста. Требуется сверка. |
| J3-R9. Досрочное: полное и частичное, в день заявления, на выбор — меньше срок или меньше платёж. Показываем экономию до подтверждения. Комиссии нет **[допущение]**. | [J03ServicingTests, строка 100](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L100) · [J03ServicingTests, строка 120](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L120) · [J03ServicingTests, строка 146](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L146) · [J03ServicingTests, строка 159](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L159) |
| J3-R10. Новый график: клиент просит отсрочку основного долга 1–6 мес. и/или продление до максимума продукта. Решает аналитик; новый DSCR — через `DecisionEngine`; от 50 млн ₽ — две подписи. Старая версия графика сохраняется. | [J03ServicingTests, строка 180](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L180) · [J03ServicingTests, строка 203](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L203) · [J03ServicingTests, строка 215](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L215) · [J03ServicingTests, строка 235](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L235) |
| J3-R11. Овердрафт: использование лимита, гашение с поступлений, проценты за день на использованное, плата за лимит, окончание и продление лимита. Непрерывный минус больше 60 дней **[допущение]** — `Overdue`. | [J03ServicingTests, строка 247](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L247) · [J03ServicingTests, строка 265](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L265) · [J03ServicingTests, строка 312](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L312) · [J03ServicingApiTests, строка 199](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L199) |
| J3-R12. Сторно операции — новой операцией со ссылкой, только аналитик, с причиной. | [J03ServicingTests, строка 332](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L332) · [J03ServicingTests, строка 348](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L348) · [J03ServicingApiTests, строка 140](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L140) |
| J3-R13. Сигнал создаёт уведомление клиенту («что будет» и «что сделать») и аналитику **до** даты платежа. Повтор не дублируется, закрывается сам. Так выполняется обещание на экране выдачи. | [J03ServicingTests, строка 362](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L362) · [J03ServicingTests, строка 371](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L371) · [J03ServicingTests, строка 387](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L387) · [calculator.test, строка 22](../frontend/tests/calculator.test.ts#L22) · [test_lending, строка 76](../tests/e2e/test_lending.py#L76) |
| J3-R14. В mock-external — переключатель «поступления упали» по ИНН и коэффициенту, как нынешний `/admin/faults`. | [test_lending, строка 65](../tests/e2e/test_lending.py#L65) · [test_lending, строка 74](../tests/e2e/test_lending.py#L74) · [test_lending, строка 76](../tests/e2e/test_lending.py#L76) |
| J3-R15. `OwnExposures` для выданного берёт остаток `Loan` (плюс невыбранные транши), закрытый кредит — 0. `Duplicate` разрешает новый овердрафт после закрытия прежнего. | Нет отмеченного теста. Требуется сверка. |
| J3-R16. Просрочка в банке — стоп-фактор для новой заявки и предложений (J1). | Нет отмеченного теста. Требуется сверка. |
| J3-R17. `CompanyInsightsService.LoansAsync` строит прогноз по реальному графику, включая овердрафт (баг J16-9). | Нет отмеченного теста. Требуется сверка. |
| J3-R18. Клиент: «Мои кредиты», карточка с графиком и прогрессом, «Погасить досрочно» с расчётом, «Изменить график». | [test_browser, строка 182](../tests/e2e/test_browser.py#L182) |
| J3-R19. Банк: «Портфель»: объём, 0 / 1–30 / 31–60 / 61–90 / 90+, сигналы, миграция между корзинами, очередь запросов на новый график. | [J03ServicingTests, строка 404](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L404) |
| J3-R20. Агент видит только «действует / закрыт». | Нет отмеченного теста. Требуется сверка. |
| J3-R21. Экспорт графика и операций в CSV. | Нет отмеченного теста. Требуется сверка. |

## J4

[Карточка и результаты](jury/J04.md)

| Требование | Проверка |
|---|---|
| J4-R1. Структура: `src/apps/{landing,client,agent,bank}`, `src/shared/{ui,api,domain,access}`. Приложение не импортирует другое приложение, `shared` не импортирует `apps` — проверка импортов в CI. | Нет отмеченного теста. Требуется сверка. |
| J4-R2. Сборка Vite с четырьмя HTML: `/`, `/app/`, `/agent/`, `/backoffice/`. Старые адреса клиента (`/app/...`) работают, `/start` → `/app/start`. `/backoffice/` живёт только на банковском входе (J11); на публичном — 404. Переход между ролями в демо-панели — по адресу из `VITE_BANK_URL`. | [test_gateways, строка 28](../tests/e2e/test_gateways.py#L28) · [test_gateways, строка 50](../tests/e2e/test_gateways.py#L50) · [test_gateways, строка 57](../tests/e2e/test_gateways.py#L57) |
| J4-R3. Лендинг: без `StoreProvider`, токенов и запросов к кабинетам; демо-цифры — статические, с подписью. JS лендинга без сжатия — **не больше 40%** от нынешних 678 КБ; остальные экраны — `lazy`. | [test_browser, строка 17](../tests/e2e/test_browser.py#L17) |
| J4-R4. На лендинге — «Войти» и «Стать клиентом». Вход сотрудника и агента — не на лендинге. Блок «Для банка» остаётся как рассказ о продукте, без ссылки в бэк-офис. | [test_browser, строка 17](../tests/e2e/test_browser.py#L17) |
| J4-R5. Свой ключ токена, свой выход, свой заголовок вкладки у каждого приложения. Вход в одно не даёт прав в другом. Истёкший токен ведёт на вход своего приложения с возвратом. | [test_browser, строка 236](../tests/e2e/test_browser.py#L236) · [test_browser, строка 259](../tests/e2e/test_browser.py#L259) |
| J4-R6. Демо-панель — отдельный модуль, включается `VITE_DEMO=true`; на сервере для показа ролей — да, сброс — нет. | Нет отмеченного теста. Требуется сверка. |
| J4-R7. Кабинет клиента: меню «Главная, Предложения, Заявки, Кредиты, Агенты, Калькулятор», без рекламных блоков. | [test_browser, строка 182](../tests/e2e/test_browser.py#L182) |
| J4-R8. CSP у каждого приложения своя. | [test_gateways, строка 73](../tests/e2e/test_gateways.py#L73) |
| J4-R9. Мобильная ширина 390 и 1440, axe без критических ошибок на всех новых экранах. | [test_browser, строка 227](../tests/e2e/test_browser.py#L227) |

## J5

[Карточка и результаты](jury/J05.md)

| Требование | Проверка |
|---|---|
| J5-R1. `<Gated action="…">` читает `availableActions` (F3): нет действия — не рисует, `allowed=false` — неактивный элемент с причиной. | [client-session.test, строка 37](../frontend/tests/client-session.test.ts#L37) · [test_browser, строка 205](../tests/e2e/test_browser.py#L205) · [test_browser, строка 217](../tests/e2e/test_browser.py#L217) |
| J5-R2. Неактивный элемент — `aria-disabled`, а не `disabled`: получает фокус. Причина — тултип по наведению, фокусу и нажатию **и** текстом рядом для главного действия экрана; `aria-describedby`. `title` для причин не используем. | [reasons.test, строка 31](../frontend/tests/reasons.test.ts#L31) |
| J5-R3. `<Hidden>`: «Видно только банку» вместо пустоты — у агента на месте оценки, у менеджера на месте PD. | [AgentChannelApiTests, строка 804](../backend/tests/AlfaVovremya.Integration.Tests/AgentChannelApiTests.cs#L804) · [AgentChannelApiTests, строка 826](../backend/tests/AlfaVovremya.Integration.Tests/AgentChannelApiTests.cs#L826) · [test_agent, строка 94](../tests/e2e/test_agent.py#L94) · [test_agent, строка 179](../tests/e2e/test_agent.py#L179) · [test_browser, строка 273](../tests/e2e/test_browser.py#L273) · [test_sales, строка 73](../tests/e2e/test_sales.py#L73) |
| J5-R4. `/…` чужой роли — экран «Нет доступа»: какая роль нужна, куда можно пойти. Тихая переадресация `BankLayout` для маркетинга убирается. | [test_browser, строка 189](../tests/e2e/test_browser.py#L189) |
| J5-R5. Сервер остаётся защитой: 403/404 независимо от интерфейса. | [test_security, строка 64](../tests/e2e/test_security.py#L64) |
| J5-R6. Матрица «роль × экран × действие» в `docs/roles.md` генерируется из `ActionCatalog`, вручную не пишется. | [J05RolesTests, строка 45](../backend/tests/AlfaVovremya.Integration.Tests/J05RolesTests.cs#L45) |

## J6

[Карточка и результаты](jury/J06.md)

| Требование | Проверка |
|---|---|
| J6-R1. `architecture.md`: удалить разделы 2.1–2.3 (Java, Spring, 21 несуществующее имя), написать по коду. «Целевое» — только в `c4.md`. | Нет отмеченного теста. Требуется сверка. |
| J6-R2. Исправить: число тестов в `backend/README.md` (303), регистрация ИНН, версии, статусы, роли, порты, схема контейнеров, версия Postman. | Нет отмеченного теста. Требуется сверка. |
| J6-R3. Числа вставляет скрипт `docs_facts.py`: тесты, методы API, таблицы, контейнеры, статусы. Руками не пишем. | Нет отмеченного теста. Требуется сверка. |
| J6-R4. CI `docs-check`: имена классов и файлов в документах существуют; ссылки живы; OpenAPI = живому; Postman = OpenAPI; команды README выполняются; диаграмма статусов = `StatusTransitions`; таблицы ER = модели EF. | [test_contract, строка 23](../tests/e2e/test_contract.py#L23) · [test_contract, строка 31](../tests/e2e/test_contract.py#L31) |
| J6-R5. Второе толкование: добавить выгрузку OpenAPI **3.0** рядом с 3.1.1 — для инструментов, которые 3.1 не читают. | Нет отмеченного теста. Требуется сверка. |
| J6-R6. `docs/v3-errata.md`: каждое расхождение v3.0 → как было на самом деле → где исправлено. Тег `v3.0` не переписываем. | Нет отмеченного теста. Требуется сверка. |

## J7

[Карточка и результаты](jury/J07.md)

| Требование | Проверка |
|---|---|
| J7-R1. Один образ, роль задаёт `Host:Surfaces`: `client`, `agent`, `bank`, `worker`, `jobs`. Процесс подключает только свои маршруты; чужие — 404. | Нет отмеченного теста. Требуется сверка. |
| J7-R2. Compose: `api-client`, `api-agent`, `api-bank`, `worker`, `jobs`, одноразовый `migrator`. Миграции и демо-данные — **только** в `migrator`; остальные ждут его завершения. | Нет отмеченного теста. Требуется сверка. |
| J7-R3. Общее состояние вне процесса: ключи Data Protection уже в БД, задать `ApplicationName`. Проверить и описать то, что в памяти: лимиты запросов, `SoftCheckCache`, предохранители, кэш каталога. Лимиты входа — в БД, чтобы второй экземпляр их не удваивал. | [ApiSecurityTests, строка 294](../backend/tests/AlfaVovremya.Integration.Tests/ApiSecurityTests.cs#L294) |
| J7-R4. Падение одного процесса не останавливает остальные: упал `api-client` — банк и очередь работают. | [test_chaos, строка 92](../tests/e2e/test_chaos.py#L92) |
| J7-R5. Модули F4, архитектурные тесты в CI: направление слоёв, запрет чужих репозиториев, отсутствие циклов, гейты без `Scoring`. | Нет отмеченного теста. Требуется сверка. |
| J7-R6. `docs/extending.md` — пошагово и с числом файлов: новый продукт, стоп-фактор, гейт, источник данных, уведомление, роль, канал. Для гейта и стоп-фактора — коммит-пример. | Нет отмеченного теста. Требуется сверка. |
| J7-R7. Масштабирование: `docker compose up --scale worker=2 --scale api-client=2`; gateway распределяет запросы. | [ApiSecurityTests, строка 262](../backend/tests/AlfaVovremya.Integration.Tests/ApiSecurityTests.cs#L262) |
| J7-R8. Замеры `load_test.py` (200 и 1 000 заявок, медиана трёх прогонов): 1+1, 1+2, 2+2. p50/p95, пропускная способность, CPU, память, дубли, потери. Где упёрлись и почему. **Числа публикуем любыми.** | Нет отмеченного теста. Требуется сверка. |
| J7-R9. Пул соединений: сумма пулов процессов меньше `max_connections`, проверено под нагрузкой. | Нет отмеченного теста. Требуется сверка. |

## J8

[Карточка и результаты](jury/J08.md)

| Требование | Проверка |
|---|---|
| J8-R1. Вход `POST /api/v1/agent/login`: учётки из `Agents__Users__N__{Login,Password,Id,Name,Organization}`, по умолчанию `sokolova` и `demin`, пароль `alfa-demo`. Пароль сравнивается за постоянное время, лимит попыток `login`, токен 8 ч с ролью `agent` и `NameIdentifier = agent.Id`. Образец — `BackofficeAuth`. | Нет отмеченного теста. Требуется сверка. |
| J8-R2. `ConfigAgentDirectory` вместо `StubAgentDirectory`. Заблокированный агент (`Active=false`) получает 401 со следующего запроса. | Нет отмеченного теста. Требуется сверка. |
| J8-R3. Все 17 маршрутов `AgentEndpoints` вызывают сервисы, перечисленные в комментарии файла; `ExcludeFromDescription` снимается, `openapi.json` и Postman перегенерируются. `PUT` добавляется в CORS. | [test_contract, строка 24](../tests/e2e/test_contract.py#L24) · [test_contract, строка 32](../tests/e2e/test_contract.py#L32) |
| J8-R4. Право на клиента — `AgentMandateService.EnsureAsync` на **каждый** запрос. Нет доступа, отозван, истёк, чужая заявка — одинаковый 404. | [test_agent, строка 195](../tests/e2e/test_agent.py#L195) |
| J8-R5. `GET /agent/tasks`: сортировка по срочности, у задачи — клиент, заявка, что сделать, чей ход, сколько ждёт. | [AgentChannelApiTests, строка 894](../backend/tests/AlfaVovremya.Integration.Tests/AgentChannelApiTests.cs#L894) · [test_browser, строка 273](../tests/e2e/test_browser.py#L273) |
| J8-R6. Клиенту: экран «Агенты» (запросы, действующие доступы, что видит агент, отозвать) и «Заявки на подтверждение» (условия, редакция, что изменилось с прошлой редакции, согласия, подтвердить / вернуть / отклонить). Указано, что агент получает вознаграждение от банка. | [test_agent, строка 48](../tests/e2e/test_agent.py#L48) · [test_agent, строка 195](../tests/e2e/test_agent.py#L195) |
| J8-R7. Банку: в очереди и карточке — канал, агент, организация; в истории — роль автора. | Нет отмеченного теста. Требуется сверка. |
| J8-R8. Пустые состояния, загрузка, сеть недоступна, 401, 409, 422, 429 — на каждом экране. На 409 — «условия изменились» и показ новой версии. | Нет отмеченного теста. Требуется сверка. |
| J8-R9. Фронт не зависит от модели: кабинет открывается и заявки подаются, пока модель качается, отвечает 30 с, упала или не хватило памяти. | Нет отмеченного теста. Требуется сверка. |
| J8-R10. Ответ ассистента — потоком или через опрос: интерфейс не блокируется, есть «Остановить», таймаут даёт ответ по правилам с пометкой. | [test_sales, строка 44](../tests/e2e/test_sales.py#L44) |
| J8-R11. Не больше `Ai:MaxConcurrent` запросов к модели, лишние сразу отвечают по правилам. Модель — отдельный контейнер с лимитом CPU и памяти. | Нет отмеченного теста. Требуется сверка. |

## J9

[Карточка и результаты](jury/J09.md)

| Требование | Проверка |
|---|---|
| J9-R1. `docs/c4.md`: C1 контекст; C2 «как есть» и «без ограничений» рядом; C3 конвейер, агентский канал, кредиты и предложения, документы; развёртывание сервера и контура банка; последовательности: заявка агента, транш, просрочка, предложение. | Нет отмеченного теста. Требуется сверка. |
| J9-R2. «Без ограничений» отвечает: что, если нет срока хакатона, одного сервера, синтетики и запрета внешних систем: OIDC и МЧД, API-шлюз банка, Kafka, выделенные сервисы, ЭП, АБС, реальные БКИ, СМЭВ, хранилище признаков, K8s в двух ЦОД, HSM, антифрод, DWH. С потоками, границами доверия и владельцами. | Нет отмеченного теста. Требуется сверка. |
| J9-R3. Таблица **«почему, где, когда»** для каждого отличия: что сейчас → что целевое → почему так сейчас → где на схеме → **измеримый признак перехода** → стоимость и риск → шаг миграции. | Нет отмеченного теста. Требуется сверка. |
| J9-R4. ADR в `docs/adr`: 0001 стек; 0002 модульный монолит процессами; 0003 outbox вместо Kafka; 0004 кредит отдельно от заявки; 0005 хранилище; 0006 gateway; 0007 доступ агента по записи в БД; 0008 автономия ИИ; 0009 четыре фронта; 0010 наблюдаемость. Контекст, варианты, решение, последствия, когда пересмотреть. | Нет отмеченного теста. Требуется сверка. |
| J9-R5. Схемы — текстом (Mermaid), собираются в CI; контейнеры на C2 сверяются с `docker-compose.yml` тестом. | Нет отмеченного теста. Требуется сверка. |
| J9-R6. Каждая стрелка подписана: что, протокол, синхронно или нет, что при сбое. | Нет отмеченного теста. Требуется сверка. |

## J10

[Карточка и результаты](jury/J10.md)

| Требование | Проверка |
|---|---|
| J10-R1. S3-совместимое хранилище в compose, открытая лицензия, образ с фиксированной версией. Предварительно SeaweedFS (Apache-2.0); **до начала проверить** лицензию, поддержку и архитектуру образа, выбор — ADR-0005. Клиент — `AWSSDK.S3`. | Нет отмеченного теста. Требуется сверка. |
| J10-R2. `S3DocumentStore : IDocumentStore`. Порт меняется: `Task AddAsync(...)`, `Task<Stream?> OpenAsync(...)`. Файл не держим в памяти целиком. Переключатель `Documents:Store`. | [J10DocumentStoreTests, строка 110](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L110) |
| J10-R3. Ключ `documents/{applicationId}/{documentId}`, без имени файла и ИНН. В БД: ключ, SHA-256, размер, тип. Дедупликации между клиентами нет: по ней можно узнать о чужом файле. | [J10DocumentStoreTests, строка 110](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L110) |
| J10-R4. Порядок: проверка → загрузка → запись в БД → видно. Сбой загрузки — 503, заявка не изменилась. Сбой записи — файл-сирота, его убирает `DocumentSweep` через 24 ч. | [J10DocumentStoreTests, строка 134](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L134) · [J10DocumentStoreTests, строка 146](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L146) · [test_chaos, строка 50](../tests/e2e/test_chaos.py#L50) |
| J10-R5. Скачивание — только через API с проверкой роли; SHA-256 сверяется; прямых и подписанных ссылок наружу нет. Бакет закрыт, шифрование на хранилище, отдельная учётка с минимальными правами. | [J10DocumentStoreTests, строка 163](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L163) · [test_bank, строка 55](../tests/e2e/test_bank.py#L55) |
| J10-R6. Перенос `bytea` → S3: пачками, повторяемый, со сверкой хеша; удаление из БД — отдельной командой после проверки. Откат — переключателем. | [J10DocumentStoreTests, строка 174](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L174) · [J10DocumentStoreTests, строка 193](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L193) · [J10DocumentStoreTests, строка 214](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L214) |
| J10-R7. Health: хранилище недоступно — `Degraded`, заявки без файлов работают. | [test_chaos, строка 50](../tests/e2e/test_chaos.py#L50) |
| J10-R8. Рост данных: `docs/data-lifecycle.md` и `DataRetentionJob`: срок и действие для документов, снимков, журнала, outbox, событий ленты, уведомлений, `ai_actions`. Снимки закрытых заявок старше срока — в архив S3 с хешем. Сначала режим «показать, что удалит». | [J10DocumentStoreTests, строка 271](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L271) · [J10DocumentStoreTests, строка 305](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L305) · [J10DocumentStoreTests, строка 337](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L337) · [J10DocumentStoreTests, строка 361](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L361) · [J10DocumentStoreTests, строка 402](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L402) · [J10DocumentStoreTests, строка 439](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L439) · [J10DocumentStoreTests, строка 454](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L454) · [RepositoryTests, строка 27](../backend/tests/AlfaVovremya.Integration.Tests/RepositoryTests.cs#L27) |
| J10-R9. Метрики размера таблиц и бакета; бэкап БД и бакета, восстановление проверено и измерено. | [J10DocumentStoreTests, строка 423](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L423) |

## J11

[Карточка и результаты](jury/J11.md)

| Требование | Проверка |
|---|---|
| J11-R1. Разрешённый список путей, по умолчанию 404. Матрица «вход × путь» — тест. | [test_gateways, строка 28](../tests/e2e/test_gateways.py#L28) |
| J11-R2. Три сети: `public`, `bank`, `data`. Gateway не видит PostgreSQL и хранилище; mock-external доступен только через `gateway-integration`. | [test_chaos, строка 92](../tests/e2e/test_chaos.py#L92) · [test_gateways, строка 100](../tests/e2e/test_gateways.py#L100) · [test_gateways, строка 106](../tests/e2e/test_gateways.py#L106) |
| J11-R3. Разные лимиты, размер тела, CSP, таймауты, журналы; `X-Request-Id` сквозной через все входы; внешние `X-Request-Id` и `X-Forwarded-For` перезаписываются. | [test_gateways, строка 43](../tests/e2e/test_gateways.py#L43) · [test_gateways, строка 73](../tests/e2e/test_gateways.py#L73) · [test_gateways, строка 130](../tests/e2e/test_gateways.py#L130) |
| J11-R4. `gateway-bank`: список разрешённых адресов; на сервере по умолчанию закрыт снаружи, для защиты открываем адресам команды и жюри. | Нет отмеченного теста. Требуется сверка. |
| J11-R5. `gateway-integration`: единый исходящий путь, список разрешённых узлов, журнал вызовов без персональных данных, метрики по источнику. | [test_gateways, строка 113](../tests/e2e/test_gateways.py#L113) · [test_gateways, строка 121](../tests/e2e/test_gateways.py#L121) |
| J11-R6. Демо-методы (сброс, сбои, имитация времени) — только через `gateway-bank` с ролью сотрудника и включёнными флагами. Из кабинета клиента эти кнопки уходят; демо-выписка клиента переносится в `GET /companies/{inn}/demo-statement` под его токеном. | [test_gateways, строка 35](../tests/e2e/test_gateways.py#L35) |
| J11-R7. TLS на сервере для обоих входов, HSTS, перенаправление с HTTP. | Нет отмеченного теста. Требуется сверка. |

## J12

[Карточка и результаты](jury/J12.md)

| Требование | Проверка |
|---|---|
| J12-R1. Профиль `obs`: сборщик OpenTelemetry, Prometheus, Tempo, Loki, Grafana. Стенд работает и без профиля. Grafana — только через банковский вход, с паролем. | Нет отмеченного теста. Требуется сверка. |
| J12-R2. Трассировка: gateway → API → БД → outbox → worker → внешний источник **одной трассой**: контекст сохраняется в сообщении очереди. В логах — `traceId`. | [J12ObservabilityTests, строка 28](../backend/tests/AlfaVovremya.Integration.Tests/J12ObservabilityTests.cs#L28) |
| J12-R3. Логи — JSON, без ПДн: ИНН маскируется, тела запросов, токены и файлы не пишутся. Тест на маскирование. | [J12ObservabilityTests, строка 25](../backend/tests/AlfaVovremya.Integration.Tests/J12ObservabilityTests.cs#L25) · [test_gateways, строка 130](../tests/e2e/test_gateways.py#L130) |
| J12-R4. Метки ограничены: без ИНН, ID заявки и имён. | [J12ObservabilityTests, строка 52](../backend/tests/AlfaVovremya.Integration.Tests/J12ObservabilityTests.cs#L52) |
| J12-R5. Пять дашбордов в репозитории, подключаются сами. | Нет отмеченного теста. Требуется сверка. |
| J12-R6. Алерты правилами, каждый с порогом, смыслом и инструкцией: очередь старше 60 с, dead letter > 0, ошибки > 2%, предохранитель разомкнут > 1 мин, расхождение остатков, хранилище недоступно. | Нет отмеченного теста. Требуется сверка. |
| J12-R7. SLO **[допущение]**: доступность 99,5%, решение без человека p95 ≤ 10 с, API p95 ≤ 300 мс; измеренные значения рядом. | Нет отмеченного теста. Требуется сверка. |
| J12-R8. `docs/observability.md`: каждая метрика — определение, формула, источник, норма, порог, что делать, где на дашборде. CI сверяет список с `/metrics`. | [J12ObservabilityTests, строка 52](../backend/tests/AlfaVovremya.Integration.Tests/J12ObservabilityTests.cs#L52) |

## J13

[Карточка и результаты](jury/J13.md)

| Требование | Проверка |
|---|---|
| J13-R1. Всё в `main` до тега; ветки слиты, ссылки проверяет CI. | Нет отмеченного теста. Требуется сверка. |
| J13-R2. `docs/testing.md` обычным текстом: цели и риски → уровни и **почему** именно такие → что проверяем на каждом → данные и изоляция → окружение → как запустить → тест-кейсы (ID, предусловие, шаги, ожидание) по ролям и рискам → **чего не проверяем и почему** → результаты с датой, коммитом и окружением → найденные дефекты. | Нет отмеченного теста. Требуется сверка. |
| J13-R3. README проверяет человек, который не писал код: засекает время, записывает затруднения. | Нет отмеченного теста. Требуется сверка. |
| J13-R4. Презентация пересобрана; исходник лежит рядом с PDF. | Нет отмеченного теста. Требуется сверка. |

## J14

[Карточка и результаты](jury/J14.md)

| Требование | Проверка |
|---|---|
| J14-R1. `tests/e2e`, pytest + Playwright, версии зафиксированы. `e2e_smoke.py` удаляется после переноса **всех** 11 сценариев; таблица «старый шаг → новый тест». | [test_agent, строка 195](../tests/e2e/test_agent.py#L195) |
| J14-R2. Каждый тест создаёт **свою** компанию: уникальный корректный ИНН, профиль из образца персоны (перенести из `load_test.py seed`; mock-external принимает профиль теста через `/admin/companies`, только в тестовом режиме), свой агент и вход. | [test_lending, строка 37](../tests/e2e/test_lending.py#L37) |
| J14-R3. Запрещены: `/demo/reset`, общие изменяемые переменные, порядок, `sleep` вместо ожидания условия. Сбои источников — по ИНН, а не на весь стенд: иначе параллельные тесты мешают друг другу. | [test_client, строка 84](../tests/e2e/test_client.py#L84) |
| J14-R4. Подготовка через API, проверка одного поведения. Имя: `test_<роль>_<действие>_<условие>_<результат>`. | Нет отмеченного теста. Требуется сверка. |
| J14-R5. Уровни: `smoke` (≤ 1 мин), `api`, `browser`, `journey` (полные пути), `chaos` (падения контейнеров; отдельно и последовательно). | Нет отмеченного теста. Требуется сверка. |
| J14-R6. Полные пути: агент → выдача; прямой клиент; транши; просрочка и новый график; предложение банка. | [test_agent, строка 66](../tests/e2e/test_agent.py#L66) · [test_agent, строка 195](../tests/e2e/test_agent.py#L195) |
| J14-R7. Падение сохраняет: запросы, трассу браузера, скриншот, `traceId`. | Нет отмеченного теста. Требуется сверка. |
| J14-R8. CI: поднять compose → `smoke`, `api`, `browser` при каждом PR; всё — ночью и перед тегом. Случайный порядок, 4 потока. | Нет отмеченного теста. Требуется сверка. |

## J15

[Карточка и результаты](jury/J15.md)

| Требование | Проверка |
|---|---|
| J15-R1. Матрица `docs/traceability.md`: требование ТЗ и каждый `J-R` → тест → документ → статус. Собирается скриптом по меткам в тестах; в CI пустая клетка — ошибка. | Нет отмеченного теста. Требуется сверка. |
| J15-R2. Покрытие бэкенда измеряется (сейчас нет) и публикуется; порог — `Domain` ≥ 90%, `Application` ≥ 80%, изменённый код ≥ 80%. Сначала записать текущее как «до». | Нет отмеченного теста. Требуется сверка. |
| J15-R3. Фронт: Vitest + Testing Library (сейчас 0 тестов): расчёты и форматирование, статусы, `Gated`, формы, ошибки, черновики. Порог `shared` ≥ 80%. | [client-session.test, строка 61](../frontend/tests/client-session.test.ts#L61) · [client-session.test, строка 69](../frontend/tests/client-session.test.ts#L69) · [client-session.test, строка 76](../frontend/tests/client-session.test.ts#L76) · [client-session.test, строка 87](../frontend/tests/client-session.test.ts#L87) · [formatting.test, строка 5](../frontend/tests/formatting.test.ts#L5) · [formatting.test, строка 17](../frontend/tests/formatting.test.ts#L17) · [simulation-state.test, строка 43](../frontend/tests/simulation-state.test.ts#L43) |
| J15-R4. Мутационное тестирование `Lending`, `Scoring`, прав — Stryker.NET; результат в отчёт. | Нет отмеченного теста. Требуется сверка. |
| J15-R5. Нефункциональные: нагрузка (J7), сбои (`chaos`), безопасность (матрица прав, Trivy, gitleaks, ZAP baseline), доступность (axe), миграции с базы отбора, восстановление. | [test_chaos, строка 50](../tests/e2e/test_chaos.py#L50) · [test_security, строка 71](../tests/e2e/test_security.py#L71) |
| J15-R6. Качество ИИ: 40 вопросов, доля верных фактов, срабатывания защиты, время — с моделью и без. | Нет отмеченного теста. Требуется сверка. |
| J15-R7. Полнота документов — чек-лист J13 с владельцем и датой сверки с кодом. | Нет отмеченного теста. Требуется сверка. |

## J16

[Карточка и результаты](jury/J16.md)

| Требование | Проверка |
|---|---|
| J16-R1. Все расчёты платежа — на сервере. `annuityPayment` во фронте удаляется, `Apply` берёт расчёт из API. | Нет отмеченного теста. Требуется сверка. |
| J16-R2. Полный проход: 5 компаний × 4 продукта × (минимум, типовая, максимум, выше лимита) × залог × поручительство. Автоматически через API: инварианты «калькулятор = заявка = оферта», «сумма ≤ лимит», «платёж > 0», «причина у каждого отказа». Плюс ручной проход интерфейса. | [J16CalculatorTests, строка 85](../backend/tests/AlfaVovremya.Application.Tests/J16CalculatorTests.cs#L85) · [simulation-state.test, строка 32](../frontend/tests/simulation-state.test.ts#L32) · [simulation-state.test, строка 55](../frontend/tests/simulation-state.test.ts#L55) · [test_browser, строка 145](../tests/e2e/test_browser.py#L145) |
| J16-R3. Ввод: пусто, буквы, отрицательное, дробное, вставка с пробелами, очень большое, быстрая смена параметров (устаревший ответ не показывается). | Нет отмеченного теста. Требуется сверка. |
| J16-R4. Овердрафт: второй при действующем, после закрытия, при структурном оттоке, без оборотов, с открытой заявкой. | [test_client, строка 39](../tests/e2e/test_client.py#L39) |
| J16-R5. Новый ИНН: либо работает регистрация синтетической компании (mock генерирует профиль по ИНН), либо текст README и экрана одинаков. **Делаем регистрацию.** | [client-session.test, строка 27](../frontend/tests/client-session.test.ts#L27) · [client-session.test, строка 50](../frontend/tests/client-session.test.ts#L50) · [simulation-state.test, строка 22](../frontend/tests/simulation-state.test.ts#L22) · [test_browser, строка 48](../tests/e2e/test_browser.py#L48) |
| J16-R6. Журнал найденного — в `docs/testing.md`: шаги, ожидалось, получилось, тест, коммит. | Нет отмеченного теста. Требуется сверка. |

## J17

[Карточка и результаты](jury/J17.md)

| Требование | Проверка |
|---|---|
| J17-R1. Таблица `draft_checks`: `Id, ApplicationId, Revision, Gate, Status, Message, Action, StartedAt, FinishedAt, Attempt`. Уникально `(ApplicationId, Revision, Gate)`. | Нет отмеченного теста. Требуется сверка. |
| J17-R2. Статусы: `Queued → Running → Passed \| Warning \| Blocked \| Failed`. Правка черновика увеличивает редакцию: старые результаты → `Superseded`, новая проверка ставится в очередь в той же транзакции. | [J17DraftCheckTests, строка 88](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L88) |
| J17-R3. Гейты — классы `IDraftGate { Code; Severity; Task<GateResult> CheckAsync(DraftContext, ct) }`. Новый гейт = класс + строка регистрации. Выполняются параллельно, каждый в **своём scope** (DbContext не потокобезопасен), таймаут 5 с на гейт. | [J17DraftCheckTests, строка 134](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L134) |
| J17-R4. **Запрещено в гейтах:** БКИ, PD, балл, стоп-факторы, DSCR, прогноз одобрения. Согласий ещё нет, решение принимает банк. Архитектурный тест: модуль гейтов не ссылается на `Scoring`. | [J07ArchitectureTests, строка 78](../backend/tests/AlfaVovremya.Application.Tests/J07ArchitectureTests.cs#L78) |
| J17-R5. Отправка клиенту: сервер ждёт завершения проверок текущей редакции. Не завершены — 409 «проверки идут» и `retryAfter`; есть `Blocked` — 422 со списком; `Warning` — нужен `acknowledgeWarnings=true`, подтверждение пишется в журнал. | [J17DraftCheckTests, строка 122](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L122) |
| J17-R6. Источник недоступен — `Failed` с повтором; после исчерпания повторов агент может отправить с подтверждением: сбой внешней системы не останавливает продажу. | [J17DraftCheckTests, строка 99](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L99) |
| J17-R7. API `GET …/applications/{id}/checks`, `POST …/checks/retry`. Интерфейс: панель проверок с живым обновлением, действие у каждой проблемы («Загрузить», «Продлить доступ»). | [test_agent, строка 147](../tests/e2e/test_agent.py#L147) · [test_agent, строка 179](../tests/e2e/test_agent.py#L179) |
| J17-R8. Клиент видит итог «Проверено: комплектность, условия, дубли» без внутренних сообщений. Повторяемые проверки — автоматически по событиям: загружен документ, продлён доступ. | [DraftCheckWorkflowTests, строка 60](../backend/tests/AlfaVovremya.Integration.Tests/DraftCheckWorkflowTests.cs#L60) · [test_agent, строка 130](../tests/e2e/test_agent.py#L130) · [test_agent, строка 147](../tests/e2e/test_agent.py#L147) |
| J17-R9. **ИИ.** Независимые инструменты ассистента (`CreditAssistant.AskAsync`, сейчас `foreach … await`) выполняются параллельно, каждый в своём scope. | Нет отмеченного теста. Требуется сверка. |
| J17-R10. **ИИ.** Ответ `AgentLoopAsync` проходит `FactGuard` по результатам инструментов этого ответа (сейчас не проходит). Есть число, которого нет в данных, — ответ по правилам. Гейты ответа: числа, обещание одобрения, чужие данные, запрещённые действия. Срабатывания считаются в метриках. | Нет отмеченного теста. Требуется сверка. |

## J18

[Карточка и результаты](jury/J18.md)

| Требование | Проверка |
|---|---|
| J18-R1. `AutonomyPolicy`: `(роль, инструмент) → максимальный уровень`. Неизвестный инструмент — 0. Проверка на сервере до выполнения. | [J18AutonomyTests, строка 22](../backend/tests/AlfaVovremya.Domain.Tests/J18AutonomyTests.cs#L22) · [J18AutonomyTests, строка 26](../backend/tests/AlfaVovremya.Domain.Tests/J18AutonomyTests.cs#L26) |
| J18-R2. **Никогда, ни на одном уровне:** согласия, подтверждение заявки, принятие оферты, подпись, решение, выдача, запрос доступа к клиенту. Этих инструментов в каталоге нет — тест перечисляет каталог. | [J18AutonomyTests, строка 11](../backend/tests/AlfaVovremya.Domain.Tests/J18AutonomyTests.cs#L11) |
| J18-R3. Уровень 2: агент пишет «нужно 2 млн на склад» → `NeedParser` + `ProductRecommender` → предложение: продукт, сумма, срок, источники каждого числа. Уровень 3: «Создать черновик» → `AgentDraftService` с правами **агента**, а не системы. | Нет отмеченного теста. Требуется сверка. |
| J18-R4. Таблица `ai_actions`: запрос, предложенное действие, уровень, входные данные, кто подтвердил, результат, версия модели. Откат — удаление созданного черновика до отправки. | Нет отмеченного теста. Требуется сверка. |
| J18-R5. Выключатель `Ai:MaxAutonomy` без пересборки: 0 — только ответы. Лимит действий на агента в час. | [J17DraftCheckTests, строка 206](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L206) |
| J18-R6. Условия перехода на уровень 4 — измеримые **[допущение]**: ≥ 500 действий уровня 3, ≥ 98% подтверждено без правки, 0 нарушений прав, откат проверен. | Нет отмеченного теста. Требуется сверка. |
