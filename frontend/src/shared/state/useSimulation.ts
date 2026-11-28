import { useEffect, useState } from 'react';
import { ApiError, api } from '../api/client';
import type { Decision, Pledge, ProductId } from '../domain/types';

export interface SimulationRequest {
  productId: ProductId;
  amount: number;
  termMonths: number;
  collateral: boolean;
  umbrella: boolean;
  pledge?: Pledge;
}

/**
 * Расчёт калькулятора и формы заявки — один и тот же ответ сервера: тот же движок, что у конвейера.
 * Пока идёт пересчёт, отдаём прошлый ответ (fresh = false); ответ на устаревшие параметры отбрасываем.
 */
export function useSimulation(inn: string, r: SimulationRequest, enabled = true) {
  const [remote, setRemote] = useState<{ key: string; inn: string; productId: ProductId; decision: Decision } | null>(null);
  const [offline, setOffline] = useState(false);
  // Сервер не принял параметры (422: например, сумма или срок вне границ продукта) — показываем его объяснение
  const [refusal, setRefusal] = useState<{ key: string; detail: string } | null>(null);
  const key = `${inn}|${r.productId}|${r.amount}|${r.termMonths}|${r.collateral}|${r.umbrella}|${r.pledge?.type}|${r.pledge?.value}`;
  useEffect(() => {
    if (!enabled) return;
    let alive = true;
    const t = window.setTimeout(() => {
      api
        .simulate(inn, r)
        .then((d) => {
          if (!alive) return;
          setRemote({ key, inn, productId: r.productId, decision: d });
          setOffline(false);
          setRefusal(null);
        })
        .catch((e: unknown) => {
          if (!alive) return;
          if (e instanceof ApiError && e.status === 422) setRefusal({ key, detail: e.message });
          else setOffline(true);
        });
    }, 250);
    return () => {
      alive = false;
      window.clearTimeout(t);
    };
    // Все параметры запроса — в ключе
  }, [key, enabled]);
  return {
    decision: remote?.inn === inn && remote.productId === r.productId ? remote.decision : undefined,
    /** К какому продукту относится показанный расчёт */
    decisionProduct: remote?.productId,
    fresh: remote?.key === key,
    offline,
    rejected: refusal?.key === key ? refusal.detail.replace(/\.?$/, '.') : null,
  };
}
