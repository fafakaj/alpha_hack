import { formatRub } from '../domain/money';
import type { PlannedTranche, TrancheAdviceRecord } from '../api/loans';

export function AgentPlanSummary({plan,advice}:{plan?:PlannedTranche[];advice?:TrancheAdviceRecord}) {
  if (!plan?.length && !advice) return null;
  const recommendation={PARTS:'частями',SINGLE:'одной суммой',EITHER:'оба варианта допустимы'};
  const decision={APPLIED:'применён',CHANGED:'изменён',DECLINED:'отклонён'};
  return <section>
    <h3>План выдачи</h3>
    {plan?.length ? <ol>{plan.map(t=><li key={t.no}>
      {formatRub(t.amount)} · {t.month ? `через ${t.month} мес.` : 'при подписании'} · {t.purpose}. Документ: {t.document}.
    </li>)}</ol> : <p>Одной суммой.</p>}
    {advice && <p>Совет банка: {recommendation[advice.advice]}. Эффект выдачи частями: {formatRub(advice.benefit)}.
      {' '}Совет {decision[advice.choice]}.{advice.reason && ` Причина: ${advice.reason}`}</p>}
  </section>;
}
