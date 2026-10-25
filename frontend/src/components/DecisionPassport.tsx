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

const RELIABILITY: Record<Decision['riskClass'], string> = { A: 'высокая', B: 'хорошая', C: 'средняя', D: 'низкая' };

/** Класс риска простыми словами — клиенту не показываем PD и грейд модели, они остаются в бэк-офисе */
export function reliability(decision: Decision): string {
  return RELIABILITY[decision.riskClass];
}

/** Запас потока на платежи простыми словами */
export function paymentCushion(decision: Decision): string {
  if (decision.dscr >= 2) return `денег хватает с большим запасом (×${ratio(decision.dscr)})`;
  if (decision.dscr >= 1.25) return `денег хватает с запасом (×${ratio(decision.dscr)})`;
  if (decision.dscr >= 1) return 'денег хватает впритык';
  return 'денег на все платежи не хватает';
}

/** Как банк оценил бизнес — для клиента: надёжность, запас на платежи и сколько можно взять */
export function RiskStats({ decision }: { decision: Decision }) {
  if (!decision.modelVersion) return null;
  const more = decision.offer && decision.maxAmountByDscr > decision.offer.amount;
  return (
    <div className="risk-stats">
      <span title="Оценка по сроку бизнеса, кредитной истории, оборотам и динамике выручки">
        <span className="label">Надёжность бизнеса</span>
        <b>{reliability(decision)}</b>
      </span>
      <span title="Во сколько раз денежный поток бизнеса покрывает все платежи по кредитам, включая новый. Банку нужно от 1,25">
        <span className="label">{decision.outcome === 'COUNTER_OFFER' ? 'Запас на платежи по предложению банка' : 'Запас на платежи'}</span>
        <b className={decision.dscr < 1.25 ? 'warn' : undefined}>×{ratio(decision.dscr)}</b>
      </span>
      {more && (
        <span title="Сколько бизнес может обслуживать на этот срок с запасом">
          <span className="label">Можно взять до</span>
          <b>{formatRubShort(decision.maxAmountByDscr)}</b>
        </span>
      )}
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
                {formatPercent(a.offer.rate)} · {a.offer.revolving ? 'проценты только за дни в минусе' : `платёж ${formatRub(a.offer.monthlyPayment)}/мес.`} · запас на платежи ×{ratio(a.dscr)}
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
          {decision.lgd !== undefined && decision.lgd > 0 && <span className="chip">LGD {formatPercent(decision.lgd)}</span>}
          {decision.expectedLoss !== undefined && decision.expectedLoss > 0 && <span className="chip">EL {formatPercent(decision.expectedLoss)}</span>}
          {decision.requested && (
            <span className="chip">
              Запрошено: {formatRubShort(decision.requested.amount)} · PD {formatPercent(decision.requested.pd)} · DSCR {ratio(decision.requested.dscr)}
            </span>
          )}
          {decision.modelVersion && <span className="chip">{decision.modelVersion}</span>}
          <span className="chip">{decision.policyVersion}</span>
          <span className="chip">Решение: {decision.decidedBy === 'auto' ? 'автоматически' : 'андеррайтер'}</span>
        </div>
      )}
    </div>
  );
}
