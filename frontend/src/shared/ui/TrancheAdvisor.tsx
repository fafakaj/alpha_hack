import { requestId } from '../api/requestId';
import { LimitedInput } from './LimitHint';
import { Button } from '@alfalab/core-components/button';
import { useEffect, useRef, useState } from 'react';
import { loansApi, type PlannedTranche, type TrancheAdvice } from '../api/loans';
import { formatRub, formatRubShort } from '../domain/money';
import type { ProductId } from '../domain/types';

const TITLE: Record<TrancheAdvice['advice'], string> = {
  PARTS: 'Выгоднее частями',
  SINGLE: 'Лучше одной суммой',
  EITHER: 'Можно и так, и так',
};

export const canSplit = (product: ProductId) => product === 'growth' || product === 'secured';

/** Совет сервера «частями или одной суммой»: одни и те же числа в калькуляторе, заявке и у аналитика */
export function useTrancheAdvice(inn: string, product: ProductId, amount: number, termMonths: number, purpose: string, rate: number | undefined, plan: PlannedTranche[] | null, needAllNow = false, fetchAdvice = loansApi.trancheAdvice) {
  const [state, setState] = useState<{ key: string; advice?: TrancheAdvice; error?: string } | null>(null);
  const key = JSON.stringify([inn, product, amount, termMonths, purpose, rate, plan, needAllNow]);
  const enabled = canSplit(product) && amount > 0 && termMonths > 0;
  useEffect(() => {
    if (!enabled) return;
    let alive = true;
    const timer = window.setTimeout(() => {
      fetchAdvice(inn, { product: product.toUpperCase(), amount, termMonths, purpose, rate, plan: plan ?? undefined, needAllNow })
        .then((advice) => alive && setState({ key, advice }))
        .catch((e: Error) => alive && setState({ key, error: e.message }));
    }, 300);
    return () => {
      alive = false;
      window.clearTimeout(timer);
    };
  }, [key, enabled, fetchAdvice]);
  const fresh = enabled && state?.key === key;
  return { advice: fresh ? state?.advice : undefined, error: fresh ? state?.error : undefined, fresh };
}

export function TrancheAdviceCard({ advice, inn, recordImpression = loansApi.recordTrancheImpression }: {
  advice: TrancheAdvice;
  inn: string;
  recordImpression?: (inn: string, impressionId: string) => Promise<void>;
}) {
  const card = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!card.current) return;
    const impressionId = requestId();
    let pending = false;
    let retry: number | undefined;
    let active = true;
    let attempts = 0;
    const record = () => {
      if (pending || !active) return;
      pending = true;
      attempts++;
      recordImpression(inn, impressionId).then(() => observer.disconnect()).catch(() => {
        pending = false;
        if (active && attempts < 2) retry = window.setTimeout(record, 1000);
      });
    };
    const observer = new IntersectionObserver(entries => {
      if (entries.some(entry => entry.isIntersecting)) record();
    });
    observer.observe(card.current);
    return () => {
      active = false;
      observer.disconnect();
      window.clearTimeout(retry);
    };
  }, [advice, inn, recordImpression]);
  return (
    <div ref={card} className="tranche-advice" aria-live="polite">
      <b>
        {TITLE[advice.advice]}
        {advice.isExample && advice.plan.length > 0 ? ' · пример плана' : ''}
      </b>
      {advice.plan.length > 0 && (
        <dl className="loan-list">
          <div>
            <dt>Проценты одной суммой</dt>
            <dd>{formatRub(advice.interestSingle)}</dd>
          </div>
          <div>
            <dt>Проценты частями</dt>
            <dd>{formatRub(advice.interestParts)}</dd>
          </div>
          <div>
            <dt>Плата за невыбранное</dt>
            <dd>{formatRub(advice.undrawnFee)}</dd>
          </div>
          <div>
            <dt>Выгода частями</dt>
            <dd>{formatRub(advice.benefit)}</dd>
          </div>
        </dl>
      )}
      <ul className="small muted">
        {advice.reasons.map((r) => (
          <li key={r}>{r}</li>
        ))}
      </ul>
    </div>
  );
}

/** План траншей в заявке: клиент сам вводит этапы, система дат не придумывает */
export function TranchePlanEditor({ plan, onChange, amount, purpose, locked }: { locked?: number[]; plan: PlannedTranche[]; onChange: (plan: PlannedTranche[]) => void; amount: number; purpose: string }) {
  const set = (no: number, patch: Partial<PlannedTranche>) => onChange(plan.map((t) => (t.no === no ? { ...t, ...patch } : t)));
  return (
    <div className="tranche-plan">
      {plan.map((t) => (
        <fieldset key={t.no} disabled={locked?.includes(t.no)}>
          <legend>Транш {t.no}</legend>
          <label className="loan-field">
            <span className="label">Сумма, ₽</span>
            <LimitedInput type="number" step={100_000} min={0} max={amount} format={formatRub} value={t.amount} onValue={(v) => set(t.no, { amount: Number(v) })} />
          </label>
          <label className="loan-field">
            <span className="label">Через, мес.</span>
            <LimitedInput type="number" min={t.no === 1 ? 0 : 1} max={12} format={(n) => `${n} мес.`} disabled={t.no === 1} value={t.month} onValue={(v) => set(t.no, { month: Number(v) })} />
          </label>
          <label className="loan-field">
            <span className="label">На что</span>
            <input value={t.purpose} maxLength={120} onChange={(e) => set(t.no, { purpose: e.target.value })} />
          </label>
          <label className="loan-field">
            <span className="label">Какой документ</span>
            <input value={t.document ?? ''} required maxLength={120} onChange={(e) => set(t.no, { document: e.target.value })} />
          </label>
        </fieldset>
      ))}
      <div className="row">
        {!locked && plan.length < 4 && (
          <Button
            view="secondary"
            size={40}
            onClick={() => {
              const rest = amount - plan.reduce((s, t) => s + t.amount, 0);
              onChange([...plan, { no: plan.length + 1, amount: Math.max(0, rest), month: 0, purpose, document: '' }]);
            }}
          >
            Добавить транш
          </Button>
        )}
        {!locked && plan.length > 2 && (
          <Button view="secondary" size={40} onClick={() => onChange(plan.slice(0, -1))}>
            Убрать последний
          </Button>
        )}
        <span className="small muted">
          Распределено {formatRubShort(plan.reduce((s, t) => s + t.amount, 0))} из {formatRubShort(amount)}
        </span>
      </div>
    </div>
  );
}
