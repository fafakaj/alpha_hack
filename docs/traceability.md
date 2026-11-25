# Связь требований с проверками

Источник требований — [ТЗ жюри](jury-spec.md). Таблица собирается по меткам в именах тестов и комментариям `# verifies:`. Ссылка ведёт к проверке. Результаты запусков и ручная приёмка находятся в карточке соответствующего замечания. Привязка к тесту подтверждает проверяемую им часть требования.

## J1

[Карточка и результаты](jury/J01.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J1-R1. Обработчик `OfferScan` для каждого клиента: все продукты × сетка сумм через **тот же** `DecisionEngine`. Результат — лучшее предложение по каждому продукту, которое движок одобрил бы без человека или с пометкой «решит аналитик». | [J01OfferTests, строка 359](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L359) | [Карточка J1](jury/J01.md) | Есть автоматические проверки |
| J1-R2. Запуск: раз в сутки, по событию и вручную. События: найден кассовый разрыв; кредит погашен на 50%; кредит закрыт; выручка выросла на 15%; истекает лимит; отказ снят (выполнен план из паспорта решения). | [J01OfferTests, строка 62](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L62) | [Карточка J1](jury/J01.md) | Есть автоматические проверки |
| J1-R3. `bank_offers`: `Id, CompanyInn, Product, Amount, TermMonths, Rate, MonthlyPayment, Trigger, Reasons, Priority, Status, ValidUntil, Channel, AgentId, SentBy, SentAt, ViewedAt, ApplicationId, PolicyVersion, ModelVersion, Internal(jsonb: PD, грейд, DSCR)`. Одно открытое на `(CompanyInn, Product)`. | Требуется привязка проверки | [Карточка J1](jury/J01.md) | Нужна сверка |
| J1-R4. Статусы: `New → Sent → Viewed → Applied → Disbursed`, ветви `Dismissed, Declined, Expired, Withdrawn`. Срок 30 дней. | Требуется привязка проверки | [Карточка J1](jury/J01.md) | Нужна сверка |
| J1-R5. Не предлагаем: просрочка или красный сигнал; открытая заявка на продукт; стоп-фактор; структурный отток; клиент закрыл предложение этого продукта меньше 60 дней назад; клиент отключил предложения; больше двух предложений за 30 дней. **[допущение]** | [J01OfferTests, строка 253](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L253) · [J01OfferTests, строка 282](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L282) | [Карточка J1](jury/J01.md) | Есть автоматические проверки |
| J1-R6. Приоритет прозрачен: `шанс одобрения × ценность клиенту × срочность`, составляющие видны менеджеру. Доход банка в приоритет **не входит**: предлагаем нужное, а не дорогое. | Требуется привязка проверки | [Карточка J1](jury/J01.md) | Нужна сверка |
| J1-R7. Мягкий запрос БКИ — только при согласии клиента, данном при регистрации; без него — по данным банка с пометкой. | Требуется привязка проверки | [Карточка J1](jury/J01.md) | Нужна сверка |
| J1-R8. Клиент: блок «Для вас одобрено предварительно» на главной и страница «Предложения»: сумма, ставка, платёж, почему сейчас, срок, «Оформить», «Неинтересно» с причиной. Переключатель «Не получать предложения». | Требуется привязка проверки | [Карточка J1](jury/J01.md) | Нужна сверка |
| J1-R9. «Оформить» открывает заявку с подставленными условиями и `offerId`. Сервер проверяет владельца, срок и статус; `ApplicationSource.BankOffer`. Решение принимает конвейер заново; если хуже предложенного — объясняем, какие данные изменились. | [J01OfferTests, строка 232](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L232) | [Карточка J1](jury/J01.md) | Есть автоматические проверки |
| J1-R10. Агент: задача «Предложите клиенту», **только при действующем доступе** с правом готовить заявки. Черновик создаётся с этими условиями. Без доступа агент о предложении не узнаёт. | [J01OfferTests, строка 332](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L332) | [Карточка J1](jury/J01.md) | Есть автоматические проверки |
| J1-R11. Ассистент отвечает «что банк может мне предложить» по тем же записям. | Требуется привязка проверки | [Карточка J1](jury/J01.md) | Нужна сверка |
| J1-R12. Новая роль `manager` (учётка `manager` / `alfa-demo`), токен бэк-офиса. Видит предложения и каналы; **не видит** PD, балл, снимок и не решает по заявкам. | [J01OfferTests, строка 206](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L206) | [Карточка J1](jury/J01.md) | Есть автоматические проверки |
| J1-R13. «Возможности»: список с фильтрами (повод, продукт, отрасль, статус), карточка клиента: почему сейчас, аргументы, ответы на возражения, история контактов. Действия: отправить, отозвать, передать агенту, отложить. | Требуется привязка проверки | [Карточка J1](jury/J01.md) | Нужна сверка |
| J1-R14. «Кампании»: сегмент → предпросмотр и число клиентов → запуск → остановка. Права на запуск — `marketing`. Частотные ограничения R5 действуют всегда. | [J01OfferTests, строка 313](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L313) | [Карточка J1](jury/J01.md) | Есть автоматические проверки |
| J1-R15. Причины отказа клиентов — отчёт. | Требуется привязка проверки | [Карточка J1](jury/J01.md) | Нужна сверка |
| J1-R16. Контрольная группа 10% по ИНН (есть `RadarControlGroup`): предложение рассчитано, но не показано. Эффект = разница долей заявок; до достаточного числа наблюдений пишем «данных мало». | [J01OfferTests, строка 299](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L299) | [Карточка J1](jury/J01.md) | Есть автоматические проверки |
| J1-R17. Воронка: рассчитано → отправлено → просмотрено → заявка → одобрено → выдано, суммы и время, по каналам, поводам, продуктам. Отдельно — просрочка выданного по предложениям (J3): продажа не должна ухудшать портфель. | [J01OfferTests, строка 114](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L114) | [Карточка J1](jury/J01.md) | Есть автоматические проверки |
| J1-R18. В `business/model.py` — рычаг «предложения банка» с допущениями. | Требуется привязка проверки | [Карточка J1](jury/J01.md) | Нужна сверка |

## J2

[Карточка и результаты](jury/J02.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J2-R1. План траншей в заявке: 1–4, у каждого сумма, ожидаемый месяц, цель, нужный документ. Сумма траншей = сумме заявки, минимальный транш — 10% и не меньше минимума продукта. Овердрафт и экспресс — без траншей. | [J02TrancheTests, строка 63](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L63) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R2. План вводят клиент в заявке и агент в черновике, аналитик меняет в контроферте; входит в оферту и её отпечаток, который подписывает клиент. | [J02TrancheTests, строка 80](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L80) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R3. `tranches`: `Id, LoanId, No, Amount, PlannedOn, Purpose, Status, RequestedAt, DecidedBy, DisbursedOn, Comment, xmin`. Статусы: `Planned → Requested → Approved → Disbursed`, ветви `NeedInfo`, `Declined`, `Cancelled`, `Expired`. | Требуется привязка проверки | [Карточка J2](jury/J02.md) | Нужна сверка |
| J2-R4. Первый транш — при подписании. Период выборки 12 мес. **[допущение]**, затем невыбранное аннулируется. | [J02TrancheTests, строка 195](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L195) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R5. Проверки перед каждым следующим: нет просрочки; предыдущий транш подтверждён документом; документ на этот приложен; стоп-факторы по свежим данным; лимит и LTV с учётом остатка; оферта не истекла; нет второго запроса в работе. Каждая показывается клиенту как «выполнено / что сделать». | [J02TrancheTests, строка 136](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L136) · [J02TrancheTests, строка 159](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L159) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R6. Решает аналитик: одобрить, запросить документ, отклонить. Транш от 50 млн ₽ или решение при красном сигнале — две подписи. | [J02TrancheTests, строка 169](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L169) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R7. График пересчитывается от выданного; срок окончания не меняется. Внутри неполного периода проценты за фактические дни / 365. | [J02TrancheTests, строка 90](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L90) · [J02TrancheTests, строка 102](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L102) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R8. Плата за невыбранный лимит 0,5% годовых **[допущение]**: в оферте, калькуляторе и графике, одинаково. | Требуется привязка проверки | [Карточка J2](jury/J02.md) | Нужна сверка |
| J2-R9. DSCR, лимит на клиента и `OwnExposures` считают **полный** утверждённый лимит до его аннулирования. | Требуется привязка проверки | [Карточка J2](jury/J02.md) | Нужна сверка |
| J2-R10. Вознаграждение агента — с каждого выданного транша. Индекс `AppDbContext.cs:230` → `(ApplicationId, TrancheNo)`. Потолок 150 000 ₽ — на заявку суммарно. | [J02TrancheTests, строка 251](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L251) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R11. Калькулятор: «Одной суммой / Частями», сравнение процентов за срок. | Требуется привязка проверки | [Карточка J2](jury/J02.md) | Нужна сверка |
| J2-R12. Договор фиксирует план; изменение плана после подписания — через аналитика и новую подпись клиента. | [J02TrancheTests, строка 40](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L40) · [J03ServicingApiTests, строка 174](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L174) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R13. `TrancheAdvisor` в домене, **правила, без ИИ**. Ответ: `частями / одной суммой / без разницы`, предложенный план, выгода в рублях, причины. | [J02TrancheTests, строка 266](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L266) · [J02TrancheTests, строка 277](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L277) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R14. Выгода = проценты при одной сумме − проценты при траншах − плата за невыбранный лимит. Считает сервер тем же графиком, что и договор (J3-R5, J2-R7). Пример для проверки порядка величины, без погашения долга: 45 млн под 21%, транши 20 сразу, 15 через 3 мес., 10 через 6 мес. → проценты меньше на 1 837 500 ₽, плата за невыбранное 43 750 ₽, выгода около **1,79 млн ₽**. | [J02TrancheTests, строка 296](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L296) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R15. Даты этапов вводит клиент или агент. Не введены — совет помечен «пример», дат система не придумывает. | [J02TrancheTests, строка 284](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L284) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R16. Где видно: калькулятор и заявка клиента; подготовка черновика у агента (с текстом «как объяснить клиенту»); карточка аналитика. Один расчёт — одни числа у всех троих. | [J03ServicingApiTests, строка 260](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L260) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R17. Агент может применить совет, изменить или отклонить; отклонение — с причиной в журнал. Клиент видит совет сам и подтверждает план в редакции черновика. Без его подтверждения плана нет. | Требуется привязка проверки | [Карточка J2](jury/J02.md) | Нужна сверка |
| J2-R18. Агенту невыгодно дробить или склеивать: сумма вознаграждения по траншам равна вознаграждению одной выдачи, потолок общий (J2-R10). Тест на равенство, в том числе около потолка. | [J02TrancheTests, строка 229](../backend/tests/AlfaVovremya.Domain.Tests/J02TrancheTests.cs#L229) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |
| J2-R19. ИИ (ассистент, подсказка агенту) только пересказывает совет; числа проходят `FactGuard`. Совета нет — ИИ его не даёт. | Требуется привязка проверки | [Карточка J2](jury/J02.md) | Нужна сверка |
| J2-R20. Метрики: показано советов, применено, изменено, отклонено с причинами, средняя выгода. | [PilotMetricsTests, строка 64](../backend/tests/AlfaVovremya.Application.Tests/PilotMetricsTests.cs#L64) · [tranche-advice-metrics.test, строка 14](../frontend/tests/tranche-advice-metrics.test.ts#L14) · [test_agent, строка 94](../tests/e2e/test_agent.py#L94) · [test_browser, строка 96](../tests/e2e/test_browser.py#L96) · [test_lending, строка 146](../tests/e2e/test_lending.py#L146) | [Карточка J2](jury/J02.md) | Есть автоматические проверки |

## J3

[Карточка и результаты](jury/J03.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J3-R1. Агрегат `Domain/Lending/Loan`, отдельно от заявки. Создаётся в той же транзакции, что переход в `DISBURSED` (место — `AppDbContext.SaveChangesAsync`, рядом с вознаграждением). Уникальный индекс по `ApplicationId`. | [J03LoanStorageTests, строка 58](../backend/tests/AlfaVovremya.Integration.Tests/J03LoanStorageTests.cs#L58) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R2. Миграция создаёт `Loan` для уже выданных заявок: дата — из истории, график — по оферте. | [J03LoanStorageTests, строка 134](../backend/tests/AlfaVovremya.Integration.Tests/J03LoanStorageTests.cs#L134) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R3. Статусы и переходы — таблица, как у заявки: `Active, Overdue, Restructured, Default, Closed`. Диаграмма — в [jury-notes.md](jury-notes.md), J3. | Требуется привязка проверки | [Карточка J3](jury/J03.md) | Нужна сверка |
| J3-R4. Остатки в `loans` равны сумме операций. Ежедневная сверка; расхождение — метрика и «Требуют внимания». | [J03ServicingApiTests, строка 159](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L159) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R5. График аннуитетный, тот же `Finance.AnnuityPayment`: платёж на экране оферты и в графике совпадает до копейки. Сумма основного долга равна выданному. | [J03LoanTests, строка 38](../backend/tests/AlfaVovremya.Domain.Tests/J03LoanTests.cs#L38) · [J03LoanStorageTests, строка 58](../backend/tests/AlfaVovremya.Integration.Tests/J03LoanStorageTests.cs#L58) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R6. Очерёдность зачисления **[допущение]**: просроченные проценты → просроченный долг → текущие проценты → текущий долг → пени. Переплата остаётся как аванс до ближайшего платежа. | [J03LoanTests, строка 86](../backend/tests/AlfaVovremya.Domain.Tests/J03LoanTests.cs#L86) · [J03LoanTests, строка 109](../backend/tests/AlfaVovremya.Domain.Tests/J03LoanTests.cs#L109) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R7. Пени **[допущение]** 0,05% в день на просроченную сумму, без капитализации. | [J03LoanTests, строка 170](../backend/tests/AlfaVovremya.Domain.Tests/J03LoanTests.cs#L170) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R8. `DaysPastDue` — от самого старого неоплаченного платежа. 1–89 — `Overdue`, 90 — `Default` **[допущение]**. | [J03LoanTests, строка 149](../backend/tests/AlfaVovremya.Domain.Tests/J03LoanTests.cs#L149) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R9. Досрочное: полное и частичное, в день заявления, на выбор — меньше срок или меньше платёж. Показываем экономию до подтверждения. Комиссии нет **[допущение]**. | [J03ServicingTests, строка 66](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L66) · [J03ServicingTests, строка 86](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L86) · [J03ServicingTests, строка 112](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L112) · [J03ServicingTests, строка 125](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L125) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R10. Новый график: клиент просит отсрочку основного долга 1–6 мес. и/или продление до максимума продукта. Решает аналитик; новый DSCR — через `DecisionEngine`; от 50 млн ₽ — две подписи. Старая версия графика сохраняется. | [J03ServicingTests, строка 146](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L146) · [J03ServicingTests, строка 169](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L169) · [J03ServicingTests, строка 181](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L181) · [J03ServicingTests, строка 201](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L201) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R11. Овердрафт: использование лимита, гашение с поступлений, проценты за день на использованное, плата за лимит, окончание и продление лимита. Непрерывный минус больше 60 дней **[допущение]** — `Overdue`. | [J03ServicingTests, строка 45](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L45) · [J03ServicingTests, строка 213](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L213) · [J03ServicingTests, строка 231](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L231) · [J03ServicingTests, строка 250](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L250) · [J03ServicingApiTests, строка 199](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L199) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R12. Сторно операции — новой операцией со ссылкой, только аналитик, с причиной. | [J03ServicingTests, строка 270](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L270) · [J03ServicingTests, строка 286](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L286) · [J03ServicingApiTests, строка 140](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L140) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R13. Сигнал создаёт уведомление клиенту («что будет» и «что сделать») и аналитику **до** даты платежа. Повтор не дублируется, закрывается сам. Так выполняется обещание на экране выдачи. | [J03ServicingTests, строка 300](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L300) · [J03ServicingTests, строка 309](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L309) · [J03ServicingTests, строка 325](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L325) · [calculator.test, строка 22](../frontend/tests/calculator.test.ts#L22) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R14. В mock-external — переключатель «поступления упали» по ИНН и коэффициенту, как нынешний `/admin/faults`. | [test_lending, строка 62](../tests/e2e/test_lending.py#L62) · [test_lending, строка 71](../tests/e2e/test_lending.py#L71) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R15. `OwnExposures` для выданного берёт остаток `Loan` (плюс невыбранные транши), закрытый кредит — 0. `Duplicate` разрешает новый овердрафт после закрытия прежнего. | Требуется привязка проверки | [Карточка J3](jury/J03.md) | Нужна сверка |
| J3-R16. Просрочка в банке — стоп-фактор для новой заявки и предложений (J1). | [J03LinksTests, строка 92](../backend/tests/AlfaVovremya.Application.Tests/J03LinksTests.cs#L92) · [J01OfferTests, строка 281](../backend/tests/AlfaVovremya.Integration.Tests/J01OfferTests.cs#L281) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R17. `CompanyInsightsService.LoansAsync` строит прогноз по реальному графику, включая овердрафт (баг J16-9). | [J03LinksTests, строка 111](../backend/tests/AlfaVovremya.Application.Tests/J03LinksTests.cs#L111) · [J03LinksTests, строка 135](../backend/tests/AlfaVovremya.Application.Tests/J03LinksTests.cs#L135) · [J16CalculatorTests, строка 288](../backend/tests/AlfaVovremya.Application.Tests/J16CalculatorTests.cs#L288) · [J16CalculatorTests, строка 302](../backend/tests/AlfaVovremya.Application.Tests/J16CalculatorTests.cs#L302) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R18. Клиент: «Мои кредиты», карточка с графиком и прогрессом, «Погасить досрочно» с расчётом, «Изменить график». | Требуется привязка проверки | [Карточка J3](jury/J03.md) | Нужна сверка |
| J3-R19. Банк: «Портфель»: объём, 0 / 1–30 / 31–60 / 61–90 / 90+, сигналы, миграция между корзинами, очередь запросов на новый график. | [J03ServicingTests, строка 342](../backend/tests/AlfaVovremya.Domain.Tests/J03ServicingTests.cs#L342) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |
| J3-R20. Агент видит только «действует / закрыт». | Требуется привязка проверки | [Карточка J3](jury/J03.md) | Нужна сверка |
| J3-R21. Экспорт графика и операций в CSV. | [J03ServicingApiTests, строка 81](../backend/tests/AlfaVovremya.Integration.Tests/J03ServicingApiTests.cs#L81) | [Карточка J3](jury/J03.md) | Есть автоматические проверки |

## J4

[Карточка и результаты](jury/J04.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J4-R1. Структура: `src/apps/{landing,client,agent,bank}`, `src/shared/{ui,api,domain,access}`. Приложение не импортирует другое приложение, `shared` не импортирует `apps` — проверка импортов в CI. | [check-build, строка 7](../frontend/scripts/check-build.mjs#L7) | [Карточка J4](jury/J04.md) | Есть автоматические проверки |
| J4-R2. Сборка Vite с четырьмя HTML: `/`, `/app/`, `/agent/`, `/backoffice/`. Старые адреса клиента (`/app/...`) работают, `/start` → `/app/start`. `/backoffice/` живёт только на банковском входе (J11); на публичном — 404. Переход между ролями в демо-панели — по адресу из `VITE_BANK_URL`. | Требуется привязка проверки | [Карточка J4](jury/J04.md) | Нужна сверка |
| J4-R3. Лендинг: без `StoreProvider`, токенов и запросов к кабинетам; демо-цифры — статические, с подписью. JS лендинга без сжатия — **не больше 40%** от нынешних 678 КБ; остальные экраны — `lazy`. | Требуется привязка проверки | [Карточка J4](jury/J04.md) | Нужна сверка |
| J4-R4. На лендинге — «Войти» и «Стать клиентом». Вход сотрудника и агента — не на лендинге. Блок «Для банка» остаётся как рассказ о продукте, без ссылки в бэк-офис. | Требуется привязка проверки | [Карточка J4](jury/J04.md) | Нужна сверка |
| J4-R5. Свой ключ токена, свой выход, свой заголовок вкладки у каждого приложения. Вход в одно не даёт прав в другом. Истёкший токен ведёт на вход своего приложения с возвратом. | Требуется привязка проверки | [Карточка J4](jury/J04.md) | Нужна сверка |
| J4-R6. Демо-панель — отдельный модуль, включается `VITE_DEMO=true`; на сервере для показа ролей — да, сброс — нет. | Требуется привязка проверки | [Карточка J4](jury/J04.md) | Нужна сверка |
| J4-R7. Кабинет клиента: меню «Главная, Предложения, Заявки, Кредиты, Агенты, Калькулятор», без рекламных блоков. | Требуется привязка проверки | [Карточка J4](jury/J04.md) | Нужна сверка |
| J4-R8. CSP у каждого приложения своя. | Требуется привязка проверки | [Карточка J4](jury/J04.md) | Нужна сверка |
| J4-R9. Мобильная ширина 390 и 1440, axe без критических ошибок на всех новых экранах. | Требуется привязка проверки | [Карточка J4](jury/J04.md) | Нужна сверка |

## J5

[Карточка и результаты](jury/J05.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J5-R1. `<Gated action="…">` читает `availableActions` (F3): нет действия — не рисует, `allowed=false` — неактивный элемент с причиной. | [client-session.test, строка 35](../frontend/tests/client-session.test.ts#L35) · [test_browser, строка 173](../tests/e2e/test_browser.py#L173) · [test_browser, строка 185](../tests/e2e/test_browser.py#L185) | [Карточка J5](jury/J05.md) | Есть автоматические проверки |
| J5-R2. Неактивный элемент — `aria-disabled`, а не `disabled`: получает фокус. Причина — тултип по наведению, фокусу и нажатию **и** текстом рядом для главного действия экрана; `aria-describedby`. `title` для причин не используем. | [reasons.test, строка 29](../frontend/tests/reasons.test.ts#L29) | [Карточка J5](jury/J05.md) | Есть автоматические проверки |
| J5-R3. `<Hidden>`: «Видно только банку» вместо пустоты — у агента на месте оценки, у менеджера на месте PD. | Требуется привязка проверки | [Карточка J5](jury/J05.md) | Нужна сверка |
| J5-R4. `/…` чужой роли — экран «Нет доступа»: какая роль нужна, куда можно пойти. Тихая переадресация `BankLayout` для маркетинга убирается. | Требуется привязка проверки | [Карточка J5](jury/J05.md) | Нужна сверка |
| J5-R5. Сервер остаётся защитой: 403/404 независимо от интерфейса. | [AgentChannelApiTests, строка 231](../backend/tests/AlfaVovremya.Integration.Tests/AgentChannelApiTests.cs#L231) · [test_security, строка 64](../tests/e2e/test_security.py#L64) | [Карточка J5](jury/J05.md) | Есть автоматические проверки |
| J5-R6. Матрица «роль × экран × действие» в `docs/roles.md` генерируется из `ActionCatalog`, вручную не пишется. | [J05RolesTests, строка 45](../backend/tests/AlfaVovremya.Integration.Tests/J05RolesTests.cs#L45) | [Карточка J5](jury/J05.md) | Есть автоматические проверки |

## J6

[Карточка и результаты](jury/J06.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J6-R1. `architecture.md`: удалить разделы 2.1–2.3 (Java, Spring, 21 несуществующее имя), написать по коду. «Целевое» — только в `c4.md`. | Требуется привязка проверки | [Карточка J6](jury/J06.md) | Нужна сверка |
| J6-R2. Исправить: число тестов в `backend/README.md` (303), регистрация ИНН, версии, статусы, роли, порты, схема контейнеров, версия Postman. | Требуется привязка проверки | [Карточка J6](jury/J06.md) | Нужна сверка |
| J6-R3. Числа вставляет скрипт `docs_facts.py`: тесты, методы API, таблицы, контейнеры, статусы. Руками не пишем. | [docs_facts, строка 114](../scripts/docs_facts.py#L114) | [Карточка J6](jury/J06.md) | Есть автоматические проверки |
| J6-R4. CI `docs-check`: имена классов и файлов в документах существуют; ссылки живы; OpenAPI = живому; Postman = OpenAPI; команды README выполняются; диаграмма статусов = `StatusTransitions`; таблицы ER = модели EF. | [OpenApiContractTests, строка 12](../backend/tests/AlfaVovremya.Integration.Tests/OpenApiContractTests.cs#L12) · [docs_check, строка 402](../scripts/docs_check.py#L402) · [readme_run, строка 20](../scripts/readme_run.py#L20) · [test_contract, строка 23](../tests/e2e/test_contract.py#L23) · [test_contract, строка 30](../tests/e2e/test_contract.py#L30) | [Карточка J6](jury/J06.md) | Есть автоматические проверки |
| J6-R5. Второе толкование: добавить выгрузку OpenAPI **3.0** рядом с 3.1.1 — для инструментов, которые 3.1 не читают. | [OpenApiContractTests, строка 12](../backend/tests/AlfaVovremya.Integration.Tests/OpenApiContractTests.cs#L12) · [OpenApiContractTests, строка 29](../backend/tests/AlfaVovremya.Integration.Tests/OpenApiContractTests.cs#L29) | [Карточка J6](jury/J06.md) | Есть автоматические проверки |
| J6-R6. `docs/v3-errata.md`: каждое расхождение v3.0 → как было на самом деле → где исправлено. Тег `v3.0` не переписываем. | Требуется привязка проверки | [Карточка J6](jury/J06.md) | Нужна сверка |

## J7

[Карточка и результаты](jury/J07.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J7-R1. Один образ, роль задаёт `Host:Surfaces`: `client`, `agent`, `bank`, `worker`, `jobs`. Процесс подключает только свои маршруты; чужие — 404. | [J07HostSurfacesTests, строка 33](../backend/tests/AlfaVovremya.Integration.Tests/J07HostSurfacesTests.cs#L33) | [Карточка J7](jury/J07.md) | Есть автоматические проверки |
| J7-R2. Compose: `api-client`, `api-agent`, `api-bank`, `worker`, `jobs`, одноразовый `migrator`. Миграции и демо-данные — **только** в `migrator`; остальные ждут его завершения. | Требуется привязка проверки | [Карточка J7](jury/J07.md) | Нужна сверка |
| J7-R3. Общее состояние вне процесса: ключи Data Protection уже в БД, задать `ApplicationName`. Проверить и описать то, что в памяти: лимиты запросов, `SoftCheckCache`, предохранители, кэш каталога. Лимиты входа — в БД, чтобы второй экземпляр их не удваивал. | [ApiSecurityTests, строка 294](../backend/tests/AlfaVovremya.Integration.Tests/ApiSecurityTests.cs#L294) | [Карточка J7](jury/J07.md) | Есть автоматические проверки |
| J7-R4. Падение одного процесса не останавливает остальные: упал `api-client` — банк и очередь работают. | [test_chaos, строка 33](../tests/e2e/test_chaos.py#L33) | [Карточка J7](jury/J07.md) | Есть автоматические проверки |
| J7-R5. Модули F4, архитектурные тесты в CI: направление слоёв, запрет чужих репозиториев, отсутствие циклов, гейты без `Scoring`. | Требуется привязка проверки | [Карточка J7](jury/J07.md) | Нужна сверка |
| J7-R6. `docs/extending.md` — пошагово и с числом файлов: новый продукт, стоп-фактор, гейт, источник данных, уведомление, роль, канал. Для гейта и стоп-фактора — коммит-пример. | Требуется привязка проверки | [Карточка J7](jury/J07.md) | Нужна сверка |
| J7-R7. Масштабирование: `docker compose up --scale worker=2 --scale api-client=2`; gateway распределяет запросы. | [ApiSecurityTests, строка 262](../backend/tests/AlfaVovremya.Integration.Tests/ApiSecurityTests.cs#L262) | [Карточка J7](jury/J07.md) | Есть автоматические проверки |
| J7-R8. Замеры `load_test.py` (200 и 1 000 заявок, медиана трёх прогонов): 1+1, 1+2, 2+2. p50/p95, пропускная способность, CPU, память, дубли, потери. Где упёрлись и почему. **Числа публикуем любыми.** | Требуется привязка проверки | [Карточка J7](jury/J07.md) | Нужна сверка |
| J7-R9. Пул соединений: сумма пулов процессов меньше `max_connections`, проверено под нагрузкой. | Требуется привязка проверки | [Карточка J7](jury/J07.md) | Нужна сверка |

## J8

[Карточка и результаты](jury/J08.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J8-R1. Вход `POST /api/v1/agent/login`: учётки из `Agents__Users__N__{Login,Password,Id,Name,Organization}`, по умолчанию `sokolova` и `demin`, пароль `alfa-demo`. Пароль сравнивается за постоянное время, лимит попыток `login`, токен 8 ч с ролью `agent` и `NameIdentifier = agent.Id`. Образец — `BackofficeAuth`. | Требуется привязка проверки | [Карточка J8](jury/J08.md) | Нужна сверка |
| J8-R2. `ConfigAgentDirectory` вместо `StubAgentDirectory`. Заблокированный агент (`Active=false`) получает 401 со следующего запроса. | [AgentChannelApiTests, строка 252](../backend/tests/AlfaVovremya.Integration.Tests/AgentChannelApiTests.cs#L252) | [Карточка J8](jury/J08.md) | Есть автоматические проверки |
| J8-R3. Все 17 маршрутов `AgentEndpoints` вызывают сервисы, перечисленные в комментарии файла; `ExcludeFromDescription` снимается, `openapi.json` и Postman перегенерируются. `PUT` добавляется в CORS. | Требуется привязка проверки | [Карточка J8](jury/J08.md) | Нужна сверка |
| J8-R4. Право на клиента — `AgentMandateService.EnsureAsync` на **каждый** запрос. Нет доступа, отозван, истёк, чужая заявка — одинаковый 404. | [AgentChannelTests, строка 72](../backend/tests/AlfaVovremya.Application.Tests/AgentChannelTests.cs#L72) · [AgentChannelTests, строка 115](../backend/tests/AlfaVovremya.Application.Tests/AgentChannelTests.cs#L115) · [AgentChannelTests, строка 130](../backend/tests/AlfaVovremya.Application.Tests/AgentChannelTests.cs#L130) · [AgentChannelApiTests, строка 252](../backend/tests/AlfaVovremya.Integration.Tests/AgentChannelApiTests.cs#L252) · [test_agent, строка 180](../tests/e2e/test_agent.py#L180) | [Карточка J8](jury/J08.md) | Есть автоматические проверки |
| J8-R5. `GET /agent/tasks`: сортировка по срочности, у задачи — клиент, заявка, что сделать, чей ход, сколько ждёт. | Требуется привязка проверки | [Карточка J8](jury/J08.md) | Нужна сверка |
| J8-R6. Клиенту: экран «Агенты» (запросы, действующие доступы, что видит агент, отозвать) и «Заявки на подтверждение» (условия, редакция, что изменилось с прошлой редакции, согласия, подтвердить / вернуть / отклонить). Указано, что агент получает вознаграждение от банка. | [test_agent, строка 58](../tests/e2e/test_agent.py#L58) · [test_agent, строка 180](../tests/e2e/test_agent.py#L180) | [Карточка J8](jury/J08.md) | Есть автоматические проверки |
| J8-R7. Банку: в очереди и карточке — канал, агент, организация; в истории — роль автора. | Требуется привязка проверки | [Карточка J8](jury/J08.md) | Нужна сверка |
| J8-R8. Пустые состояния, загрузка, сеть недоступна, 401, 409, 422, 429 — на каждом экране. На 409 — «условия изменились» и показ новой версии. | Требуется привязка проверки | [Карточка J8](jury/J08.md) | Нужна сверка |
| J8-R9. Фронт не зависит от модели: кабинет открывается и заявки подаются, пока модель качается, отвечает 30 с, упала или не хватило памяти. | Требуется привязка проверки | [Карточка J8](jury/J08.md) | Нужна сверка |
| J8-R10. Ответ ассистента — потоком или через опрос: интерфейс не блокируется, есть «Остановить», таймаут даёт ответ по правилам с пометкой. | Требуется привязка проверки | [Карточка J8](jury/J08.md) | Нужна сверка |
| J8-R11. Не больше `Ai:MaxConcurrent` запросов к модели, лишние сразу отвечают по правилам. Модель — отдельный контейнер с лимитом CPU и памяти. | Требуется привязка проверки | [Карточка J8](jury/J08.md) | Нужна сверка |

## J9

[Карточка и результаты](jury/J09.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J9-R1. `docs/c4.md`: C1 контекст; C2 «как есть» и «без ограничений» рядом; C3 конвейер, агентский канал, кредиты и предложения, документы; развёртывание сервера и контура банка; последовательности: заявка агента, транш, просрочка, предложение. | Требуется привязка проверки | [Карточка J9](jury/J09.md) | Нужна сверка |
| J9-R2. «Без ограничений» отвечает: что, если нет срока хакатона, одного сервера, синтетики и запрета внешних систем: OIDC и МЧД, API-шлюз банка, Kafka, выделенные сервисы, ЭП, АБС, реальные БКИ, СМЭВ, хранилище признаков, K8s в двух ЦОД, HSM, антифрод, DWH. С потоками, границами доверия и владельцами. | Требуется привязка проверки | [Карточка J9](jury/J09.md) | Нужна сверка |
| J9-R3. Таблица **«почему, где, когда»** для каждого отличия: что сейчас → что целевое → почему так сейчас → где на схеме → **измеримый признак перехода** → стоимость и риск → шаг миграции. | Требуется привязка проверки | [Карточка J9](jury/J09.md) | Нужна сверка |
| J9-R4. ADR в `docs/adr`: 0001 стек; 0002 модульный монолит процессами; 0003 outbox вместо Kafka; 0004 кредит отдельно от заявки; 0005 хранилище; 0006 gateway; 0007 доступ агента по записи в БД; 0008 автономия ИИ; 0009 четыре фронта; 0010 наблюдаемость. Контекст, варианты, решение, последствия, когда пересмотреть. | Требуется привязка проверки | [Карточка J9](jury/J09.md) | Нужна сверка |
| J9-R5. Схемы — текстом (Mermaid), собираются в CI; контейнеры на C2 сверяются с `docker-compose.yml` тестом. | [ci, строка 101](../.github/workflows/ci.yml#L101) · [docs_check, строка 329](../scripts/docs_check.py#L329) | [Карточка J9](jury/J09.md) | Есть автоматические проверки |
| J9-R6. Каждая стрелка подписана: что, протокол, синхронно или нет, что при сбое. | Требуется привязка проверки | [Карточка J9](jury/J09.md) | Нужна сверка |

## J10

[Карточка и результаты](jury/J10.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J10-R1. S3-совместимое хранилище в compose, открытая лицензия, образ с фиксированной версией. Предварительно SeaweedFS (Apache-2.0); **до начала проверить** лицензию, поддержку и архитектуру образа, выбор — ADR-0005. Клиент — `AWSSDK.S3`. | Требуется привязка проверки | [Карточка J10](jury/J10.md) | Нужна сверка |
| J10-R2. `S3DocumentStore : IDocumentStore`. Порт меняется: `Task AddAsync(...)`, `Task<Stream?> OpenAsync(...)`. Файл не держим в памяти целиком. Переключатель `Documents:Store`. | [J10DocumentStoreTests, строка 90](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L90) | [Карточка J10](jury/J10.md) | Есть автоматические проверки |
| J10-R3. Ключ `documents/{applicationId}/{documentId}`, без имени файла и ИНН. В БД: ключ, SHA-256, размер, тип. Дедупликации между клиентами нет: по ней можно узнать о чужом файле. | [J10DocumentStoreTests, строка 90](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L90) | [Карточка J10](jury/J10.md) | Есть автоматические проверки |
| J10-R4. Порядок: проверка → загрузка → запись в БД → видно. Сбой загрузки — 503, заявка не изменилась. Сбой записи — файл-сирота, его убирает `DocumentSweep` через 24 ч. | [J10DocumentStoreTests, строка 107](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L107) · [J10DocumentStoreTests, строка 119](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L119) | [Карточка J10](jury/J10.md) | Есть автоматические проверки |
| J10-R5. Скачивание — только через API с проверкой роли; SHA-256 сверяется; прямых и подписанных ссылок наружу нет. Бакет закрыт, шифрование на хранилище, отдельная учётка с минимальными правами. | [J10DocumentStoreTests, строка 136](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L136) | [Карточка J10](jury/J10.md) | Есть автоматические проверки |
| J10-R6. Перенос `bytea` → S3: пачками, повторяемый, со сверкой хеша; удаление из БД — отдельной командой после проверки. Откат — переключателем. | [J10DocumentStoreTests, строка 147](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L147) | [Карточка J10](jury/J10.md) | Есть автоматические проверки |
| J10-R7. Health: хранилище недоступно — `Degraded`, заявки без файлов работают. | [test_chaos, строка 49](../tests/e2e/test_chaos.py#L49) | [Карточка J10](jury/J10.md) | Есть автоматические проверки |
| J10-R8. Рост данных: `docs/data-lifecycle.md` и `DataRetentionJob`: срок и действие для документов, снимков, журнала, outbox, событий ленты, уведомлений, `ai_actions`. Снимки закрытых заявок старше срока — в архив S3 с хешем. Сначала режим «показать, что удалит». | [J10DocumentStoreTests, строка 188](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L188) · [J10DocumentStoreTests, строка 222](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L222) · [J10DocumentStoreTests, строка 259](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L259) · [J10DocumentStoreTests, строка 274](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L274) · [RepositoryTests, строка 27](../backend/tests/AlfaVovremya.Integration.Tests/RepositoryTests.cs#L27) | [Карточка J10](jury/J10.md) | Есть автоматические проверки |
| J10-R9. Метрики размера таблиц и бакета; бэкап БД и бакета, восстановление проверено и измерено. | [J10DocumentStoreTests, строка 243](../backend/tests/AlfaVovremya.Integration.Tests/J10DocumentStoreTests.cs#L243) | [Карточка J10](jury/J10.md) | Есть автоматические проверки |

## J11

[Карточка и результаты](jury/J11.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J11-R1. Разрешённый список путей, по умолчанию 404. Матрица «вход × путь» — тест. | [test_gateways, строка 26](../tests/e2e/test_gateways.py#L26) | [Карточка J11](jury/J11.md) | Есть автоматические проверки |
| J11-R2. Три сети: `public`, `bank`, `data`. Gateway не видит PostgreSQL и хранилище; mock-external доступен только через `gateway-integration`. | [ci, строка 163](../.github/workflows/ci.yml#L163) | [Карточка J11](jury/J11.md) | Есть автоматические проверки |
| J11-R3. Разные лимиты, размер тела, CSP, таймауты, журналы; `X-Request-Id` сквозной через все входы; внешние `X-Request-Id` и `X-Forwarded-For` перезаписываются. | Требуется привязка проверки | [Карточка J11](jury/J11.md) | Нужна сверка |
| J11-R4. `gateway-bank`: список разрешённых адресов; на сервере по умолчанию закрыт снаружи, для защиты открываем адресам команды и жюри. | Требуется привязка проверки | [Карточка J11](jury/J11.md) | Нужна сверка |
| J11-R5. `gateway-integration`: единый исходящий путь, список разрешённых узлов, журнал вызовов без персональных данных, метрики по источнику. | Требуется привязка проверки | [Карточка J11](jury/J11.md) | Нужна сверка |
| J11-R6. Демо-методы (сброс, сбои, имитация времени) — только через `gateway-bank` с ролью сотрудника и включёнными флагами. Из кабинета клиента эти кнопки уходят; демо-выписка клиента переносится в `GET /companies/{inn}/demo-statement` под его токеном. | Требуется привязка проверки | [Карточка J11](jury/J11.md) | Нужна сверка |
| J11-R7. TLS на сервере для обоих входов, HSTS, перенаправление с HTTP. | Требуется привязка проверки | [Карточка J11](jury/J11.md) | Нужна сверка |

## J12

[Карточка и результаты](jury/J12.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J12-R1. Профиль `obs`: сборщик OpenTelemetry, Prometheus, Tempo, Loki, Grafana. Стенд работает и без профиля. Grafana — только через банковский вход, с паролем. | Требуется привязка проверки | [Карточка J12](jury/J12.md) | Нужна сверка |
| J12-R2. Трассировка: gateway → API → БД → outbox → worker → внешний источник **одной трассой**: контекст сохраняется в сообщении очереди. В логах — `traceId`. | [J12ObservabilityTests, строка 28](../backend/tests/AlfaVovremya.Integration.Tests/J12ObservabilityTests.cs#L28) | [Карточка J12](jury/J12.md) | Есть автоматические проверки |
| J12-R3. Логи — JSON, без ПДн: ИНН маскируется, тела запросов, токены и файлы не пишутся. Тест на маскирование. | [J12ObservabilityTests, строка 25](../backend/tests/AlfaVovremya.Integration.Tests/J12ObservabilityTests.cs#L25) | [Карточка J12](jury/J12.md) | Есть автоматические проверки |
| J12-R4. Метки ограничены: без ИНН, ID заявки и имён. | [J12ObservabilityTests, строка 52](../backend/tests/AlfaVovremya.Integration.Tests/J12ObservabilityTests.cs#L52) | [Карточка J12](jury/J12.md) | Есть автоматические проверки |
| J12-R5. Пять дашбордов в репозитории, подключаются сами. | Требуется привязка проверки | [Карточка J12](jury/J12.md) | Нужна сверка |
| J12-R6. Алерты правилами, каждый с порогом, смыслом и инструкцией: очередь старше 60 с, dead letter > 0, ошибки > 2%, предохранитель разомкнут > 1 мин, расхождение остатков, хранилище недоступно. | Требуется привязка проверки | [Карточка J12](jury/J12.md) | Нужна сверка |
| J12-R7. SLO **[допущение]**: доступность 99,5%, решение без человека p95 ≤ 10 с, API p95 ≤ 300 мс; измеренные значения рядом. | Требуется привязка проверки | [Карточка J12](jury/J12.md) | Нужна сверка |
| J12-R8. `docs/observability.md`: каждая метрика — определение, формула, источник, норма, порог, что делать, где на дашборде. CI сверяет список с `/metrics`. | [J12ObservabilityTests, строка 52](../backend/tests/AlfaVovremya.Integration.Tests/J12ObservabilityTests.cs#L52) | [Карточка J12](jury/J12.md) | Есть автоматические проверки |

## J13

[Карточка и результаты](jury/J13.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J13-R1. Всё в `main` до тега; ветки слиты, ссылки проверяет CI. | [docs_check, строка 177](../scripts/docs_check.py#L177) | [Карточка J13](jury/J13.md) | Есть автоматические проверки |
| J13-R2. `docs/testing.md` обычным текстом: цели и риски → уровни и **почему** именно такие → что проверяем на каждом → данные и изоляция → окружение → как запустить → тест-кейсы (ID, предусловие, шаги, ожидание) по ролям и рискам → **чего не проверяем и почему** → результаты с датой, коммитом и окружением → найденные дефекты. | Требуется привязка проверки | [Карточка J13](jury/J13.md) | Нужна сверка |
| J13-R3. README проверяет человек, который не писал код: засекает время, записывает затруднения. | Требуется привязка проверки | [Карточка J13](jury/J13.md) | Важно сделать позже — независимый запуск отложен командой |
| J13-R4. Презентация пересобрана; исходник лежит рядом с PDF. | Требуется привязка проверки | [Карточка J13](jury/J13.md) | Нужна сверка |

## J14

[Карточка и результаты](jury/J14.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J14-R1. `tests/e2e`, pytest + Playwright, версии зафиксированы. `e2e_smoke.py` удаляется после переноса **всех** 11 сценариев; таблица «старый шаг → новый тест». | [test_agent, строка 75](../tests/e2e/test_agent.py#L75) · [test_agent, строка 180](../tests/e2e/test_agent.py#L180) | [Карточка J14](jury/J14.md) | Есть автоматические проверки |
| J14-R2. Каждый тест создаёт **свою** компанию: уникальный корректный ИНН, профиль из образца персоны (перенести из `load_test.py seed`; mock-external принимает профиль теста через `/admin/companies`, только в тестовом режиме), свой агент и вход. | Требуется привязка проверки | [Карточка J14](jury/J14.md) | Нужна сверка |
| J14-R3. Запрещены: `/demo/reset`, общие изменяемые переменные, порядок, `sleep` вместо ожидания условия. Сбои источников — по ИНН, а не на весь стенд: иначе параллельные тесты мешают друг другу. | [test_client, строка 84](../tests/e2e/test_client.py#L84) | [Карточка J14](jury/J14.md) | Есть автоматические проверки |
| J14-R4. Подготовка через API, проверка одного поведения. Имя: `test_<роль>_<действие>_<условие>_<результат>`. | Требуется привязка проверки | [Карточка J14](jury/J14.md) | Нужна сверка |
| J14-R5. Уровни: `smoke` (≤ 1 мин), `api`, `browser`, `journey` (полные пути), `chaos` (падения контейнеров; отдельно и последовательно). | Требуется привязка проверки | [Карточка J14](jury/J14.md) | Нужна сверка |
| J14-R6. Полные пути: агент → выдача; прямой клиент; транши; просрочка и новый график; предложение банка. | [test_agent, строка 77](../tests/e2e/test_agent.py#L77) · [test_agent, строка 180](../tests/e2e/test_agent.py#L180) | [Карточка J14](jury/J14.md) | Есть автоматические проверки |
| J14-R7. Падение сохраняет: запросы, трассу браузера, скриншот, `traceId`. | Требуется привязка проверки | [Карточка J14](jury/J14.md) | Нужна сверка |
| J14-R8. CI: поднять compose → `smoke`, `api`, `browser` при каждом PR; всё — ночью и перед тегом. Случайный порядок, 4 потока. | Требуется привязка проверки | [Карточка J14](jury/J14.md) | Нужна сверка |

## J15

[Карточка и результаты](jury/J15.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J15-R1. Матрица `docs/traceability.md`: требование ТЗ и каждый `J-R` → тест → документ → статус. Собирается скриптом по меткам в тестах; в CI пустая клетка — ошибка. | Требуется привязка проверки | [Карточка J15](jury/J15.md) | Нужна сверка |
| J15-R2. Покрытие бэкенда измеряется (сейчас нет) и публикуется; порог — `Domain` ≥ 90%, `Application` ≥ 80%, изменённый код ≥ 80%. Сначала записать текущее как «до». | [check_coverage, строка 52](../scripts/check_coverage.py#L52) | [Карточка J15](jury/J15.md) | Есть автоматические проверки |
| J15-R3. Фронт: Vitest + Testing Library (сейчас 0 тестов): расчёты и форматирование, статусы, `Gated`, формы, ошибки, черновики. Порог `shared` ≥ 80%. | [access.test, строка 8](../frontend/tests/access.test.tsx#L8) · [access.test, строка 18](../frontend/tests/access.test.tsx#L18) · [client-session.test, строка 59](../frontend/tests/client-session.test.ts#L59) · [client-session.test, строка 67](../frontend/tests/client-session.test.ts#L67) · [client-session.test, строка 74](../frontend/tests/client-session.test.ts#L74) · [client-session.test, строка 85](../frontend/tests/client-session.test.ts#L85) · [formatting.test, строка 5](../frontend/tests/formatting.test.ts#L5) · [formatting.test, строка 17](../frontend/tests/formatting.test.ts#L17) · [simulation-state.test, строка 43](../frontend/tests/simulation-state.test.ts#L43) | [Карточка J15](jury/J15.md) | Есть автоматические проверки |
| J15-R4. Мутационное тестирование `Lending`, `Scoring`, прав — Stryker.NET; результат в отчёт. | Требуется привязка проверки | [Карточка J15](jury/J15.md) | Нужна сверка |
| J15-R5. Нефункциональные: нагрузка (J7), сбои (`chaos`), безопасность (матрица прав, Trivy, gitleaks, ZAP baseline), доступность (axe), миграции с базы отбора, восстановление. | [MigrationTests, строка 48](../backend/tests/AlfaVovremya.Integration.Tests/MigrationTests.cs#L48) · [agent_browser, строка 29](../scripts/agent_browser.mjs#L29) · [test_chaos, строка 49](../tests/e2e/test_chaos.py#L49) · [test_security, строка 71](../tests/e2e/test_security.py#L71) | [Карточка J15](jury/J15.md) | Есть автоматические проверки |
| J15-R6. Качество ИИ: 40 вопросов, доля верных фактов, срабатывания защиты, время — с моделью и без. | [agent_ai_eval, строка 279](../scripts/agent_ai_eval.py#L279) | [Карточка J15](jury/J15.md) | Есть автоматические проверки |
| J15-R7. Полнота документов — чек-лист J13 с владельцем и датой сверки с кодом. | Требуется привязка проверки | [Карточка J15](jury/J15.md) | Нужна сверка |

## J16

[Карточка и результаты](jury/J16.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J16-R1. Все расчёты платежа — на сервере. `annuityPayment` во фронте удаляется, `Apply` берёт расчёт из API. | [J16CalculatorTests, строка 217](../backend/tests/AlfaVovremya.Application.Tests/J16CalculatorTests.cs#L217) | [Карточка J16](jury/J16.md) | Есть автоматические проверки |
| J16-R2. Полный проход: 5 компаний × 4 продукта × (минимум, типовая, максимум, выше лимита) × залог × поручительство. Автоматически через API: инварианты «калькулятор = заявка = оферта», «сумма ≤ лимит», «платёж > 0», «причина у каждого отказа». Плюс ручной проход интерфейса. | [J16CalculatorTests, строка 85](../backend/tests/AlfaVovremya.Application.Tests/J16CalculatorTests.cs#L85) · [simulation-state.test, строка 32](../frontend/tests/simulation-state.test.ts#L32) · [simulation-state.test, строка 55](../frontend/tests/simulation-state.test.ts#L55) · [test_browser, строка 117](../tests/e2e/test_browser.py#L117) | [Карточка J16](jury/J16.md) | Есть автоматические проверки |
| J16-R3. Ввод: пусто, буквы, отрицательное, дробное, вставка с пробелами, очень большое, быстрая смена параметров (устаревший ответ не показывается). | [calculator.test, строка 78](../frontend/tests/calculator.test.ts#L78) | [Карточка J16](jury/J16.md) | Есть автоматические проверки |
| J16-R4. Овердрафт: второй при действующем, после закрытия, при структурном оттоке, без оборотов, с открытой заявкой. | [FeedTests, строка 212](../backend/tests/AlfaVovremya.Application.Tests/FeedTests.cs#L212) · [J03LinksTests, строка 78](../backend/tests/AlfaVovremya.Application.Tests/J03LinksTests.cs#L78) · [test_client, строка 39](../tests/e2e/test_client.py#L39) | [Карточка J16](jury/J16.md) | Есть автоматические проверки |
| J16-R5. Новый ИНН: либо работает регистрация синтетической компании (mock генерирует профиль по ИНН), либо текст README и экрана одинаков. **Делаем регистрацию.** | [client-session.test, строка 25](../frontend/tests/client-session.test.ts#L25) · [client-session.test, строка 48](../frontend/tests/client-session.test.ts#L48) · [simulation-state.test, строка 22](../frontend/tests/simulation-state.test.ts#L22) · [test_browser, строка 33](../tests/e2e/test_browser.py#L33) | [Карточка J16](jury/J16.md) | Есть автоматические проверки |
| J16-R6. Журнал найденного — в `docs/testing.md`: шаги, ожидалось, получилось, тест, коммит. | Требуется привязка проверки | [Карточка J16](jury/J16.md) | Нужна сверка |

## J17

[Карточка и результаты](jury/J17.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J17-R1. Таблица `draft_checks`: `Id, ApplicationId, Revision, Gate, Status, Message, Action, StartedAt, FinishedAt, Attempt`. Уникально `(ApplicationId, Revision, Gate)`. | [MigrationTests, строка 89](../backend/tests/AlfaVovremya.Integration.Tests/MigrationTests.cs#L89) | [Карточка J17](jury/J17.md) | Есть автоматические проверки |
| J17-R2. Статусы: `Queued → Running → Passed \| Warning \| Blocked \| Failed`. Правка черновика увеличивает редакцию: старые результаты → `Superseded`, новая проверка ставится в очередь в той же транзакции. | [J17DraftCheckTests, строка 88](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L88) | [Карточка J17](jury/J17.md) | Есть автоматические проверки |
| J17-R3. Гейты — классы `IDraftGate { Code; Severity; Task<GateResult> CheckAsync(DraftContext, ct) }`. Новый гейт = класс + строка регистрации. Выполняются параллельно, каждый в **своём scope** (DbContext не потокобезопасен), таймаут 5 с на гейт. | [J17DraftCheckTests, строка 134](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L134) | [Карточка J17](jury/J17.md) | Есть автоматические проверки |
| J17-R4. **Запрещено в гейтах:** БКИ, PD, балл, стоп-факторы, DSCR, прогноз одобрения. Согласий ещё нет, решение принимает банк. Архитектурный тест: модуль гейтов не ссылается на `Scoring`. | [J07ArchitectureTests, строка 74](../backend/tests/AlfaVovremya.Application.Tests/J07ArchitectureTests.cs#L74) | [Карточка J17](jury/J17.md) | Есть автоматические проверки |
| J17-R5. Отправка клиенту: сервер ждёт завершения проверок текущей редакции. Не завершены — 409 «проверки идут» и `retryAfter`; есть `Blocked` — 422 со списком; `Warning` — нужен `acknowledgeWarnings=true`, подтверждение пишется в журнал. | [J17DraftCheckTests, строка 122](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L122) | [Карточка J17](jury/J17.md) | Есть автоматические проверки |
| J17-R6. Источник недоступен — `Failed` с повтором; после исчерпания повторов агент может отправить с подтверждением: сбой внешней системы не останавливает продажу. | [J17DraftCheckTests, строка 99](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L99) | [Карточка J17](jury/J17.md) | Есть автоматические проверки |
| J17-R7. API `GET …/applications/{id}/checks`, `POST …/checks/retry`. Интерфейс: панель проверок с живым обновлением, действие у каждой проблемы («Загрузить», «Продлить доступ»). | [test_agent, строка 133](../tests/e2e/test_agent.py#L133) · [test_agent, строка 165](../tests/e2e/test_agent.py#L165) | [Карточка J17](jury/J17.md) | Есть автоматические проверки |
| J17-R8. Клиент видит итог «Проверено: комплектность, условия, дубли» без внутренних сообщений. Повторяемые проверки — автоматически по событиям: загружен документ, продлён доступ. | [DraftCheckWorkflowTests, строка 60](../backend/tests/AlfaVovremya.Integration.Tests/DraftCheckWorkflowTests.cs#L60) · [test_agent, строка 116](../tests/e2e/test_agent.py#L116) · [test_agent, строка 133](../tests/e2e/test_agent.py#L133) | [Карточка J17](jury/J17.md) | Есть автоматические проверки |
| J17-R9. **ИИ.** Независимые инструменты ассистента (`CreditAssistant.AskAsync`, сейчас `foreach … await`) выполняются параллельно, каждый в своём scope. | [J17AnswerGateTests, строка 265](../backend/tests/AlfaVovremya.Application.Tests/J17AnswerGateTests.cs#L265) · [J17AnswerGateTests, строка 293](../backend/tests/AlfaVovremya.Application.Tests/J17AnswerGateTests.cs#L293) | [Карточка J17](jury/J17.md) | Есть автоматические проверки |
| J17-R10. **ИИ.** Ответ `AgentLoopAsync` проходит `FactGuard` по результатам инструментов этого ответа (сейчас не проходит). Есть число, которого нет в данных, — ответ по правилам. Гейты ответа: числа, обещание одобрения, чужие данные, запрещённые действия. Срабатывания считаются в метриках. | [J17AnswerGateTests, строка 116](../backend/tests/AlfaVovremya.Application.Tests/J17AnswerGateTests.cs#L116) · [J17AnswerGateTests, строка 159](../backend/tests/AlfaVovremya.Application.Tests/J17AnswerGateTests.cs#L159) · [J17AnswerGateTests, строка 194](../backend/tests/AlfaVovremya.Application.Tests/J17AnswerGateTests.cs#L194) | [Карточка J17](jury/J17.md) | Есть автоматические проверки |

## J18

[Карточка и результаты](jury/J18.md)

| Требование | Проверки | Документ | Статус проверки |
|---|---|---|---|
| J18-R1. `AutonomyPolicy`: `(роль, инструмент) → максимальный уровень`. Неизвестный инструмент — 0. Проверка на сервере до выполнения. | [J18AutonomyTests, строка 22](../backend/tests/AlfaVovremya.Domain.Tests/J18AutonomyTests.cs#L22) · [J18AutonomyTests, строка 26](../backend/tests/AlfaVovremya.Domain.Tests/J18AutonomyTests.cs#L26) | [Карточка J18](jury/J18.md) | Есть автоматические проверки |
| J18-R2. **Никогда, ни на одном уровне:** согласия, подтверждение заявки, принятие оферты, подпись, решение, выдача, запрос доступа к клиенту. Этих инструментов в каталоге нет — тест перечисляет каталог. | [J18AutonomyTests, строка 11](../backend/tests/AlfaVovremya.Domain.Tests/J18AutonomyTests.cs#L11) | [Карточка J18](jury/J18.md) | Есть автоматические проверки |
| J18-R3. Уровень 2: агент пишет «нужно 2 млн на склад» → `NeedParser` + `ProductRecommender` → предложение: продукт, сумма, срок, источники каждого числа. Уровень 3: «Создать черновик» → `AgentDraftService` с правами **агента**, а не системы. | [J17DraftCheckTests, строка 171](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L171) · [J17DraftCheckTests, строка 191](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L191) | [Карточка J18](jury/J18.md) | Есть автоматические проверки |
| J18-R4. Таблица `ai_actions`: запрос, предложенное действие, уровень, входные данные, кто подтвердил, результат, версия модели. Откат — удаление созданного черновика до отправки. | [J17DraftCheckTests, строка 171](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L171) · [J18AgentAutonomyTests, строка 66](../backend/tests/AlfaVovremya.Integration.Tests/J18AgentAutonomyTests.cs#L66) · [MigrationTests, строка 89](../backend/tests/AlfaVovremya.Integration.Tests/MigrationTests.cs#L89) | [Карточка J18](jury/J18.md) | Есть автоматические проверки |
| J18-R5. Выключатель `Ai:MaxAutonomy` без пересборки: 0 — только ответы. Лимит действий на агента в час. | [J17DraftCheckTests, строка 206](../backend/tests/AlfaVovremya.Integration.Tests/J17DraftCheckTests.cs#L206) | [Карточка J18](jury/J18.md) | Есть автоматические проверки |
| J18-R6. Условия перехода на уровень 4 — измеримые **[допущение]**: ≥ 500 действий уровня 3, ≥ 98% подтверждено без правки, 0 нарушений прав, откат проверен. | Требуется привязка проверки | [Карточка J18](jury/J18.md) | Нужна сверка |
