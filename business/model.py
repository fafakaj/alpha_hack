"""Бизнес-модель «Альфа Вовремя»: эффект для банка на горизонте 3 лет, три сценария.

Запуск:  python business/model.py            → таблицы в консоль (markdown)
         python business/model.py --csv out   → то же в CSV для слайдов

Все допущения — в ASSUMPTIONS. Источник указан у каждого: [факт] — открытые данные,
[кейс] — презентация кейса, [гипотеза] — наша оценка, проверяется в пилоте.
Деньги — в млн ₽, если не сказано иначе.
"""

from __future__ import annotations

import argparse
import csv
import sys
from dataclasses import dataclass, field, replace
from decimal import Decimal, ROUND_HALF_UP
from pathlib import Path

# ---------------------------------------------------------------------------
# Допущения (базовый сценарий)
# ---------------------------------------------------------------------------


@dataclass(frozen=True)
class Assumptions:
    # Рынок и база клиентов
    sme_clients: int = 1_600_000            # [факт] клиенты МСБ Альфы, 2023 (пресс-релиз банка)
    active_rko_share: float = 0.35          # [гипотеза] клиенты с регулярными оборотами, к кому применим радар
    rollout: tuple[float, ...] = (0.10, 0.50, 1.00)  # [гипотеза] охват: пилот → тираж → весь банк

    # Радар кассового разрыва → овердрафт
    gap_clients_per_year: float = 0.25      # [гипотеза] доля активных клиентов с ≥1 прогнозным разрывом за год
    radar_eligible: float = 0.60            # [гипотеза] доля, кому движок может одобрить овердрафт автоматически
    radar_takeup: float = 0.08              # [гипотеза] конверсия карточки радара в лимит = цель пилота (≥ 8%)
    overdraft_limit: float = 0.60           # млн ₽ [гипотеза] средний лимит; у кофейни в демо — 0,45
    overdraft_utilization: float = 0.35     # [гипотеза] средняя загрузка лимита
    overdraft_rate: float = 0.24            # [прототип] базовая ставка овердрафта в движке (класс A), рынок 20–25%
    overdraft_limit_fee: float = 0.01       # [гипотеза] комиссия за установление лимита, % от лимита в год
    overdraft_cor: float = 0.02             # [гипотеза] стоимость риска по овердрафту через цикл, % от лимита: к дефолту лимит выбран полностью (EAD = лимит)
    radar_cor_uplift: float = 1.4           # [гипотеза] отрицательный отбор: радар приходит к клиентам в кассовом стрессе — риск ×1,4 к среднему по овердрафтам
    radar_incrementality: float = 0.70      # [гипотеза] каннибализация 30%: столько лимитов клиенты взяли бы и без радара — меряется контрольной группой

    # Предложения банка: отдельная аудитория экспресса вне радара и органических заявок.
    offer_clients: int = 0                  # уникальных клиентов при полном охвате за год
    offer_application_lift: float = 0       # разница долей подавших заявку в показе и контроле, до замера — 0

    # Онлайн-заявки на небольшие кредиты (экспресс)
    online_applications: int = 200_000      # [гипотеза] начатых онлайн-заявок МСБ в год при полном охвате
    completion_asis: float = 0.55           # [гипотеза] доля начатых заявок, которые доходят до отправки
    completion_uplift: float = 0.05         # [гипотеза] +п.п. доходимости = цель пилота (55% → 60%)
    approval_rate: float = 0.45             # [гипотеза] одобрение (в т.ч. контроферты); рынок: отказ 48% (Mastercard)
    offer_acceptance: float = 0.80          # [гипотеза] доля одобренных, кто подписывает
    avg_loan: float = 1.59                  # млн ₽ [факт] средняя запрошенная сумма МСБ, I кв. 2026
    avg_term_years: float = 2.0             # [гипотеза] средний срок экспресс-кредита
    express_rate: float = 0.225             # [прототип] базовая ставка продукта в движке (класс A); классы B–D дороже — в модели консервативно не учтено
    express_cor: float = 0.035              # [гипотеза] стоимость риска по беззалоговым мелким кредитам через цикл, % от задолженности

    # Остальные продукты движка: в эффект не входят, нужны для безубыточной ставки
    growth_rate: float = 0.21               # [прототип] базовая ставка «Кредита на развитие»
    growth_cor: float = 0.025               # [гипотеза] клиенты от года, сумма до 30 млн, залог по желанию
    secured_rate: float = 0.20              # [прототип] базовая ставка «Инвестиционного под залог»
    secured_cor: float = 0.015              # [гипотеза] LGD под залог 35% против 45% без обеспечения

    # Стоимость фондирования, капитал и налог
    ftp_rate: float = 0.15                  # [факт+гипотеза] ключевая 14% + 1 п.п. ликвидность/MPP
    capital_ratio: float = 0.12             # [гипотеза] капитал под кредитный риск МСБ (норматив + буферы)
    cost_of_equity: float = 0.20            # [гипотеза] требуемая доходность капитала
    profit_tax: float = 0.25                # [факт] налог на прибыль с 2025 г.

    # Операционные затраты
    manual_review_cost: float = 0.006       # млн ₽ (6 тыс.) [гипотеза] 2–3 часа аналитика с накладными
    manual_share_asis: float = 0.40         # [гипотеза] доля заявок, уходящих на ручной разбор сейчас
    manual_share_tobe: float = 0.25         # [гипотеза] после конвейера = цель пилота (≤ 25%)
    auto_processing_cost: float = 0.0004    # млн ₽ (400 ₽) [гипотеза] инфраструктура и запросы в бюро на заявку

    # Риск: cash-flow-скоринг и ранний сигнал
    cor_reduction: float = 0.003            # [гипотеза] −0,3 п.п. стоимости риска на портфеле канала

    # Предложения банка (J1), оценка до пилота. В базовый NPV НЕ входит — отдельной строкой. После замера берём offer_clients и offer_application_lift
    offer_clients_share: float = 0.10       # [гипотеза] доля активных клиентов, которым движок одобряет предложение за год (демо: 3 из 5 — не выборка)
    offer_control_share: float = 0.10       # [прототип] контрольная группа: рассчитано, но не показано
    offer_takeup: float = 0.04              # [гипотеза] доля показанных предложений, которые доходят до выдачи
    offer_incrementality: float = 0.50      # [гипотеза] столько выдач не случилось бы без предложения — меряется контрольной группой
    offer_manager_cost: float = 0.0005      # млн ₽ (500 ₽) [гипотеза] время менеджера на одно показанное предложение
    offer_growth_share: float = 0.30        # [гипотеза] доля «Кредита на развитие» в выдачах по предложениям, остальное — экспресс
    offer_growth_loan: float = 6.0          # млн ₽ [гипотеза] средняя сумма «Кредита на развитие» по предложению

    # Затраты на продукт
    build_cost: float = 60.0                # млн ₽ [гипотеза] год 1: 10 FTE × 6 млн ₽ (полная стоимость)
    run_team_cost: float = 30.0             # млн ₽/год [гипотеза] 5 FTE на развитие и сопровождение
    infra_cost: float = 12.0                # млн ₽/год [гипотеза] кластер + 2 GPU-сервера под open-weights LLM
    discount_rate: float = 0.20             # [гипотеза] ставка дисконтирования ≈ стоимость капитала при ключевой 14%

    years: int = 3
    notes: dict = field(default_factory=dict, compare=False)


SCENARIOS: dict[str, Assumptions] = {
    "Пессимистичный": replace(
        Assumptions(),
        rollout=(0.05, 0.25, 0.50),
        gap_clients_per_year=0.15,
        radar_cor_uplift=1.8,
        radar_incrementality=0.5,
        radar_takeup=0.04,
        completion_uplift=0.02,
        manual_share_tobe=0.32,
        cor_reduction=0.0,
        overdraft_cor=0.028,
        build_cost=80.0,
    ),
    "Базовый": Assumptions(),
    "Оптимистичный": replace(
        Assumptions(),
        gap_clients_per_year=0.30,
        radar_takeup=0.15,
        radar_cor_uplift=1.2,
        radar_incrementality=0.85,
        completion_uplift=0.10,
        manual_share_tobe=0.15,
        cor_reduction=0.005,
    ),
}

# ---------------------------------------------------------------------------
# Юнит-экономика
# ---------------------------------------------------------------------------


@dataclass
class Unit:
    name: str
    income: float          # процентный + комиссионный доход в год, млн ₽
    funding: float         # стоимость фондирования в год
    risk: float            # стоимость риска в год
    opex: float            # операционные затраты в год (на одну единицу)

    capital: float = 0.0   # плата за капитал в год (после налога), млн ₽
    tax_rate: float = 0.0

    @property
    def pretax(self) -> float:
        return self.income - self.funding - self.risk - self.opex

    @property
    def margin(self) -> float:
        """Экономическая прибыль: маржа после налога минус плата за капитал (консервативно, без кредита FTP на собственные средства)"""
        return self.pretax * (1 - self.tax_rate) - self.capital


def overdraft_unit(a: Assumptions) -> Unit:
    balance = a.overdraft_limit * a.overdraft_utilization
    return Unit(
        "Овердрафт из радара (1 лимит, год)",
        income=balance * a.overdraft_rate + a.overdraft_limit * a.overdraft_limit_fee,
        funding=balance * a.ftp_rate,
        risk=a.overdraft_limit * a.overdraft_cor * a.radar_cor_uplift,
        opex=a.auto_processing_cost,
        capital=balance * a.capital_ratio * a.cost_of_equity,
        tax_rate=a.profit_tax,
    )


def express_unit(a: Assumptions) -> Unit:
    # Средняя задолженность аннуитетного кредита за срок ≈ 55% от суммы
    balance = a.avg_loan * 0.55
    return Unit(
        "Экспресс-кредит (1 кредит, год)",
        income=balance * a.express_rate,
        funding=balance * a.ftp_rate,
        risk=balance * a.express_cor,
        opex=a.auto_processing_cost / a.avg_term_years,
        capital=balance * a.capital_ratio * a.cost_of_equity,
        tax_rate=a.profit_tax,
    )


def growth_unit(a: Assumptions) -> Unit:
    balance = a.offer_growth_loan * 0.55
    return Unit(
        "Кредит на развитие по предложению (1 кредит, год)",
        income=balance * a.growth_rate,
        funding=balance * a.ftp_rate,
        risk=balance * a.growth_cor,
        opex=a.auto_processing_cost / a.avg_term_years,
        capital=balance * a.capital_ratio * a.cost_of_equity,
        tax_rate=a.profit_tax,
    )


# ---------------------------------------------------------------------------
# Эффекты по годам
# ---------------------------------------------------------------------------


@dataclass
class YearResult:
    year: int
    coverage: float
    radar_limits: float = 0
    extra_loans: float = 0
    radar_margin: float = 0
    conversion_margin: float = 0
    offer_loans: float = 0
    offer_margin: float = 0
    ops_saving: float = 0
    risk_saving: float = 0
    costs: float = 0

    @property
    def benefit(self) -> float:
        return self.radar_margin + self.conversion_margin + self.offer_margin + self.ops_saving + self.risk_saving

    @property
    def net(self) -> float:
        return self.benefit - self.costs


def simulate(a: Assumptions) -> list[YearResult]:
    od, ex = overdraft_unit(a), express_unit(a)
    active = a.sme_clients * a.active_rko_share
    results: list[YearResult] = []
    od_stock = 0.0      # лимиты, действующие на начало года (овердрафт продлевается ежегодно)
    loans_stock: list[float] = []  # выданные экспресс-кредиты, живут avg_term_years
    offers_stock: list[float] = []

    for y in range(a.years):
        cov = a.rollout[min(y, len(a.rollout) - 1)]
        r = YearResult(year=y + 1, coverage=cov)

        # 1. Радар: новые лимиты; 80% прошлогодних продлеваются
        new_limits = active * cov * a.gap_clients_per_year * a.radar_eligible * a.radar_takeup
        od_stock = od_stock * 0.8 + new_limits
        r.radar_limits = od_stock
        # В эффект идут только дополнительные лимиты: остальные клиенты взяли бы овердрафт и без радара
        r.radar_margin = od_stock * od.margin * a.radar_incrementality

        # 2. Рост конверсии онлайн-заявок → дополнительные кредиты
        apps = a.online_applications * cov
        r.extra_loans = apps * a.completion_uplift * a.approval_rate * a.offer_acceptance
        loans_stock.append(r.extra_loans)
        alive = sum(loans_stock[-int(a.avg_term_years):])
        r.conversion_margin = alive * ex.margin

        # Используем прирост относительно контроля. До пилота канал даёт нулевой вклад.
        r.offer_loans = a.offer_clients * cov * a.offer_application_lift * a.approval_rate * a.offer_acceptance
        offers_stock.append(r.offer_loans)
        r.offer_margin = sum(offers_stock[-int(a.avg_term_years):]) * ex.margin

        # 3. Меньше ручного андеррайтинга
        submitted = apps * (a.completion_asis + a.completion_uplift)
        r.ops_saving = submitted * (a.manual_share_asis - a.manual_share_tobe) * a.manual_review_cost * (1 - a.profit_tax)

        # 4. Ниже стоимость риска на портфеле канала (новые кредиты + овердрафты)
        channel_portfolio = alive * a.avg_loan * 0.55 + od_stock * a.overdraft_limit * a.overdraft_utilization
        r.risk_saving = channel_portfolio * a.cor_reduction * (1 - a.profit_tax)

        # Затраты уменьшают налогооблагаемую базу банка
        r.costs = ((a.build_cost if y == 0 else a.run_team_cost) + a.infra_cost) * (1 - a.profit_tax)
        results.append(r)
    return results


@dataclass
class OfferYear:
    year: int
    sent: float          # показано предложений
    disbursed: float     # выдано по ним, всего
    extra: float         # из них не случилось бы без предложения
    margin: float        # маржа дополнительных кредитов, действующих в этом году
    cost: float          # работа менеджеров после налога

    @property
    def net(self) -> float:
        return self.margin - self.cost


def offers(a: Assumptions) -> list[OfferYear]:
    """Рычаг «предложения банка» (J1-R18). Отдельно от simulate(): базовый NPV он не меняет."""
    unit = express_unit(a).margin * (1 - a.offer_growth_share) + growth_unit(a).margin * a.offer_growth_share
    active, stock, years = a.sme_clients * a.active_rko_share, [], []
    for y in range(a.years):
        sent = active * a.rollout[min(y, len(a.rollout) - 1)] * a.offer_clients_share * (1 - a.offer_control_share)
        disbursed = sent * a.offer_takeup
        stock.append(disbursed * a.offer_incrementality)
        years.append(OfferYear(y + 1, sent, disbursed, stock[-1], sum(stock[-int(a.avg_term_years):]) * unit, sent * a.offer_manager_cost * (1 - a.profit_tax)))
    return years


def offers_table(a: Assumptions) -> str:
    res = offers(a)
    rows = [
        "| млн ₽ | " + " | ".join(f"Год {o.year}" for o in res) + " |",
        "|---|" + "---:|" * len(res),
        "| Показано предложений, шт. | " + " | ".join(fmt(o.sent, 0) for o in res) + " |",
        "| Выдано по ним, шт. | " + " | ".join(fmt(o.disbursed, 0) for o in res) + " |",
        "| Из них дополнительных, шт. | " + " | ".join(fmt(o.extra, 0) for o in res) + " |",
        "| Маржа дополнительных кредитов | " + " | ".join(fmt(o.margin) for o in res) + " |",
        "| Работа менеджеров | " + " | ".join(f"−{fmt(o.cost)}" for o in res) + " |",
        "| **Чистый эффект** | " + " | ".join(f"**{fmt(o.net)}**" for o in res) + " |",
    ]
    return "\n".join(rows)


def offers_breakeven(a: Assumptions) -> float:
    """При какой доле «показано → выдано» предложения окупают работу менеджеров (NPV = 0)."""
    low, high = 0.0, 1.0
    for _ in range(60):
        mid = (low + high) / 2
        low, high = (mid, high) if npv([o.net for o in offers(replace(a, offer_takeup=mid))], a.discount_rate) < 0 else (low, mid)
    return high


@dataclass(frozen=True)
class AgentChannel:
    """Гипотезы отдельной когорты экспресс-кредитов. Деньги в млн ₽."""
    active_agents: int = 100
    applications_per_agent: float = 24
    issued_share: float = .25
    incrementality: float = .60
    disbursed_amount: float = 1.59
    term_years: int = 2
    agent_cac: float = .010
    application_cost: float = .0001


def agent_commission(disbursed: float) -> float:
    """Комиссия на одну заявку по нарастающей фактической выдаче, в млн ₽."""
    if disbursed < 0:
        raise ValueError("Выданная сумма должна быть неотрицательной")
    fee = (Decimal(str(disbursed)) * Decimal("0.005")).quantize(Decimal("0.00000001"), rounding=ROUND_HALF_UP)
    return float(min(Decimal("0.150"), fee))


@dataclass(frozen=True)
class AgentYear:
    active: float
    recruited: float
    applications: float
    issued: float
    additional: float
    commission: float
    acquisition: float
    contribution: float
    net: float


def agent_channel(a: Assumptions, channel: AgentChannel = AgentChannel()) -> list[AgentYear]:
    if not -1 <= channel.incrementality <= 1 or not 0 <= channel.issued_share <= 1:
        raise ValueError("Доля выдач должна быть от 0 до 1, дополнительность от −1 до 1")
    if channel.term_years < 1 or min(channel.active_agents, channel.applications_per_agent, channel.disbursed_amount,
                                     channel.agent_cac, channel.application_cost) < 0:
        raise ValueError("Срок должен быть положительным, объёмы и затраты неотрицательными")
    unit = express_unit(replace(a, avg_loan=channel.disbursed_amount, avg_term_years=channel.term_years)).margin
    weights = [.5] + [1.] * (channel.term_years - 1) + [.5]
    previous = 0.
    rows = []
    cohorts = []
    for year in range(a.years + channel.term_years):
        coverage = a.rollout[min(year, len(a.rollout) - 1)] if year < a.years else 0.
        active = channel.active_agents * coverage
        recruited = max(0., active - previous)
        previous = active
        applications = active * channel.applications_per_agent
        issued = applications * channel.issued_share
        additional = issued * channel.incrementality
        cohorts.append(additional)
        margin = unit * sum(count * weight for count, weight in zip(reversed(cohorts), weights))
        commission = issued * agent_commission(channel.disbursed_amount)
        variable_cost = applications * channel.application_cost
        recruiting_cost = recruited * channel.agent_cac
        contribution = margin - (commission + variable_cost) * (1 - a.profit_tax)
        net = contribution - recruiting_cost * (1 - a.profit_tax)
        rows.append(AgentYear(active, recruited, applications, issued, additional, commission,
                              variable_cost + recruiting_cost, contribution, net))
    return rows


def agent_breakeven(a: Assumptions, channel: AgentChannel = AgentChannel()) -> float | None:
    """Порог окупаемости канала (P7): доля выдач через агента, которых без него не было бы (дополнительность),
    при которой NPV канала = 0. None — канал не окупается даже при 100% дополнительных выдач."""
    def value(share: float) -> float:
        return npv([r.net for r in agent_channel(a, replace(channel, incrementality=share))], a.discount_rate)
    if value(1.) < 0:
        return None
    low, high = 0., 1.
    for _ in range(60):
        mid = (low + high) / 2
        low, high = (mid, high) if value(mid) < 0 else (low, mid)
    return high


def agent_report(a: Assumptions, channel: AgentChannel = AgentChannel()) -> str:
    rows = agent_channel(a, channel)
    applications = sum(r.applications for r in rows)
    issued = sum(r.issued for r in rows)
    active_years = sum(r.active for r in rows)
    def per(total: float, count: float, factor: float = 1.) -> str:
        return fmt(factor * total / count, 2) if count else "—"
    cumulative = 0.
    payback = "за горизонт расчёта не достигнута"
    for i, row in enumerate(rows, 1):
        cumulative += row.net
        if cumulative >= 0 and (row.net > 0 or cumulative > 0):
            payback = f"год {i}"
            break
    return "\n".join([
        "## Агентский канал (отдельная когорта экспресс-кредитов)",
        f"CAC агента: {fmt(channel.agent_cac * 1e6, 0)} ₽; CAC заявки: {per(sum(r.acquisition for r in rows), applications, 1e6)} ₽.",
        f"Выдач на активного агента в год: {per(issued, active_years)}; комиссия/выдача: {per(sum(r.commission for r in rows), issued, 1e6)} ₽.",
        f"Вклад до затрат на привлечение агента на одну выдачу: {per(sum(r.contribution for r in rows), issued, 1e6)} ₽.",
        f"NPV канала: {fmt(npv([r.net for r in rows], a.discount_rate), 3)} млн ₽. Окупаемость: {payback}.",
        breakeven_line(agent_breakeven(a, channel), channel.incrementality),
    ])


def breakeven_line(share: float | None, assumed: float) -> str:
    if share is None:
        return "Порог окупаемости: канал не окупается даже при 100% дополнительных выдач — нужны другие комиссия или затраты."
    return (f"Порог окупаемости: канал окупается, если не меньше {fmt(share * 100)}% выдач через агента — дополнительные "
            f"(клиент не взял бы кредит сам); в расчёте {fmt(assumed * 100, 0)}% [допущение]. Пилот проверяет долю контрольной группой.")


# ---------------------------------------------------------------------------
# ИИ-ассистент: замена агентского канала
# ---------------------------------------------------------------------------


@dataclass(frozen=True)
class AiAssistantChannel:
    """Канал ИИ-ассистента вместо агентов. Две фазы: кэшбэк 0,5% клиенту → без скидки."""
    applications_per_year_full: int = 2_400
    issued_share: float = .30
    incrementality: float = .60
    disbursed_amount: float = 1.59
    term_years: int = 2
    cashback_rate: float = 0.005
    cashback_cap: float = 0.150
    cashback_years: int = 2
    app_processing_cost: float = .0001
    retained_rko_clients: int = 200
    rko_annual_value: float = .025


@dataclass(frozen=True)
class AiAssistantYear:
    year: int
    phase: str
    applications: float
    issued: float
    additional: float
    credit_margin: float
    cashback_cost: float
    processing_cost: float
    retention_value: float
    net: float


def ai_assistant_channel(a: Assumptions, ch: AiAssistantChannel = AiAssistantChannel()) -> list[AiAssistantYear]:
    unit = express_unit(replace(a, avg_loan=ch.disbursed_amount, avg_term_years=ch.term_years)).margin
    weights = [.5] + [1.] * (ch.term_years - 1) + [.5]
    cohorts: list[float] = []
    rows: list[AiAssistantYear] = []
    for year in range(a.years + ch.term_years):
        cov = a.rollout[min(year, len(a.rollout) - 1)] if year < a.years else 0.
        apps = ch.applications_per_year_full * cov
        issued = apps * ch.issued_share
        additional = issued * ch.incrementality
        cohorts.append(additional)
        margin = unit * sum(c * w for c, w in zip(reversed(cohorts), weights))
        is_cb = year < ch.cashback_years
        cb_per = min(ch.disbursed_amount * ch.cashback_rate, ch.cashback_cap) if is_cb else 0
        cashback = issued * cb_per
        proc = apps * ch.app_processing_cost
        retention = ch.retained_rko_clients * cov * ch.rko_annual_value * (1 - a.profit_tax)
        net = margin - (cashback + proc) * (1 - a.profit_tax) + retention
        rows.append(AiAssistantYear(year + 1, "Кэшбэк 0,5%" if is_cb else "Без кэшбэка",
                                    apps, issued, additional, margin, cashback, proc, retention, net))
    return rows


def ai_assistant_breakeven(a: Assumptions, ch: AiAssistantChannel = AiAssistantChannel()) -> float | None:
    def value(share: float) -> float:
        return npv([r.net for r in ai_assistant_channel(a, replace(ch, incrementality=share))], a.discount_rate)
    if value(0.) >= 0:
        return 0.
    if value(1.) < 0:
        return None
    low, high = 0., 1.
    for _ in range(60):
        mid = (low + high) / 2
        low, high = (mid, high) if value(mid) < 0 else (low, mid)
    return high


def ai_assistant_report(a: Assumptions, ch: AiAssistantChannel = AiAssistantChannel()) -> str:
    rows = ai_assistant_channel(a, ch)
    ai_npv = npv([r.net for r in rows], a.discount_rate)
    total_cashback = sum(r.cashback_cost for r in rows)
    total_retention = sum(r.retention_value for r in rows)
    total_issued = sum(r.issued for r in rows)
    be = ai_assistant_breakeven(a, ch)
    be_str = "0%" if be == 0 else (f"{fmt(be * 100)}%" if be is not None else "не окупается")

    agent_rows = agent_channel(a)
    agent_npv = npv([r.net for r in agent_rows], a.discount_rate)
    agent_commission_total = sum(r.commission for r in agent_rows)

    return "\n".join([
        "## ИИ-ассистент вместо агентского канала",
        "",
        f"Фаза 1 (годы 1–{ch.cashback_years}): кэшбэк {fmt(ch.cashback_rate * 100)}% клиенту "
        f"(вместо комиссии агенту). Фаза 2: кэшбэк убран, 0,5% остаётся банку.",
        f"Выдач за период: {fmt(total_issued, 0)}. Кэшбэк клиентам: {fmt(total_cashback, 3)} млн ₽. "
        f"Удержание клиентов РКО: {fmt(total_retention, 3)} млн ₽.",
        f"NPV ИИ-ассистента: **{fmt(ai_npv, 3)} млн ₽** (агентский канал: {fmt(agent_npv, 3)}, "
        f"разница +{fmt(ai_npv - agent_npv, 3)}).",
        f"Порог окупаемости: {be_str} дополнительных (агенты: 82,5%).",
        f"Экономия комиссий (ИИ vs агенты): {fmt(agent_commission_total - total_cashback, 3)} млн ₽.",
    ])


def npv(values: list[float], rate: float) -> float:
    return sum(v / (1 + rate) ** (i + 1) for i, v in enumerate(values))


def payback_year(results: list[YearResult]) -> str:
    cumulative = 0.0
    for r in results:
        cumulative += r.net
        if cumulative >= 0:
            return f"год {r.year}"
    return "> 3 лет"


# ---------------------------------------------------------------------------
# Вывод
# ---------------------------------------------------------------------------


def fmt(v: float, digits: int = 1) -> str:
    return f"{v:,.{digits}f}".replace(",", " ").replace(".", ",")


def products(a: Assumptions) -> list[tuple[str, float, float, float, float]]:
    """Продукты движка (backend/.../Products/CreditProduct.cs): название, базовая ставка, стоимость риска через цикл
    (CostOfRisk, та же, что в юнит-экономике выше), доля суммы под риском в задолженности, комиссия за лимит в год.
    Овердрафт продаёт радар, поэтому его риск — с отрицательным отбором радара; к дефолту лимит выбран полностью."""
    return [
        ("Овердрафт", a.overdraft_rate, a.overdraft_cor * a.radar_cor_uplift, a.overdraft_utilization, a.overdraft_limit_fee),
        ("Экспресс-кредит", a.express_rate, a.express_cor, 1.0, 0.0),
        ("Кредит на развитие", a.growth_rate, a.growth_cor, 1.0, 0.0),
        ("Инвестиционный под залог", a.secured_rate, a.secured_cor, 1.0, 0.0),
    ]


def breakeven_rate(a: Assumptions, cor: float, drawn: float = 1.0, limit_fee: float = 0.0) -> float:
    """Ставка на задолженность, при которой экономическая прибыль Unit.margin = 0 без опер. затрат — та же формула,
    что CreditPolicy.BreakevenRate, тест в .NET это проверяет:
    (ставка + комиссия / загрузка − FTP − риск / загрузка) × (1 − налог) = капитал × доходность капитала"""
    return a.ftp_rate + cor / drawn + a.capital_ratio * a.cost_of_equity / (1 - a.profit_tax) - limit_fee / drawn


def breakeven_table(a: Assumptions) -> str:
    rows = [
        "| Продукт | Ставка продукта | Стоимость риска через цикл | Риск на задолженность | Безубыточная ставка | Запас, п. п. |",
        "|---|---:|---:|---:|---:|---:|",
    ]
    for name, rate, cor, drawn, fee in products(a):
        be = breakeven_rate(a, cor, drawn, fee)
        base = "от лимита" if drawn < 1 else "от задолженности"
        rows.append(f"| {name} | {fmt(rate * 100, 1)}% | {fmt(cor * 100, 2)}% {base} | {fmt(cor / drawn * 100, 2)}% | {fmt(be * 100, 2)}% | {fmt((rate - be) * 100, 2)} |")
    return "\n".join(rows)


def unit_table(a: Assumptions) -> str:
    rows = [
        "| Показатель, тыс. ₽ в год | Доход | Фондирование | Риск | Опер. | До налога | После налога 25% | Плата за капитал | **Экон. прибыль** |",
        "|---|---:|---:|---:|---:|---:|---:|---:|---:|",
    ]
    for u in (overdraft_unit(a), express_unit(a)):
        rows.append(
            f"| {u.name} | {fmt(u.income * 1000, 0)} | −{fmt(u.funding * 1000, 0)} | −{fmt(u.risk * 1000, 0)} | "
            f"−{fmt(u.opex * 1000, 1)} | {fmt(u.pretax * 1000, 0)} | {fmt(u.pretax * (1 - u.tax_rate) * 1000, 0)} | "
            f"−{fmt(u.capital * 1000, 0)} | **{fmt(u.margin * 1000, 1)}** |"
        )
    return "\n".join(rows)


def scenario_table(name: str, a: Assumptions) -> tuple[str, dict]:
    res = simulate(a)
    rows = [
        f"**{name}**",
        "",
        "| млн ₽ | " + " | ".join(f"Год {r.year} (охват {int(r.coverage * 100)}%)" for r in res) + " |",
        "|---|" + "---:|" * len(res),
        "| Действующих лимитов из радара, шт. | " + " | ".join(fmt(r.radar_limits, 0) for r in res) + " |",
        "| Доп. кредитов за счёт конверсии, шт. | " + " | ".join(fmt(r.extra_loans, 0) for r in res) + " |",
        "| Маржа овердрафтов из радара | " + " | ".join(fmt(r.radar_margin) for r in res) + " |",
        "| Маржа доп. кредитов | " + " | ".join(fmt(r.conversion_margin) for r in res) + " |",
        "| Доп. выдачи по предложениям банка, шт. | " + " | ".join(fmt(r.offer_loans, 0) for r in res) + " |",
        "| Маржа предложений банка | " + " | ".join(fmt(r.offer_margin) for r in res) + " |",
        "| Экономия на ручном андеррайтинге | " + " | ".join(fmt(r.ops_saving) for r in res) + " |",
        "| Снижение стоимости риска | " + " | ".join(fmt(r.risk_saving) for r in res) + " |",
        "| **Эффект** | " + " | ".join(f"**{fmt(r.benefit)}**" for r in res) + " |",
        "| Затраты (команда + инфраструктура) | " + " | ".join(f"−{fmt(r.costs)}" for r in res) + " |",
        "| **Чистый эффект** | " + " | ".join(f"**{fmt(r.net)}**" for r in res) + " |",
    ]
    nets = [r.net for r in res]
    total_cost = sum(r.costs for r in res)
    # Экономия на ручном разборе держится на гипотезе о текущей доле (40%) — показываем NPV и без этого рычага
    nets_no_ops = [r.net - r.ops_saving for r in res]
    summary = {
        "Сценарий": name,
        "NPV, млн ₽": round(npv(nets, a.discount_rate), 1),
        "NPV без экономии на разборе": round(npv(nets_no_ops, a.discount_rate), 1),
        "Эффект за 3 года, млн ₽": round(sum(r.benefit for r in res), 1),
        "Затраты за 3 года, млн ₽": round(total_cost, 1),
        "ROI": f"{sum(nets) / total_cost:.1f}x",
        "Окупаемость": payback_year(res),
    }
    return "\n".join(rows), summary


def sensitivity(base: Assumptions) -> str:
    """Как меняется NPV базового сценария при сдвиге одного допущения."""
    levers = [
        ("radar_takeup", "Конверсия радара", 0.04, 0.15),
        ("express_rate", "Ставка экспресс-кредита", 0.19, 0.25),
        ("gap_clients_per_year", "Доля клиентов с разрывом", 0.15, 0.35),
        ("completion_uplift", "Рост доходимости заявок, п.п.", 0.03, 0.10),
        ("overdraft_cor", "Стоимость риска овердрафта (от лимита)", 0.03, 0.012),
        ("ftp_rate", "Стоимость фондирования", 0.17, 0.13),
        ("manual_share_tobe", "Доля ручного разбора после", 0.32, 0.15),
        ("manual_share_asis", "Доля ручного разбора сейчас", 0.30, 0.50),
        ("radar_incrementality", "Доля дополнительных лимитов радара", 0.5, 0.85),
        ("radar_cor_uplift", "Отрицательный отбор радара (риск ×)", 1.8, 1.2),
    ]
    base_npv = npv([r.net for r in simulate(base)], base.discount_rate)
    rows = ["| Допущение | Хуже | NPV, млн ₽ | Лучше | NPV, млн ₽ |", "|---|---:|---:|---:|---:|"]
    for attr, label, worse, better in levers:
        npv_w = npv([r.net for r in simulate(replace(base, **{attr: worse}))], base.discount_rate)
        npv_b = npv([r.net for r in simulate(replace(base, **{attr: better}))], base.discount_rate)
        rows.append(f"| {label} | {worse:g} | {fmt(npv_w)} | {better:g} | {fmt(npv_b)} |")
    rows.append(f"| *База* | | *{fmt(base_npv)}* | | |")
    return "\n".join(rows)


def main() -> None:
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser()
    parser.add_argument("--csv", type=Path, help="папка для CSV-выгрузки")
    parser.add_argument("--offer-clients", type=int, default=0, help="годовая отдельная аудитория предложений экспресса при полном охвате")
    parser.add_argument("--offer-application-lift", type=float, default=0, help="доля с заявкой в группе показа минус доля в контроле")
    args = parser.parse_args()
    if args.offer_clients < 0 or not -1 <= args.offer_application_lift <= 1:
        parser.error("Число клиентов должно быть неотрицательным, разница долей — от −1 до 1")

    scenarios = {name: replace(a, offer_clients=args.offer_clients, offer_application_lift=args.offer_application_lift)
                 for name, a in SCENARIOS.items()}
    base = scenarios["Базовый"]
    print("## Юнит-экономика (базовый сценарий)\n")
    print(unit_table(base), "\n")
    print(
        f"Стоимость риска экспресса {fmt(base.express_cor * 100)}% выше аппетита авторешения (EL ≤ 2,25%): это потери через цикл, "
        "они включают одобрения аналитика до порога рассмотрения (PD ≤ 10%) и стрессовый год. "
        f"Овердрафт: риск {fmt(base.overdraft_cor * 100)}% от лимита × {fmt(base.radar_cor_uplift)} (отрицательный отбор радара) — "
        "к дефолту лимит выбран полностью.\n"
    )
    print("## Безубыточные ставки продуктов (та же стоимость риска через цикл, что в юнит-экономике и NPV)\n")
    print(breakeven_table(base), "\n")

    summaries = []
    print("## Эффект по годам\n")
    for name, a in scenarios.items():
        table, summary = scenario_table(name, a)
        summaries.append(summary)
        print(table, "\n")

    print("## Итог по сценариям\n")
    keys = list(summaries[0])
    print("| " + " | ".join(keys) + " |")
    print("|" + "---|" * len(keys))
    for s in summaries:
        print("| " + " | ".join(str(s[k]).replace(".", ",") for k in keys) + " |")
    print("\n## Предложения банка (J1): отдельный рычаг, в NPV выше не входит\n")
    print(offers_table(base))
    worse = replace(base, offer_takeup=0.02, offer_incrementality=0.3)
    print(
        f"\nNPV рычага — {fmt(npv([o.net for o in offers(base)], base.discount_rate))} млн ₽; при доле выдач 2% и дополнительности 30% — "
        f"{fmt(npv([o.net for o in offers(worse)], base.discount_rate))}. Окупается с доли «показано → выдано» {fmt(offers_breakeven(base) * 100, 2)}%."
    )
    cheap = replace(base, offer_manager_cost=0.00005)
    print(
        f"Кампанией, без работы менеджера с каждым клиентом (50 ₽ на показ), — {fmt(npv([o.net for o in offers(cheap)], base.discount_rate))} млн ₽, "
        f"окупается с {fmt(offers_breakeven(cheap) * 100, 2)}%. Вывод: показываем кампанией, менеджер работает только с крупными предложениями."
    )
    print("\n## Чувствительность NPV (базовый сценарий)\n")
    print(sensitivity(base))
    print(ai_assistant_report(base))
    print()
    print(agent_report(base))

    if args.csv:
        args.csv.mkdir(parents=True, exist_ok=True)
        with open(args.csv / "scenarios.csv", "w", newline="", encoding="utf-8-sig") as f:
            writer = csv.DictWriter(f, fieldnames=keys)
            writer.writeheader()
            writer.writerows(summaries)
        for name, a in scenarios.items():
            with open(args.csv / f"years_{name}.csv", "w", newline="", encoding="utf-8-sig") as f:
                w = csv.writer(f)
                w.writerow(["Год", "Охват", "Лимиты радара", "Доп. кредиты", "Маржа радара", "Маржа кредитов", "Экономия опер.", "Экономия риска", "Затраты", "Чистый эффект", "Доп. выдачи по предложениям", "Маржа предложений"])
                for r in simulate(a):
                    w.writerow([r.year, r.coverage, round(r.radar_limits), round(r.extra_loans), round(r.radar_margin, 1), round(r.conversion_margin, 1), round(r.ops_saving, 1), round(r.risk_saving, 1), round(r.costs, 1), round(r.net, 1), round(r.offer_loans), round(r.offer_margin, 1)])
        print(f"\nCSV сохранены в {args.csv}")


if __name__ == "__main__":
    main()
