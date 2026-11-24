"""Экономика рекламной кампании: сколько банк может заплатить за клиента и чего стоит бюджет.

Запуск:  python business/marketing.py   → таблицы docs/marketing-campaign.md

Все допущения о продукте — из business/model.py. Бюджет и комиссия агента — [гипотеза].
Прибыль от кредитов по маркетингу в базовый NPV не добавляем: рост доходимости там уже учтён.
"""

from __future__ import annotations

import sys
from dataclasses import replace

from model import Assumptions, SCENARIOS, express_unit, fmt, npv, overdraft_unit, simulate

STAGE1, STAGE2 = 2.0, 8.0     # млн ₽ до налога [гипотеза]: этап 1 — год 1, этап 2 — год 2 (после проверки пилота)
AGENT_FEE = 0.005             # [гипотеза] комиссия агента, доля выданной суммы (backend: AgentCommission)
OVERDRAFT_RENEWAL = 0.8       # как в model.simulate: 80% лимитов продлеваются


def lifetime(a: Assumptions) -> dict[str, float]:
    """Приведённая экономическая прибыль одного клиента за 3 года, млн ₽ после налога."""
    ex, d = express_unit(a), a.discount_rate

    def overdraft(x: Assumptions) -> float:
        return sum(overdraft_unit(x).margin * OVERDRAFT_RENEWAL**y / (1 + d) ** (y + 1) for y in range(x.years))

    return {
        "Экспресс-кредит": sum(ex.margin / (1 + d) ** (y + 1) for y in range(int(a.avg_term_years))),
        "Овердрафт из радара": overdraft(a),
        "Овердрафт без отбора радара": overdraft(replace(a, radar_cor_uplift=1.0)),
    }


def main() -> None:
    sys.stdout.reconfigure(encoding="utf-8")
    a = SCENARIOS["Базовый"]
    d, keep = a.discount_rate, 1 - a.profit_tax
    values = lifetime(a)
    sums = {"Экспресс-кредит": a.avg_loan, "Овердрафт из радара": a.overdraft_limit, "Овердрафт без отбора радара": a.overdraft_limit}

    print("## Сколько можно заплатить за клиента (до налога, ₽)\n")
    print("| Продукт | Экон. прибыль за жизнь клиента после налога | Потолок затрат на клиента | Комиссия агента 0,5% | Остаётся после агента |")
    print("|---|---:|---:|---:|---:|")
    for name, v in values.items():
        cap, fee = v / keep * 1e6, sums[name] * AGENT_FEE * 1e6
        print(f"| {name} | {fmt(v * 1e6, 0)} | {fmt(cap, 0)} | {fmt(fee, 0)} | {fmt(cap - fee, 0)} |")

    cap = values["Экспресс-кредит"] / keep * 1e6
    per_app = cap * a.approval_rate * a.offer_acceptance
    print("\n## Платный канал, экспресс-кредит (₽)\n")
    print(f"- Безубыточная цена отправленной заявки: {fmt(per_app, 0)} (одобрение {a.approval_rate:.0%} × принятие оферты {a.offer_acceptance:.0%})")
    print(f"- То же с поправкой на 70% дополнительности: {fmt(per_app * a.radar_incrementality, 0)}")
    print(f"- Безубыточная цена начатой заявки: {fmt(per_app * a.completion_asis, 0)}")

    print("\n## Сколько кредитов окупают расход\n")
    print("| Расход, млн ₽ | Доп. экспресс-кредитов | Доп. отправленных заявок |")
    print("|---:|---:|---:|")
    for s in (0.8, STAGE1, STAGE2, STAGE1 + STAGE2, 30.0):
        loans = s * keep / values["Экспресс-кредит"]
        print(f"| {fmt(s)} | {fmt(loans, 0)} | {fmt(loans / (a.approval_rate * a.offer_acceptance), 0)} |")

    def base(x: Assumptions) -> float:
        return npv([r.net for r in simulate(x)], d)

    b = base(a)
    plans = {"Без рекламы": (0, 0), "Только этап 1": (STAGE1, 0), "Этапы 1 и 2": (STAGE1, STAGE2),
             "Сразу 10 млн ₽ в год 1": (10, 0), "Сразу 30 млн ₽ в год 1": (30, 0)}
    print("\n## NPV базового сценария, если реклама не принесла ничего, млн ₽\n")
    print("| План | NPV | Изменение |")
    print("|---|---:|---:|")
    for name, spend in plans.items():
        cost = npv([s * keep for s in spend], d)
        print(f"| {name} | {fmt(b - cost)} | {fmt(0.0 - cost)} |")

    point = base(replace(a, completion_uplift=a.completion_uplift + 0.01)) - b
    print("\n## Цена рычагов, млн ₽ NPV\n")
    print(f"- +1 п.п. доходимости заявок сверх базовых +5 п.п.: {fmt(point)}")
    print(f"- Конверсия радара 8% → 15%: {fmt(base(replace(a, radar_takeup=0.15)) - b)}")
    print(f"- +5% новых онлайн-заявок: {fmt(base(replace(a, online_applications=int(a.online_applications * 1.05))) - b)}")
    print(f"- Отрицательный отбор радара ×1,4 → ×1,8: {fmt(base(replace(a, radar_cor_uplift=1.8)) - b)}")
    for name, spend in (("этап 1", (STAGE1, 0)), ("этапы 1 и 2", (STAGE1, STAGE2))):
        print(f"- Прирост доходимости, который окупает {name}: {fmt(npv([s * keep for s in spend], d) / point, 2)} п.п.")

    pilot = a.sme_clients * a.active_rko_share * a.rollout[0]
    eligible = pilot * a.gap_clients_per_year * a.radar_eligible / 2
    shown = eligible * 0.9
    started = a.online_applications * a.rollout[0] / 2
    print("\n## Пилот, 6 месяцев\n")
    print(f"- Активных клиентов в пилоте: {fmt(pilot, 0)}; подходит для карточки радара: {fmt(eligible, 0)}, из них видят её (без контрольных 10%): {fmt(shown, 0)}")
    print(f"- Лимитов при конверсии {a.radar_takeup:.0%}: {fmt(shown * a.radar_takeup, 0)}")
    print(f"- Начатых заявок: {fmt(started, 0)}; отправленных было бы {fmt(started * a.completion_asis, 0)}, цель {fmt(started * (a.completion_asis + a.completion_uplift), 0)}; доп. кредитов: {fmt(started * a.completion_uplift * a.approval_rate * a.offer_acceptance, 0)}")


if __name__ == "__main__":
    main()
