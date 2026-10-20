import { formatPercent, formatRub, formatRubShort } from '../domain/money';
import type { Alternative, Decision } from '../domain/types';

const OUTCOME_TITLE: Record<Decision['outcome'], string> = {
  APPROVED: 'Одобрено',
  COUNTER_OFFER: 'Можем предложить другие условия',
  MANUAL_REVIEW: 'Нужен взгляд кредитного аналитика',
  REJECTED: 'Сейчас не можем одобрить',
};

export function outcomeTitle(outcome: Decision['outcome']): string {
  return OUTCOME_TITLE[outcome];
}

const ratio = (v: number) => v.toLocaleString('ru-RU', { maximumFractionDigits: 2 });

/** Риск простыми словами: вероятность дефолта по скоркарте и запас потока на платежи */
export function RiskStats({ decision }: { decision: Decision }) {
  if (!decision.modelVersion) return null;
  return (
    <div className="risk-stats">
      <span title="Вероятность, что за 12 месяцев возникнет просрочка 90+ дней — по обученной скоркарте">
        <span className="label">{decision.outcome === 'COUNTER_OFFER' ? 'Риск по запросу (PD)' : 'Риск (PD)'}</span>
        <b>
          {formatPercent(decision.pd)} · {decision.riskClass}
        </b>
      </span>
      <span title="Во сколько раз денежный поток бизнеса покрывает все платежи по кредитам, включая новый. Банку нужно от 1,25">
        <span className="label">{decision.outcome === 'COUNTER_OFFER' ? 'Покрытие по запросу' : 'Покрытие платежей'}</span>
        <b className={decision.dscr < 1.25 ? 'warn' : undefined}>×{ratio(decision.dscr)}</b>
      </span>
      <span title="Сколько бизнес может обслуживать на этот срок при покрытии не ниже порога">
        <span className="label">Потянет до</span>
        <b>{formatRubShort(decision.maxAmountByDscr)}</b>
      </span>
    </div>
  );
}

/** Варианты контрпредложения: каждый проходит и по покрытию платежей, и по риску */
export function Alternatives({ decision, onPick }: { decision: Decision; onPick?: (a: Alternative) => void }) {
  if (decision.alternatives.length === 0) return null;
  return (
    <div>
      <div className="label">Варианты, которые проходят по политике банка</div>
      <ul className="alternatives">
        {decision.alternatives.map((a) => (
          <li key={a.title}>
            <div>
              <b>{a.title}</b>
              <div className="small muted">
                {formatPercent(a.offer.rate)} · платёж {formatRub(a.offer.monthlyPayment)}/мес. · покрытие ×{ratio(a.dscr)}
              </div>
            </div>
            {onPick && (
              <button className="link-button" onClick={() => onPick(a)}>
                Выбрать
              </button>
            )}
          </li>
        ))}
      </ul>
    </div>
  );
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
          {decision.modelVersion && <span className="chip">PD {formatPercent(decision.pd)}</span>}
          <span className="chip">Грейд {decision.riskClass}</span>
          {decision.modelVersion && <span className="chip">DSCR {ratio(decision.dscr)}</span>}
          {decision.modelVersion && <span className="chip">{decision.modelVersion}</span>}
          <span className="chip">{decision.policyVersion}</span>
          <span className="chip">Решение: {decision.decidedBy === 'auto' ? 'автоматически' : 'андеррайтер'}</span>
        </div>
      )}
    </div>
  );
}
