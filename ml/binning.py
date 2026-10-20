"""Монотонный WoE-биннинг без внешних библиотек: квантильные кандидаты → слияние до монотонности → ограничения.

WoE = ln(доля «хороших» в бине / доля «плохих» в бине): больше — надёжнее. Монотонность нужна, чтобы
скоркарту можно было объяснить клиенту («чем дольше бизнес работает, тем лучше») и защитить на кредитном комитете.
"""

from __future__ import annotations

from dataclasses import dataclass, field

import numpy as np
import pandas as pd


@dataclass
class Bin:
    upper: float | None  # верхняя граница, не включается; None — до бесконечности
    count: int
    bad: int
    woe: float = 0.0
    iv: float = 0.0


@dataclass
class FeatureBinning:
    name: str
    bins: list[Bin]
    missing: Bin | None = None
    direction: int = 0  # +1: риск растёт с признаком, −1: падает
    iv: float = field(init=False, default=0.0)

    def transform(self, x: pd.Series) -> np.ndarray:
        out = np.empty(len(x))
        values = x.to_numpy(dtype=float)
        for i, v in enumerate(values):
            if np.isnan(v):
                out[i] = self.missing.woe if self.missing else 0.0
                continue
            out[i] = next(b.woe for b in self.bins if b.upper is None or v < b.upper)
        return out


def _stats(x: np.ndarray, y: np.ndarray, edges: list[float]) -> list[Bin]:
    bins, lower = [], -np.inf
    for upper in [*edges, None]:
        hi = np.inf if upper is None else upper
        mask = (x >= lower) & (x < hi)
        bins.append(Bin(upper, int(mask.sum()), int(y[mask].sum())))
        lower = hi
    return bins


def _woe(bins: list[Bin], total_good: int, total_bad: int) -> None:
    for b in bins:
        good = b.count - b.bad
        pg = (good + 0.5) / (total_good + 0.5)
        pb = (b.bad + 0.5) / (total_bad + 0.5)
        b.woe = float(np.log(pg / pb))
        b.iv = float((pg - pb) * b.woe)


def _rate(b: Bin) -> float:
    return b.bad / b.count if b.count else 0.0


def fit_feature(
    name: str,
    x: pd.Series,
    y: pd.Series,
    *,
    candidates: list[float] | None = None,
    max_bins: int = 5,
    min_share: float = 0.05,
    round_to: float | None = None,
) -> FeatureBinning:
    values, target = x.to_numpy(dtype=float), y.to_numpy(dtype=int)
    present = ~np.isnan(values)
    xv, yv = values[present], target[present]

    if candidates is None:
        qs = np.quantile(xv, np.linspace(0.05, 0.95, 19))
        if round_to:
            qs = np.round(qs / round_to) * round_to
        candidates = sorted(set(float(q) for q in qs if q > xv.min()))
    edges = list(candidates)

    direction = 1 if np.corrcoef(xv, yv)[0, 1] >= 0 else -1
    n = len(xv)

    def merge_at(i: int) -> None:  # сливаем бин i с бином i+1 — убираем границу edges[i]
        del edges[i]

    while True:
        bins = _stats(xv, yv, edges)
        rates = [_rate(b) for b in bins]
        # 1) монотонность доли «плохих»
        violation = next((i for i in range(len(bins) - 1) if (rates[i + 1] - rates[i]) * direction < 0), None)
        if violation is not None:
            merge_at(violation)
            continue
        # 2) слишком маленькие бины
        small = next((i for i, b in enumerate(bins) if b.count < min_share * n), None)
        if small is not None and len(bins) > 1:
            merge_at(small - 1 if small == len(bins) - 1 else small)
            continue
        # 3) не больше max_bins: сливаем соседей с самой близкой долей «плохих»
        if len(bins) > max_bins:
            gaps = [abs(rates[i + 1] - rates[i]) for i in range(len(bins) - 1)]
            merge_at(int(np.argmin(gaps)))
            continue
        break

    total_bad = int(target.sum())
    total_good = len(target) - total_bad
    _woe(bins, total_good, total_bad)
    result = FeatureBinning(name, bins, direction=direction)
    if (~present).any():
        miss = Bin(None, int((~present).sum()), int(target[~present].sum()))
        _woe([miss], total_good, total_bad)
        result.missing = miss
    result.iv = sum(b.iv for b in bins) + (result.missing.iv if result.missing else 0.0)
    return result
