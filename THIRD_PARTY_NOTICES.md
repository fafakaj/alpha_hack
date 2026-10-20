# Third-party notices

Прототип «Альфа Вовремя» для Альфа Хак 2026. Ниже перечислены сторонние компоненты, сервисы и смоделированные интеграции. Платных подписок, платных API и закрытых лицензий проверяемая версия не использует.

## Бэкенд (.NET)

| Компонент | Версия | Лицензия |
|---|---|---|
| .NET SDK / ASP.NET Core runtime | 10.0.401 / 10.0.12 | MIT |
| Microsoft.AspNetCore.OpenApi | 10.0.12 | MIT |
| Microsoft.EntityFrameworkCore.Design | 10.0.12 | MIT |
| Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore | 10.0.12 | MIT |
| Microsoft.Extensions.Http.Resilience (Polly) | 10.10.0 | MIT / BSD-3-Clause |
| Npgsql.EntityFrameworkCore.PostgreSQL | 10.0.3 | PostgreSQL License |
| Scalar.AspNetCore | 2.17.12 | MIT |
| xunit.v3 | 4.0.1 | Apache-2.0 |
| dotnet-ef (инструмент) | 10.0.12 | MIT |

Точные транзитивные версии зафиксированы в `backend/**/packages.lock.json`.

## Фронтенд

| Компонент | Версия | Лицензия |
|---|---|---|
| @alfalab/core-components (дизайн-система Альфа-Банка) | 50.34.0 | MIT |
| @alfalab/icons-glyph | 2.293.0 | MIT |
| React / React DOM | 18.3.1 | MIT |
| React Router | 7.18.4 | MIT |
| Vite, @vitejs/plugin-react | 8.3.1 / 6.1.1 | MIT |
| TypeScript | 5.9.3 | Apache-2.0 |

Точные транзитивные версии зафиксированы в `frontend/package-lock.json`. Фирменный шрифт и логотип Альфа-Банка не используются.

## Инфраструктура (Docker-образы)

| Образ | Тег | Лицензия |
|---|---|---|
| mcr.microsoft.com/dotnet/sdk, aspnet | 10.0.401, 10.0.12 | MIT |
| postgres | 17.11-alpine | PostgreSQL License |
| node | 24.21.0-alpine | MIT |
| nginx | 1.30.6-alpine | BSD-2-Clause |
| ollama/ollama | 0.35.1 | MIT |

## Модели и датасеты

| Компонент | Версия | Лицензия | Где |
|---|---|---|---|
| Ollama (образ `ollama/ollama`) | 0.35.1 | MIT | профиль `ai` в docker compose |
| Qwen3-4B-Instruct-2507 (`qwen3:4b-instruct`) | 2507, Q4_K_M | Apache-2.0 | открытые веса, работает локально, данные не покидают стенд |

- LLM только пересказывает проверенные данные и объясняет решения; кредитные решения принимают правила и человек. Без профиля `ai` всё работает в режиме правил.
- Все данные о компаниях, людях, оборотах и кредитных историях **синтетические** (`seed/personas.json`). ИНН сгенерированы с корректной контрольной суммой и реальным компаниям не принадлежат.

## Смоделированные интеграции (сервис `mock-external`)

| Реальная система | Мок | Что имитируется |
|---|---|---|
| ЕГРЮЛ/ЕГРИП (ФНС) | `GET /egrul/{inn}` | регистрационные данные, статус, ОКВЭД |
| «Прозрачный бизнес» (ФНС) | `GET /pb/{inn}` | массовый адрес, налоговая задолженность |
| ГИР БО (ФНС) | `GET /girbo/{inn}` | выручка за 2 года |
| Бюро кредитных историй | `POST /bki/reports` | обязательства, просрочки, запросы |
| РКО банка (выписка) | `GET /rko/{inn}/profile` | остаток, поступления, регулярные платежи |
| Подписание (ПЭП/УКЭП) | в API, без внешнего вызова | подпись оферты |
| АБС (выдача) | worker конвейера | зачисление и график |
