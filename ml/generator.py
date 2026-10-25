"""Структурный генератор синтетических заёмщиков МСБ с заранее заданными «истинными» зависимостями.

Идея (research/02 §C.2): риск дефолта задаётся формулой с известными коэффициентами TRUE_BETA.
Если обучение на сгенерированных данных восстанавливает эти коэффициенты, конвейер «данные → модель»
работает правильно. Скоркарта обучается только на наблюдаемых признаках, которые видит движок решений.

Калибровка:
- целевой показатель — годовая частота дефолтов новых кредитов (поток), ≈ 5–6%. Доля просроченной
  задолженности портфеля по данным ЦБ (МСП 3,94%, ИП 5,9% на 01.09.2026, research/01 §E.1) — это запас,
  а не поток: она занижена ростом портфеля и списаниями и завышена долгим нахождением долгов в просрочке.
  Поэтому мы используем её только как порядок величины. Ранжирование модели (Gini) от этого уровня не зависит,
  а пороги политики заданы в PD и пересчитываются после калибровки на истории выдач банка (ml/report.md);
- поток на обслуживание долга = оборот × CFADS_MARGIN по отрасли: рентабельность продаж ФНС 2025
  (ind2025.xlsx, research/01 §A.6) + амортизация (наша оценка). Те же значения — в движке решений.
"""

from __future__ import annotations

import numpy as np
import pandas as pd

SEED = 20261020

INDUSTRIES = ("horeca", "logistics", "construction", "retail", "manufacturing")
INDUSTRY_SHARE = (0.18, 0.14, 0.16, 0.32, 0.20)

# Рентабельность продаж ФНС 2025 + амортизация. Транспорт: ФНС не публикует, взяли 10% + 15% амортизации парка.
CFADS_MARGIN = {
    "horeca": 0.135,  # 10,5% + 3%
    "logistics": 0.25,  # 10% + 15%
    "construction": 0.113,  # 9,3% + 2%
    "retail": 0.056,  # 4,6% + 1%
    "manufacturing": 0.174,  # 13,4% + 4%
}
TURNOVER_SCALE = {"horeca": 1.0, "logistics": 2.0, "construction": 1.5, "retail": 0.8, "manufacturing": 3.0}
CV_BASE = {"horeca": 0.12, "logistics": 0.10, "construction": 0.24, "retail": 0.12, "manufacturing": 0.09}

# «Истина», которую должна восстановить модель: логит вероятности дефолта за 12 месяцев.
TRUE_BETA = {
    "intercept": -3.7,
    "age_log": 0.55,  # × ln(12 / срок бизнеса): молодой бизнес рискованнее
    "overdue": 0.75,  # × число просрочек 30+ за год
    "dscr_log": 0.90,  # × ln(1,25 / DSCR): чем хуже покрытие платежей потоком, тем выше риск
    "cv": 2.50,  # × коэффициент вариации оборота
    "growth": -1.20,  # × рост выручки (обрезан −50%…+60%)
    "growth_missing": 0.35,  # нет годовой отчётности
    "inquiries": 0.22,  # × запросы в БКИ за 30 дней («кредитный голод»)
    "mass_address": 0.80,  # адрес массовой регистрации
    "no_history": 0.35,  # нет кредитной истории
}
UNOBSERVED_SD = 0.3  # необъяснимая признаками часть риска (не зависит от признаков)


def annuity(amount: np.ndarray, rate: float, months: np.ndarray) -> np.ndarray:
    r = rate / 12
    return amount * r / (1 - (1 + r) ** (-months))


def true_design(df: pd.DataFrame, dscr_column: str) -> pd.DataFrame:
    """Признаки в той функциональной форме, в которой они входят в истинный логит."""
    growth = df["revenue_growth"].clip(-0.5, 0.6).fillna(0.0)
    return pd.DataFrame(
        {
            "age_log": np.log(12 / df["business_age_months"].clip(lower=3)),
            "overdue": df["overdue_30_12m"],
            "dscr_log": np.log(1.25 / df[dscr_column].clip(0.2, 6.0)),
            "cv": df["turnover_cv"],
            "growth": growth,
            "growth_missing": df["revenue_growth"].isna().astype(float),
            "inquiries": df["inquiries_30d"],
            "mass_address": df["mass_address"],
            "no_history": 1.0 - df["has_credit_history"],
        }
    )


def generate(n: int = 40_000, seed: int = SEED) -> pd.DataFrame:
    rng = np.random.default_rng(seed)
    industry = rng.choice(INDUSTRIES, size=n, p=INDUSTRY_SHARE)
    cohort = rng.integers(0, 24, size=n)  # месяц выдачи: 0..17 — обучение, 18..23 — проверка «вне времени»

    age = np.clip(np.exp(rng.normal(np.log(40), 0.9, n)), 3, 300).astype(int)
    has_history = rng.random(n) < 1 / (1 + np.exp(-(-0.5 + 0.03 * age)))
    overdue = np.where(has_history, rng.poisson(0.15, n), 0)

    scale = np.array([TURNOVER_SCALE[i] for i in industry])
    turnover = np.clip(np.exp(rng.normal(np.log(2_500_000), 0.9, n)) * scale, 150_000, 80_000_000)
    # Небольшой дрейф: в поздних когортах выручка чуть нестабильнее — проверяем устойчивость модели и PSI
    cv = np.clip(np.array([CV_BASE[i] for i in industry]) + rng.gamma(2.0, 0.03, n) + 0.002 * cohort, 0.03, 0.8)

    growth = rng.normal(0.07, 0.18, n)
    no_statements = rng.random(n) < np.where(age < 15, 0.6, 0.05)
    growth = np.where(no_statements, np.nan, growth)

    inquiries = rng.poisson(1.0, n) + np.where(rng.random(n) < 0.1, rng.poisson(2.5, n), 0)
    mass_address = (rng.random(n) < 0.05).astype(int)

    existing = np.where(has_history, rng.beta(2, 14, n) * turnover, 0.0)
    term = rng.choice([12, 24, 36, 60], size=n, p=[0.3, 0.3, 0.25, 0.15])
    amount = np.clip(turnover * np.exp(rng.normal(np.log(0.7), 0.7, n)), 100_000, 150_000_000)
    new_payment = annuity(amount, 0.2, term)

    norm_margin = np.array([CFADS_MARGIN[i] for i in industry])
    true_margin = norm_margin * np.exp(rng.normal(0, 0.3, n))  # у конкретной компании маржа отличается от отраслевой
    debt_service = existing + new_payment
    df = pd.DataFrame(
        {
            "cohort": cohort,
            "industry": industry,
            "business_age_months": age,
            "overdue_30_12m": overdue,
            "has_credit_history": has_history.astype(int),
            "monthly_turnover": turnover.round(-3),
            "turnover_cv": cv.round(3),
            "revenue_growth": np.round(growth, 3),
            "inquiries_30d": inquiries,
            "mass_address": mass_address,
            "existing_payments": existing.round(-2),
            "amount": amount.round(-5),
            "term_months": term,
            # Наблюдаемый DSCR считается так же, как в движке: по отраслевой марже
            "dscr": np.clip(turnover * norm_margin / debt_service, 0.05, 20).round(3),
            "dscr_true": np.clip(turnover * true_margin / debt_service, 0.05, 20),
        }
    )

    x = true_design(df, "dscr_true")
    logit = TRUE_BETA["intercept"] + sum(TRUE_BETA[c] * x[c] for c in x.columns) + rng.normal(0, UNOBSERVED_SD, n)
    df["pd_true"] = 1 / (1 + np.exp(-logit))
    df["default"] = (rng.random(n) < df["pd_true"]).astype(int)
    return df


if __name__ == "__main__":
    data = generate()
    print(data.describe().T.round(3).to_string())
    print(f"\nДоля дефолтов: {data['default'].mean():.2%}")
