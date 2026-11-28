"""Финансовый расчёт «Альфа Вовремя»: прибыль, денежный поток, IRR, окупаемость, проверка модели, Монте-Карло.

Запуск:  python business/finance.py              → таблицы docs/finance-report.md
         python business/finance.py --runs 2000  → быстрее

Допущения — из business/model.py, сама модель не меняется. Поправки аудита включаются здесь по одной.
Деньги — в млн ₽, если не сказано иначе.
"""

from __future__ import annotations

import argparse
import random
import sys
from dataclasses import dataclass, replace

if __package__:
    from .model import agent_commission, Assumptions, SCENARIOS, express_unit, fmt, npv, overdraft_unit, simulate
else:
    from model import agent_commission, Assumptions, SCENARIOS, express_unit, fmt, npv, overdraft_unit, simulate

SEED = 20261124
WEIGHTS = {"Пессимистичный": 0.25, "Базовый": 0.50, "Оптимистичный": 0.25}  # [гипотеза]
AGENT_SHARE = 0.20     # ставка — из прототипа; доля кредитов через агентов — [гипотеза]
MARKETING = (2.0, 8.0, 0.0)              # docs/marketing-campaign.md, до налога [гипотеза]
PASS_THROUGH = 0.7                       # [гипотеза] какая часть изменения фондирования переходит в ставку клиента


@dataclass(frozen=True)
class Fixes:
    manual_extra: bool = False   # разбор дополнительных заявок стоит денег
    auto_extra: bool = False     # проверка дополнительных заявок, которые не стали кредитом
    half_year: bool = False      # выданное в течение года работает в нём в среднем полгода
    agents: bool = False         # комиссия агентов
    marketing: bool = False      # реклама
    runoff: bool = False         # доходы после 3-го года от уже выданного, без новых выдач и без команды
    equity_credit: bool = False  # 12% баланса фондирует капитал, а не FTP (поправка в плюс)
    loan_incrementality: float = 1.0  # доля доп. кредитов, которых без продукта не было бы


ERRORS = Fixes(manual_extra=True, auto_extra=True)                # пропущенные затраты
AUDIT = replace(ERRORS, half_year=True, runoff=True)              # плюс время выдач
PRACTICE = replace(AUDIT, equity_credit=True)                     # плюс капитал по банковской практике
FULL = replace(AUDIT, agents=True, marketing=True)
FULL_PRACTICE = replace(PRACTICE, agents=True, marketing=True)


@dataclass
class Year:
    income: float = 0.0
    funding: float = 0.0
    risk: float = 0.0
    processing: float = 0.0
    ops_saving: float = 0.0
    risk_saving: float = 0.0
    team: float = 0.0
    selling: float = 0.0
    capital_charge: float = 0.0
    balance: float = 0.0
    tax_rate: float = 0.0

    @property
    def pretax(self) -> float:
        return (self.income - self.funding - self.risk - self.processing + self.ops_saving + self.risk_saving
                - self.team - self.selling)

    @property
    def tax(self) -> float:
        return self.pretax * self.tax_rate

    @property
    def profit(self) -> float:
        return self.pretax - self.tax

    @property
    def economic(self) -> float:
        return self.profit - self.capital_charge


def project(a: Assumptions, f: Fixes = Fixes()) -> list[Year]:
    """Тот же расчёт, что model.simulate, но по строкам отчёта о прибыли. Без поправок совпадает с ним (проверка в main)."""
    ex, od = express_unit(a), overdraft_unit(a)
    ex_bal, od_bal = a.avg_loan * 0.55, a.overdraft_limit * a.overdraft_utilization
    active = a.sme_clients * a.active_rko_share
    stock, cohorts, out = 0.0, [], []
    life = int(a.avg_term_years)
    for y in range(a.years):
        cov = a.rollout[min(y, len(a.rollout) - 1)]
        new = active * cov * a.gap_clients_per_year * a.radar_eligible * a.radar_takeup
        kept = stock * 0.8
        stock = kept + new
        limits = kept + new * (0.5 if f.half_year else 1.0)
        apps = a.online_applications * cov
        cohorts.append(apps * a.completion_uplift * a.approval_rate * a.offer_acceptance * f.loan_incrementality)
        if f.half_year:   # половина первого года, полные годы, половина последнего
            weights = [0.5] + [1.0] * (life - 1) + [0.5]
        else:
            weights = [1.0] * life
        alive = sum(c * w for c, w in zip(reversed(cohorts), weights))
        inc = limits * a.radar_incrementality
        r = Year(tax_rate=a.profit_tax)
        for units, u, bal in ((inc, od, od_bal), (alive, ex, ex_bal)):
            r.income += units * u.income
            r.funding += units * u.funding * ((1 - a.capital_ratio) if f.equity_credit else 1.0)
            r.risk += units * u.risk
            r.processing += units * u.opex
            r.capital_charge += units * u.capital
            r.balance += units * bal
        before, after = apps * a.completion_asis, apps * (a.completion_asis + a.completion_uplift)
        if f.manual_extra:
            r.ops_saving = (before * a.manual_share_asis - after * a.manual_share_tobe) * a.manual_review_cost
        else:
            r.ops_saving = after * (a.manual_share_asis - a.manual_share_tobe) * a.manual_review_cost
        if f.auto_extra:
            r.processing += apps * a.completion_uplift * (1 - a.approval_rate * a.offer_acceptance) * a.auto_processing_cost
        r.risk_saving = (alive * ex_bal + limits * od_bal) * a.cor_reduction
        r.team = (a.build_cost if y == 0 else a.run_team_cost) + a.infra_cost
        if f.agents:
            r.selling += cohorts[-1] * AGENT_SHARE * agent_commission(a.avg_loan)
        if f.marketing:
            r.selling += MARKETING[y]
        out.append(r)
    if f.runoff:
        # Экспресс: остаток срока выданных когорт; овердрафты: вторые полгода лимитов последнего года
        limit_tail = new * a.radar_incrementality * (0.5 if f.half_year else 0.0)
        for step in range(1, len(weights)):
            r = Year(tax_rate=a.profit_tax)
            alive = sum(c * w for c, w in zip(reversed([*cohorts, *[0.0] * step]), weights))
            parts = [(alive, ex, ex_bal)]
            if step == 1:
                parts.append((limit_tail, od, od_bal))
            for units, u, bal in parts:
                r.income += units * u.income
                r.funding += units * u.funding * ((1 - a.capital_ratio) if f.equity_credit else 1.0)
                r.risk += units * u.risk
                r.processing += units * u.opex
                r.capital_charge += units * u.capital
                r.balance += units * bal
            r.risk_saving = alive * ex_bal * a.cor_reduction
            out.append(r)
    return out


def value(a: Assumptions, f: Fixes = Fixes()) -> float:
    return npv([r.economic for r in project(a, f)], a.discount_rate)


def solve(fn, lo: float, hi: float) -> float | None:
    """Корень монотонной функции; None — корня на отрезке нет."""
    a, b = fn(lo), fn(hi)
    if a * b > 0:
        return None
    for _ in range(80):
        mid = (lo + hi) / 2
        m = fn(mid)
        lo, hi, a = (mid, hi, m) if a * m > 0 else (lo, mid, a)
    return (lo + hi) / 2


def irr(flows: list[float]) -> float | None:
    return solve(lambda r: npv(flows, r), -0.9, 20.0)


def payback(flows: list[float], rate: float = 0.0) -> str:
    total = 0.0
    for i, v in enumerate(flows, 1):
        v /= (1 + rate) ** i
        if v > 0 and total + v >= 0:
            return f"{fmt(i - 1 + -total / v)} года"
        total += v
    return "> 3 лет"


def table(head: list[str], rows: list[list[str]], left: int = 1) -> None:
    print("| " + " | ".join(head) + " |")
    print("|" + "---|" * left + "---:|" * (len(head) - left))
    for r in rows:
        print("| " + " | ".join(r) + " |")
    print()


def draw(a: Assumptions, rnd: random.Random) -> Assumptions:
    """Границы — те же «хуже / лучше», что в чувствительности model.py; ставки ходят вместе с фондированием."""
    def t(low: float, mode: float, high: float) -> float:
        return rnd.triangular(low, high, mode)
    ftp = t(0.13, a.ftp_rate, 0.17)
    shift = (ftp - a.ftp_rate) * PASS_THROUGH
    return replace(
        a, ftp_rate=ftp,
        express_rate=a.express_rate + shift + t(-0.015, 0, 0.015),
        overdraft_rate=a.overdraft_rate + shift + t(-0.015, 0, 0.015),
        radar_takeup=t(0.04, 0.08, 0.15), gap_clients_per_year=t(0.15, 0.25, 0.35),
        radar_incrementality=t(0.50, 0.70, 0.85), radar_cor_uplift=t(1.2, 1.4, 1.8),
        completion_uplift=t(0.0, 0.05, 0.10), overdraft_cor=t(0.012, 0.02, 0.03),
        express_cor=t(0.025, 0.035, 0.05), cor_reduction=t(0.0, 0.003, 0.005),
        manual_share_asis=t(0.30, 0.40, 0.50), manual_share_tobe=t(0.15, 0.25, 0.32),
        build_cost=t(50, 60, 80),
    )


def monte_carlo(a: Assumptions, f: Fixes, runs: int) -> list[float]:
    rnd = random.Random(SEED)
    return sorted(value(draw(a, rnd), f) for _ in range(runs))


def main() -> None:
    sys.stdout.reconfigure(encoding="utf-8")
    p = argparse.ArgumentParser()
    p.add_argument("--runs", type=int, default=20_000)
    runs = p.parse_args().runs
    base = SCENARIOS["Базовый"]
    d = base.discount_rate

    # Без поправок расчёт обязан совпадать с моделью
    for name, a in SCENARIOS.items():
        for mine, ref in zip(project(a), simulate(a)):
            assert abs(mine.economic - ref.net) < 1e-9, (name, mine.economic, ref.net)

    def pnl(title: str, f: Fixes) -> None:
        ys = project(base, f)
        print(f"## {title}, млн ₽\n")
        lines = [("Проценты и комиссии", "income", 1), ("Фондирование", "funding", -1), ("Стоимость риска", "risk", -1),
                 ("Обработка заявок", "processing", -1), ("Экономия на ручном разборе", "ops_saving", 1),
                 ("Снижение стоимости риска", "risk_saving", 1), ("Команда и инфраструктура", "team", -1),
                 ("Реклама и агенты", "selling", -1), ("**Прибыль до налога**", "pretax", 1), ("Налог 25%", "tax", -1),
                 ("**Чистая прибыль**", "profit", 1), ("Плата за капитал", "capital_charge", -1),
                 ("**Экономическая прибыль**", "economic", 1)]
        rows = []
        for label, attr, sign in lines:
            v = [sign * getattr(y, attr) for y in ys]
            if any(abs(x) > 1e-9 for x in v):
                rows.append([label] + [fmt(x) for x in v] + [fmt(sum(v))])
        rows.append(["Средний портфель", *[fmt(y.balance, 0) for y in ys], ""])
        rows.append(["Капитал под портфель", *[fmt(y.balance * base.capital_ratio, 0) for y in ys], ""])
        table(["Строка"] + [f"Год {i}" for i in range(1, len(ys) + 1)] + ["Всего"], rows)
        cum, row = 0.0, []
        for y in ys:
            cum += y.economic
            row.append(fmt(cum))
        print(f"Накопленная экономическая прибыль: {' → '.join(row)}\n")

    pnl("Прибыль, модель как есть", Fixes())
    pnl("Прибыль после аудита", AUDIT)

    print("## Показатели по сценариям\n")
    rows = []
    for label, f in (("как есть", Fixes()), ("после аудита", AUDIT), ("аудит + капитал по практике", PRACTICE),
                     ("всё + реклама и агенты", FULL_PRACTICE)):
        ev = 0.0
        for name, a in SCENARIOS.items():
            flows = [r.economic for r in project(a, f)]
            v, i = npv(flows, d), irr(flows)
            ev += WEIGHTS[name] * v
            rows.append([name, label, fmt(v), "—" if i is None else f"{i * 100:.0f}%", payback(flows), payback(flows, d)])
        rows.append(["**Среднее 25/50/25**", label, f"**{fmt(ev)}**", "", "", ""])
    table(["Сценарий", "Расчёт", "NPV", "IRR", "Окупаемость", "С дисконтом"], rows, 2)

    print("## Что меняет аудит (базовый, NPV млн ₽)\n")
    b, rows = value(base), []
    rows.append(["Модель как есть", "", fmt(b)])
    for label, f in (
        ("Разбор дополнительных заявок", Fixes(manual_extra=True)), ("Проверка доп. заявок без кредита", Fixes(auto_extra=True)),
        ("**Обе пропущенные затраты**", ERRORS),
        ("Выдачи в течение года", Fixes(half_year=True)),
        ("Выдачи в течение года + остаток срока после 3-го года", Fixes(half_year=True, runoff=True)),
        ("**Аудит: затраты и время**", AUDIT),
        ("Капитал вместо FTP на 12% баланса", Fixes(equity_credit=True)),
        ("**Аудит + капитал по практике**", PRACTICE),
        ("Комиссия агентов, 20% доп. кредитов", Fixes(agents=True)), ("Реклама 2 + 8 млн ₽", Fixes(marketing=True)),
        ("Только 70% доп. кредитов действительно новые", Fixes(loan_incrementality=0.7)),
        ("**Аудит + реклама + агенты**", FULL),
        ("**Аудит + капитал + реклама + агенты**", FULL_PRACTICE),
    ):
        v = value(base, f)
        rows.append([label, fmt(v - b), fmt(v)])
    table(["Поправка", "Изменение", "NPV"], rows)

    print("## Точки безубыточности: NPV = 0 (остальное — базовое)\n")
    rows = []
    for attr, label, lo, hi, pct in (
        ("manual_share_asis", "Ручной разбор сейчас", 0.0, 0.9, 1), ("manual_share_tobe", "Ручной разбор после", 0.0, 0.6, 1),
        ("express_rate", "Ставка экспресса", 0.15, 0.35, 1), ("ftp_rate", "Стоимость фондирования", 0.08, 0.25, 1),
        ("express_cor", "Риск экспресса", 0.0, 0.10, 1), ("overdraft_cor", "Риск овердрафта, от лимита", 0.0, 0.10, 1),
        ("completion_uplift", "Рост доходимости", -0.1, 0.4, 1), ("build_cost", "Разработка, млн ₽", 0, 300, 0),
    ):
        cell = []
        for f in (Fixes(), AUDIT, PRACTICE):
            r = solve(lambda x: value(replace(base, **{attr: x}), f), lo, hi)
            cell.append("нет" if r is None else (f"{fmt(r * 100)}%" if pct else fmt(r)))
        cur = getattr(base, attr)
        rows.append([label, f"{fmt(cur * 100)}%" if pct else fmt(cur), *cell])
    table(["Допущение", "Сейчас", "Порог, как есть", "Порог после аудита", "Порог: аудит + капитал"], rows)

    print("## NPV после аудита: ручной разбор сейчас × ставка экспресса\n")
    rates = (0.21, 0.22, 0.225, 0.23, 0.24)
    table(["Ручной разбор"] + [fmt(r * 100) + "%" for r in rates],
          [[f"{m:.0%}"] + [fmt(value(replace(base, manual_share_asis=m, express_rate=r), AUDIT)) for r in rates]
           for m in (0.30, 0.35, 0.40, 0.45, 0.50)])

    print(f"## Монте-Карло, {fmt(runs, 0)} прогонов\n")
    rows = []
    for label, f in (("Как есть", Fixes()), ("После аудита", AUDIT), ("Аудит + капитал", PRACTICE),
                     ("Аудит + капитал + реклама и агенты", FULL_PRACTICE)):
        x = monte_carlo(base, f, runs)
        q = lambda s: x[int(s * (len(x) - 1))]
        tail = x[: max(1, int(len(x) * 0.05))]
        rows.append([label, fmt(sum(x) / len(x)), fmt(q(0.05)), fmt(q(0.5)), fmt(q(0.95)),
                     fmt(sum(tail) / len(tail)), f"{sum(v > 0 for v in x) / len(x):.0%}"])
    table(["Расчёт", "Среднее", "5%", "Медиана", "95%", "Среднее в худших 5%", "Доля с NPV > 0"], rows)

    print("## Что сильнее всего двигает результат (Монте-Карло, после аудита, корреляция с NPV)\n")
    rnd, draws = random.Random(SEED), []
    for _ in range(min(runs, 5000)):
        s = draw(base, rnd)
        draws.append((s, value(s, AUDIT)))
    my = sum(v for _, v in draws) / len(draws)
    sy = sum((v - my) ** 2 for _, v in draws) ** 0.5
    cors = []
    for attr, label in (("manual_share_asis", "Ручной разбор сейчас"), ("manual_share_tobe", "Ручной разбор после"),
                        ("completion_uplift", "Рост доходимости"), ("express_cor", "Риск экспресса"), ("express_rate", "Ставка экспресса"),
                        ("overdraft_cor", "Риск овердрафта"), ("radar_cor_uplift", "Отбор радара"), ("cor_reduction", "Снижение риска"),
                        ("build_cost", "Разработка"), ("radar_takeup", "Конверсия радара"), ("ftp_rate", "Фондирование")):
        xs = [getattr(s, attr) for s, _ in draws]
        mx = sum(xs) / len(xs)
        sx = sum((v - mx) ** 2 for v in xs) ** 0.5
        cors.append((sum((x - mx) * (v - my) for x, (_, v) in zip(xs, draws)) / sx / sy, label))
    table(["Допущение", "Корреляция"], [[l, fmt(c, 2)] for c, l in sorted(cors, key=lambda t: -abs(t[0]))])

    print("## Предел цены отправленной заявки на экспресс, ₽\n")
    keep, sign = 1 - base.profit_tax, base.approval_rate * base.offer_acceptance
    cost = base.manual_share_tobe * base.manual_review_cost + (1 - sign) * base.auto_processing_cost
    rows = []
    for label, credit in (("Плата за капитал как в модели", 0.0), ("Капитал по практике", 1.0)):
        ep = express_unit(base).margin + credit * base.avg_loan * 0.55 * base.capital_ratio * base.ftp_rate * keep
        pv = sum(ep / (1 + d) ** (i + 1) for i in range(int(base.avg_term_years))) / keep
        rows.append([label, fmt(pv * sign * 1e6, 0), fmt((pv * sign - cost) * 1e6, 0), fmt((pv * sign - cost) * 0.7e6, 0)])
    table(["Вариант", "Без стоимости разбора", "За вычетом разбора и проверки", "При 70% дополнительности"], rows)

    print("## Доходность капитала по продуктам (год)\n")
    rows = []
    for u, bal in ((overdraft_unit(base), base.overdraft_limit * base.overdraft_utilization), (express_unit(base), base.avg_loan * 0.55)):
        cap = bal * base.capital_ratio
        prof = u.pretax * (1 - base.profit_tax)
        rows.append([u.name, fmt(prof * 1000), fmt(cap * 1000), f"{fmt(prof / cap * 100)}%", f"{base.cost_of_equity:.0%}"])
    table(["Продукт", "Чистая прибыль, тыс. ₽", "Капитал, тыс. ₽", "Доходность капитала", "Требуемая"], rows)


if __name__ == "__main__":
    main()
