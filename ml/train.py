"""Обучение скоркарты WoE + логистическая регрессия и выгрузка её в движок решений.

Запуск:  python ml/train.py
Результат:
  backend/src/AlfaVovremya.Domain/Scoring/scorecard.json — бины, баллы и шкала; движок .NET читает этот файл
  ml/report.md — метрики: Gini/KS на обучении и «вне времени», устойчивость по кварталам, PSI, калибровка,
                 восстановление заложенных коэффициентов генератора

Схема — research/02 §A.2: монотонный WoE-биннинг → логрегрессия → шкала баллов PDO.
"""

from __future__ import annotations

import json
from dataclasses import dataclass
from pathlib import Path

import numpy as np
import pandas as pd
from sklearn.linear_model import LogisticRegression
from sklearn.metrics import roc_auc_score

from binning import FeatureBinning, fit_feature
from generator import CFADS_MARGIN, SEED, TRUE_BETA, generate, true_design

ROOT = Path(__file__).resolve().parent.parent
ARTIFACT = ROOT / "backend/src/AlfaVovremya.Domain/Scoring/scorecard.json"
REPORT = ROOT / "ml/report.md"

VERSION = "scorecard-2026.10-woe-lr"
BASE_SCORE, BASE_ODDS, PDO = 600, 20, 40  # 600 баллов = шансы 20:1 (PD ≈ 4,8%), +40 баллов = шансы ×2
GRADES = (("A", 0.02), ("B", 0.04), ("C", 0.08), ("D", 1.0))
OOT_FROM = 18  # когорты 18..23 — проверка «вне времени»


@dataclass(frozen=True)
class Feature:
    name: str
    title: str
    unit: str  # months | ratio | percent | count | flag
    candidates: list[float]
    max_bins: int = 5
    min_share: float = 0.05


FEATURES = [
    Feature("business_age_months", "Срок бизнеса", "months", [6, 9, 12, 18, 24, 36, 60, 120]),
    # Нет кредитной истории → значение пустое и получает свои баллы (категория «нет КИ», thin-file),
    # а не баллы бина «0 просрочек». «2 и больше» — отдельный бин: хвост калибруется отдельно от «1»
    Feature("overdue_30_12m", "Просрочки 30+ за год", "count", [1, 2], 3, 0.004),
    Feature("dscr", "Покрытие платежей потоком (DSCR)", "ratio", [0.8, 1.0, 1.25, 1.5, 2.0, 3.0]),
    Feature("turnover_cv", "Колебания оборота", "percent", [0.12, 0.15, 0.2, 0.25, 0.3, 0.4]),
    Feature("revenue_growth", "Динамика выручки", "percent", [-0.1, 0.0, 0.05, 0.1, 0.2, 0.3]),
    Feature("inquiries_30d", "Запросы в БКИ за 30 дней", "count", [1, 2, 3, 4, 6]),
    Feature("mass_address", "Адрес массовой регистрации", "flag", [0.5], 2, 0.01),
]
# Отдельный признак has_credit_history не используем: после учёта DSCR его знак противоречит экономике
# (у кого есть история, у того есть и платежи по долгам — их уже учитывает DSCR). Отсутствие истории
# кодируется пустым значением overdue_30_12m — см. observed().


def gini(y, p) -> float:
    return 2 * roc_auc_score(y, p) - 1


def ks(y, p) -> float:
    order = np.argsort(p)
    y = np.asarray(y)[order]
    cum_bad = np.cumsum(y) / y.sum()
    cum_good = np.cumsum(1 - y) / (1 - y).sum()
    return float(np.max(np.abs(cum_bad - cum_good)))


def psi(expected: np.ndarray, actual: np.ndarray, buckets: int = 10) -> float:
    edges = np.unique(np.quantile(expected, np.linspace(0, 1, buckets + 1)))
    edges[0], edges[-1] = -np.inf, np.inf
    e = np.histogram(expected, edges)[0] / len(expected) + 1e-6
    a = np.histogram(actual, edges)[0] / len(actual) + 1e-6
    return float(np.sum((a - e) * np.log(a / e)))


def label(feature: Feature, lower: float | None, upper: float | None) -> str:
    def fmt(v: float) -> str:
        if feature.unit == "percent":
            return f"{v * 100:+.0f}%".replace("+0%", "0%") if feature.name == "revenue_growth" else f"{v * 100:.0f}%"
        if feature.unit == "ratio":
            return f"{v:.2f}".rstrip("0").rstrip(".").replace(".", ",")
        return f"{v:.0f}"

    if feature.unit == "flag":
        return "да" if lower is not None else "нет"
    if feature.unit == "count":
        lo = 0 if lower is None else int(lower)
        if upper is None:
            return f"{lo} и больше"
        hi = int(upper) - 1
        return f"{lo}" if hi == lo else f"{lo}–{hi}"
    suffix = " мес." if feature.unit == "months" else ""
    if lower is None:
        return f"< {fmt(upper)}{suffix}"
    if upper is None:
        return f"≥ {fmt(lower)}{suffix}"
    return f"{fmt(lower)} – {fmt(upper)}{suffix}"


def observed(df: pd.DataFrame) -> pd.DataFrame:
    """Признаки так, как их видит движок: без кредитной истории число просрочек неизвестно (а не ноль)."""
    out = df.copy()
    out["overdue_30_12m"] = df["overdue_30_12m"].where(df["has_credit_history"] == 1)
    return out


GOLDEN = ROOT / "ml/golden_cases.json"


def main() -> None:
    data = observed(generate())
    train, oot = data[data.cohort < OOT_FROM], data[data.cohort >= OOT_FROM]

    binnings: dict[str, FeatureBinning] = {
        f.name: fit_feature(f.name, train[f.name], train["default"], candidates=f.candidates, max_bins=f.max_bins, min_share=f.min_share)
        for f in FEATURES
    }

    # «Нет кредитной истории» оцениваем внутри регрессии отдельным индикатором, а не одномерным WoE:
    # у клиентов без истории нет платежей по долгам и выше DSCR, и одномерный WoE посчитал бы это дважды
    no_history_feature = "overdue_30_12m"
    binnings[no_history_feature].missing = None

    def woe_matrix(df: pd.DataFrame) -> np.ndarray:
        columns = [binnings[f.name].transform(df[f.name]) for f in FEATURES]
        columns.append(df[no_history_feature].isna().to_numpy(dtype=float))
        return np.column_stack(columns)

    model = LogisticRegression(C=1e6, max_iter=1000).fit(woe_matrix(train), train["default"])
    beta0, betas = float(model.intercept_[0]), model.coef_[0][: len(FEATURES)]
    beta_no_history = float(model.coef_[0][len(FEATURES)])
    wrong_sign = [f.name for f, b in zip(FEATURES, betas) if b > 0]
    if wrong_sign:
        raise SystemExit(f"Признаки с обратным знаком коэффициента, пересмотрите биннинг: {wrong_sign}")

    factor = PDO / np.log(2)
    offset = BASE_SCORE - factor * np.log(BASE_ODDS)
    base_points = int(round(offset - factor * beta0))

    features_json = []
    for f, b in zip(FEATURES, betas):
        fb = binnings[f.name]
        bins_json, lower = [], None
        for bin_ in fb.bins:
            bins_json.append(
                {
                    "upper": bin_.upper,
                    "points": int(round(-b * bin_.woe * factor)),
                    "label": label(f, lower, bin_.upper),
                    "woe": round(bin_.woe, 4),
                    "share": round(bin_.count / len(train), 4),
                    "badRate": round(bin_.bad / max(bin_.count, 1), 4),
                }
            )
            lower = bin_.upper
        entry = {"name": f.name, "title": f.title, "iv": round(fb.iv, 4), "coefficient": round(float(b), 4), "bins": bins_json}
        if fb.missing:
            entry["missingPoints"] = int(round(-b * fb.missing.woe * factor))
        if f.name == no_history_feature:
            # Консервативно: без истории — не больше баллов, чем у клиента с чистой историей
            entry["missingPoints"] = min(int(round(-beta_no_history * factor)), bins_json[0]["points"])
            entry["missingLabel"] = "нет кредитной истории"
            entry["missingCoefficient"] = round(beta_no_history, 4)
        features_json.append(entry)

    def score(df: pd.DataFrame) -> np.ndarray:
        total = np.full(len(df), base_points, dtype=float)
        for f, entry in zip(FEATURES, features_json):
            values = df[f.name].to_numpy(dtype=float)
            pts = np.empty(len(df))
            for i, v in enumerate(values):
                if np.isnan(v):
                    pts[i] = entry.get("missingPoints", 0)
                else:
                    pts[i] = next(b["points"] for b in entry["bins"] if b["upper"] is None or v < b["upper"])
            total += pts
        return total

    def pd_from(score_values: np.ndarray) -> np.ndarray:
        return 1 / (1 + np.exp((score_values - offset) / factor))

    s_train, s_oot = score(train), score(oot)
    pd_train, pd_oot = pd_from(s_train), pd_from(s_oot)

    metrics = {
        "trainSize": len(train),
        "ootSize": len(oot),
        "defaultRateTrain": round(float(train["default"].mean()), 4),
        "defaultRateOot": round(float(oot["default"].mean()), 4),
        "giniTrain": round(gini(train["default"], pd_train), 4),
        "giniOot": round(gini(oot["default"], pd_oot), 4),
        "ksOot": round(ks(oot["default"], pd_oot), 4),
        "psiScore": round(psi(s_train, s_oot), 4),
        "giniTrueModelOot": round(gini(oot["default"], oot["pd_true"]), 4),
    }

    # Устойчивость по кварталам: кварталы обучения (in-sample) и «вне времени» подписаны отдельно
    quarters = []
    for q, part in data.assign(score=score(data)).groupby(data.cohort // 3):
        sample = "вне времени" if part["cohort"].min() >= OOT_FROM else "обучение"
        quarters.append((int(q) + 1, sample, len(part), part["default"].mean(), gini(part["default"], -part["score"])))

    # Калибровка — только на выборке «вне времени»: на обучающей она совпадает по построению
    grades = []
    lower = 0.0
    oot_default = oot["default"].to_numpy()
    for name, upper in GRADES:
        mask = (pd_oot > lower) & (pd_oot <= upper)
        grades.append((name, lower, upper, int(mask.sum()), float(pd_oot[mask].mean()), float(oot_default[mask].mean())))
        lower = upper

    # Хвосты: просрочки 2+ и «нет кредитной истории» — прогноз против факта вне времени
    tails = []
    for title, mask in (
        ("Просрочек 30+ нет", (oot["overdue_30_12m"] == 0).to_numpy()),
        ("1 просрочка 30+", (oot["overdue_30_12m"] == 1).to_numpy()),
        ("2+ просрочки 30+", (oot["overdue_30_12m"] >= 2).to_numpy()),
        ("Нет кредитной истории", oot["overdue_30_12m"].isna().to_numpy()),
    ):
        tails.append((title, int(mask.sum()), float(pd_oot[mask].mean()), float(oot_default[mask].mean())))

    # Распределение баллов на обучении — эталон для мониторинга PSI в бэк-офисе
    edges = np.unique(np.quantile(s_train, np.linspace(0, 1, 11))[1:-1])
    shares = np.histogram(s_train, [-np.inf, *edges, np.inf])[0] / len(s_train)
    score_distribution = {"edges": [float(e) for e in edges], "shares": [round(float(v), 4) for v in shares]}

    # Эталонные случаи для теста совпадения Python ↔ .NET: признаки → балл и PD, как их считает обучение
    sample = oot.sample(300, random_state=SEED)
    golden = []
    for (_, row), sc, p in zip(sample.iterrows(), score(sample), pd_from(score(sample))):
        golden.append({
            "features": {f.name: (None if pd.isna(row[f.name]) else float(row[f.name])) for f in FEATURES},
            "score": int(sc),
            "pd": round(float(p), 6),
        })

    # Проверка генератора: логрегрессия на истинной форме признаков должна восстановить TRUE_BETA
    recovery = []
    raw = generate()
    for column in ("dscr_true", "dscr"):
        x = true_design(raw, column)
        fit = LogisticRegression(C=1e6, max_iter=2000).fit(x, raw["default"])
        recovery.append({"intercept": fit.intercept_[0], **dict(zip(x.columns, fit.coef_[0]))})

    artifact = {
        "version": VERSION,
        "trainedOn": f"синтетика ml/generator.py, seed {SEED}, {len(train)} заявок (когорты 0–{OOT_FROM - 1})",
        "scale": {"baseScore": BASE_SCORE, "baseOdds": BASE_ODDS, "pdo": PDO, "basePoints": base_points},
        "grades": [{"grade": g, "maxPd": p} for g, p in GRADES],
        "cfadsMargin": CFADS_MARGIN,
        "features": features_json,
        "metrics": metrics,
        "scoreDistribution": score_distribution,
    }
    ARTIFACT.write_text(json.dumps(artifact, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    golden_json = json.dumps({"version": VERSION, "cases": golden}, ensure_ascii=False, indent=1) + "\n"
    GOLDEN.write_text(golden_json, encoding="utf-8")  # читает тест ScorecardParityTests (.NET)
    REPORT.write_text(render_report(features_json, metrics, quarters, grades, tails, recovery, base_points), encoding="utf-8")

    print(json.dumps(metrics, ensure_ascii=False, indent=2))
    print(f"Скоркарта → {ARTIFACT.relative_to(ROOT)}\nОтчёт → {REPORT.relative_to(ROOT)}")


def render_report(features, metrics, quarters, grades, tails, recovery, base_points) -> str:
    pct = lambda v: f"{v * 100:.1f}%".replace(".", ",")
    num = lambda v, d=2: f"{v:.{d}f}".replace(".", ",")
    lines = [
        "# Скоркарта PD: обучение и проверка",
        "",
        "> Файл генерируется `python ml/train.py`. Не править руками.",
        "",
        f"Версия **{VERSION}**. Метод — монотонный WoE-биннинг + логистическая регрессия, шкала: "
        f"{BASE_SCORE} баллов = шансы {BASE_ODDS}:1, +{PDO} баллов = шансы ×2. "
        "Данные — структурный генератор `ml/generator.py` с заданными «истинными» зависимостями.",
        "",
        "## Качество",
        "",
        "| Метрика | Значение |",
        "|---|---|",
        f"| Заявок: обучение / вне времени | {metrics['trainSize']:,} / {metrics['ootSize']:,} |".replace(",", " "),
        f"| Доля дефолтов: обучение / вне времени | {pct(metrics['defaultRateTrain'])} / {pct(metrics['defaultRateOot'])} |",
        f"| Gini: обучение | {num(metrics['giniTrain'], 3)} |",
        f"| **Gini: вне времени (когорты 18–23)** | **{num(metrics['giniOot'], 3)}** |",
        f"| KS: вне времени | {num(metrics['ksOot'], 3)} |",
        f"| PSI баллов: обучение → вне времени | {num(metrics['psiScore'], 3)} (< 0,1 — стабильно) |",
        f"| Потолок: Gini истинной модели генератора | {num(metrics['giniTrueModelOot'], 3)} |",
        "",
        "Потолок меньше 1, потому что в генераторе есть необъяснимая признаками часть риска и маржа компании "
        "отличается от отраслевой. Скоркарта на наблюдаемых признаках близка к потолку.",
        "",
        "## Устойчивость по кварталам выдачи",
        "",
        "Кварталы Q1–Q6 — обучающая выборка (оценка in-sample, оптимистична), Q7–Q8 — проверка «вне времени».",
        "",
        "| Квартал | Выборка | Заявок | Доля дефолтов | Gini |",
        "|---|---|---|---|---|",
        *[f"| Q{q} | {smp} | {n} | {pct(dr)} | {num(g, 3)} |" for q, smp, n, dr, g in quarters],
        "",
        "## Калибровка по грейдам (вне времени)",
        "",
        "Считается только на выборке «вне времени»: на обучающей логрегрессия калибрована по построению.",
        "",
        "| Грейд | PD | Заявок | Средний прогноз PD | Факт дефолтов |",
        "|---|---|---|---|---|",
        *[f"| {g} | {pct(lo)} – {pct(hi)} | {n} | {pct(p)} | {pct(dr)} |" for g, lo, hi, n, p, dr in grades],
        "",
        "## Хвосты: просрочки и клиенты без кредитной истории (вне времени)",
        "",
        "| Группа | Заявок | Средний прогноз PD | Факт дефолтов |",
        "|---|---|---|---|",
        *[f"| {t} | {n} | {pct(p)} | {pct(dr)} |" for t, n, p, dr in tails],
        "",
        "## Восстановление заложенных коэффициентов",
        "",
        "Логрегрессия на истинной форме признаков (без биннинга). Если генератор и обучение корректны, "
        "коэффициенты совпадают с заложенными с точностью до шума. С наблюдаемым DSCR (по отраслевой марже) "
        "коэффициент при DSCR ослабевает — это ошибка измерения, которую в продакшене снимет разбор выписки.",
        "",
        "| Параметр | Заложено | Восстановлено (истинный DSCR) | Восстановлено (наблюдаемый DSCR) |",
        "|---|---|---|---|",
        *[
            f"| `{k}` | {num(v)} | {num(recovery[0][k])} | {num(recovery[1][k])} |"
            for k, v in TRUE_BETA.items()
        ],
        "",
        "## Скоркарта",
        "",
        "Отдельный признак «есть кредитная история» не используется: после учёта DSCR его коэффициент получает "
        "обратный знак (у кого есть история, у того есть и платежи по долгам, а их уже учитывает DSCR). "
        "Отсутствие истории закодировано категорией «нет данных» у признака просрочек: клиент без истории "
        "получает свои баллы, а не баллы «просрочек нет».",
        "",
        f"Базовые баллы: **{base_points}**. Балл заявки = базовые + сумма баллов по признакам. "
        "PD = 1 / (1 + exp((балл − смещение) / фактор)).",
        "",
    ]
    for f in features:
        lines += [f"### {f['title']} (`{f['name']}`), IV = {num(f['iv'], 3)}", "", "| Бин | Баллы | Доля | Дефолтов |", "|---|---|---|---|"]
        lines += [f"| {b['label']} | {b['points']:+d} | {pct(b['share'])} | {pct(b['badRate'])} |" for b in f["bins"]]
        if "missingPoints" in f:
            lines.append(f"| {f.get('missingLabel', 'нет данных')} | {f['missingPoints']:+d} | — | — |")
        lines.append("")
    return "\n".join(lines)


if __name__ == "__main__":
    main()
