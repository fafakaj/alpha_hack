import type { Decision } from '../domain/types';

const OUTCOME_TITLE: Record<Decision['outcome'], string> = {
  APPROVED: 'Одобрено',
  COUNTER_OFFER: 'Можем предложить другие условия',
  MANUAL_REVIEW: 'Нужен взгляд кредитного аналитика',
  REJECTED: 'Сейчас не можем одобрить',
};

export function outcomeTitle(outcome: Decision['outcome']): string {
  return OUTCOME_TITLE[outcome];
}

/** Паспорт решения: главные факторы, стоп-факторы и план — человеческим языком */
export function DecisionPassport({ decision, compact = false, showTech = false }: { decision: Decision; compact?: boolean; showTech?: boolean }) {
  const reasons = compact ? decision.reasons.filter((r) => r.points !== 0).slice(0, 5) : decision.reasons;
  return (
    <div className="stack" style={{ gap: 14 }}>
      {decision.stopFactors.length > 0 && (
        <div>
          <div className="label">Стоп-факторы</div>
          <ul className="reasons" style={{ marginTop: 6 }}>
            {decision.stopFactors.map((s) => (
              <li key={s}>
                <span className="sign negative">!</span>
                <span>{s}</span>
                <span />
              </li>
            ))}
          </ul>
        </div>
      )}
      <div>
        <div className="label">Что повлияло на решение</div>
        <ul className="reasons" style={{ marginTop: 6 }}>
          {reasons.map((r) => (
            <li key={r.code}>
              <span className={`sign ${r.impact}`}>{r.impact === 'positive' ? '+' : r.impact === 'negative' ? '−' : '·'}</span>
              <span>{r.text}</span>
              <span className="pts">{showTech ? `${r.points > 0 ? '+' : ''}${r.points}` : ''}</span>
            </li>
          ))}
        </ul>
      </div>
      {decision.advice.length > 0 && (
        <div>
          <div className="label">Что можно сделать</div>
          <ul style={{ margin: '6px 0 0', paddingLeft: 18, fontSize: 14, lineHeight: 1.5 }}>
            {decision.advice.map((a) => (
              <li key={a}>{a}</li>
            ))}
          </ul>
        </div>
      )}
      {showTech && (
        <div className="chips">
          <span className="chip">Балл {decision.score}</span>
          <span className="chip">Класс риска {decision.riskClass}</span>
          <span className="chip">{decision.policyVersion}</span>
          <span className="chip">Решение: {decision.decidedBy === 'auto' ? 'автоматически' : 'андеррайтер'}</span>
        </div>
      )}
    </div>
  );
}
