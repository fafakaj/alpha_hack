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
| AWSSDK.S3 | 4.1.2.1 | Apache-2.0 |
| OpenTelemetry.Exporter.OpenTelemetryProtocol, OpenTelemetry.Extensions.Hosting, OpenTelemetry.Instrumentation.AspNetCore, OpenTelemetry.Instrumentation.Http | 1.21.0 | Apache-2.0 |
| xunit.v3 (с Microsoft.Testing.Platform 2.4.0, MIT) | 4.0.1 | Apache-2.0 |
| xunit, xunit.runner.visualstudio (мутационные тесты) | 2.9.3, 4.0.1 | Apache-2.0 |
| Microsoft.NET.Test.Sdk (VSTest для мутационных тестов) | 18.12.0 | MIT |
| dotnet-stryker (мутационные тесты) | 5.1.0 | Apache-2.0 |
| Testcontainers, Testcontainers.PostgreSql (только тесты: PostgreSQL в контейнере) | 4.15.0 | MIT |
| Docker.DotNet.Enhanced, SSH.NET, BouncyCastle.Cryptography, SharpZipLib (зависимости Testcontainers) | 4.3.3, 2026.0.0, 2.7.0, 1.4.2 | MIT |
| dotnet-ef (инструмент) | 10.0.12 | MIT |

Точные транзитивные версии зафиксированы в `backend/**/packages.lock.json`.

## Фронтенд

| Компонент | Версия | Лицензия |
|---|---|---|
| @alfalab/core-components (дизайн-система Альфа-Банка) | 50.34.0 | MIT |
| @alfalab/icons-glyph | 2.293.0 | MIT |
| @alfalab/icons-logotype (знак «А» в шапке и во вступлении) | 2.37.0 | MIT |
| React / React DOM | 18.3.1 | MIT |
| React Router | 7.18.4 | MIT |
| Vite, @vitejs/plugin-react | 8.3.1 / 6.1.1 | MIT |
| TypeScript | 5.9.3 | Apache-2.0 |

Точные транзитивные версии зафиксированы в `frontend/package-lock.json`. Знак «А» взят из открытого пакета дизайн-системы Альфы (`@alfalab/icons-logotype`, MIT) — прототип сделан для кейса Альфа-Банка и не является его продуктом, это указано в подвале сайта и в презентации. Фирменный шрифт не используется.

## Обучение скоркарты (Python, `ml/`)

| Компонент | Версия | Лицензия |
|---|---|---|
| Python | 3.13 | PSF |
| NumPy | 2.3.5 | BSD-3-Clause |
| pandas | 3.0.2 | BSD-3-Clause |
| scikit-learn | 1.8.0 | BSD-3-Clause |
| SciPy, joblib, threadpoolctl | 1.17.1, 1.5.3, 3.6.0 | BSD-3-Clause |

Точные версии — `ml/requirements.txt`. В рантайме Python не нужен: обученная скоркарта вшита в сборку бэкенда как `scorecard.json`. Данные для обучения синтетические (`ml/generator.py`); ориентиры калибровки — открытая статистика ЦБ и отраслевые нормы ФНС 2025.

## Инфраструктура (Docker-образы)

| Образ | Тег | Лицензия |
|---|---|---|
| mcr.microsoft.com/dotnet/sdk, aspnet | 10.0.401, 10.0.12 | MIT |
| postgres | 17.11-alpine | PostgreSQL License |
| node | 24.21.0-alpine | MIT |
| nginxinc/nginx-unprivileged | 1.30.6-alpine | BSD-2-Clause (nginx) |
| ollama/ollama | 0.35.1 | MIT |
| chrislusf/seaweedfs | 4.55 (3.97 в проверках старой установки) | [Apache-2.0](https://github.com/seaweedfs/seaweedfs/blob/4.55/LICENSE) |
| otel/opentelemetry-collector-contrib | 0.133.0 | [Apache-2.0](https://github.com/open-telemetry/opentelemetry-collector-contrib/blob/v0.133.0/LICENSE) |
| prom/prometheus | v3.5.0 | [Apache-2.0](https://github.com/prometheus/prometheus/blob/v3.5.0/LICENSE) |
| grafana/tempo | 2.8.2 | [GNU AGPL v3](https://github.com/grafana/tempo/blob/v2.8.2/LICENSE) |
| grafana/loki | 3.5.3 | [GNU AGPL v3](https://github.com/grafana/loki/blob/v3.5.3/LICENSE) |
| grafana/alloy | v1.10.2 | [Apache-2.0](https://github.com/grafana/alloy/blob/v1.10.2/LICENSE) |
| grafana/grafana | 12.1.1 | [GNU AGPL v3](https://github.com/grafana/grafana/blob/v12.1.1/LICENSE) |

## Модели и датасеты

| Компонент | Версия | Лицензия | Где |
|---|---|---|---|
| Ollama (образ `ollama/ollama`) | 0.35.1 | MIT | профиль `ai` в docker compose |
| Qwen3-4B-Instruct-2507 (`qwen3:4b-instruct`) | 2507, Q4_K_M | Apache-2.0 | открытые веса, работает локально, данные не покидают стенд |
| U.S. SBA 7(a) loan data 1987–2014 (`SBAnational.csv`, 899 164 кредита; Li, Mickel, Taylor, 2018) | копия [huggingface.co/datasets/MaddRaf/SBAnational](https://huggingface.co/datasets/MaddRaf/SBAnational), SHA-256 `0359128a…2548` | данные федерального агентства США (public domain) | только офлайн-проверка методики: `ml/validate_sba.py` → `ml/sba_report.md`. В репозиторий и в стенд не входит |

- LLM только пересказывает проверенные данные, объясняет решения и разбирает текст запроса в поля по JSON-схеме; кредитные решения принимают скоркарта, политика и человек. Без профиля `ai` всё работает в режиме правил.
- Все данные о компаниях, людях, оборотах и кредитных историях **синтетические** (`seed/personas.json`). ИНН сгенерированы с корректной контрольной суммой и реальным компаниям не принадлежат.

## Смоделированные интеграции (сервис `mock-external`)

| Реальная система | Мок | Что имитируется |
|---|---|---|
| ЕГРЮЛ/ЕГРИП (ФНС) | `GET /egrul/{inn}` | регистрационные данные, статус, ОКВЭД |
| «Прозрачный бизнес» (ФНС), ЕФРСБ, сервис ФНС о блокировках, ФССП | `GET /pb/{inn}` | массовый адрес, налоговая задолженность, банкротство, приостановка операций по счетам, долг по исполнительным производствам |
| ГИР БО (ФНС) | `GET /girbo/{inn}` | выручка за 2 года |
| Бюро кредитных историй | `POST /bki/reports` | обязательства, просрочки, запросы |
| РКО банка (выписка) | `GET /rko/{inn}/profile` | остаток, поступления, регулярные платежи |
| Подписание (ПЭП/УКЭП) | в API, без внешнего вызова | подпись оферты |
| АБС (выдача) | worker конвейера | зачисление и график |
