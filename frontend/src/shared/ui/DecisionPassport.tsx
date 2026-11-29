import { overdraftCostLine } from './OverdraftCost';
import { paymentCoverage } from '../domain/calculator';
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

/** Класс риска простыми словами — считает сервер; PD и грейд модели клиенту не приходят, они остаются в бэк-офисе */
export function reliability(decision: Decision): string {
  return decision.reliability;
}

/** Запас потока на платежи простыми словами */
export function paymentCushion(decision: Decision): string {
  const coverage = paymentCoverage(decision);
  if (!coverage.sufficient) {
    if (coverage.reason?.code === 'DSCR_LOW' || decision.dscr < 1) return 'денег на все платежи не хватает';
    return 'платежи покрыты, но запас ниже минимума банка';
  }
  if (decision.dscr >= 2) return `денег хватает с большим запасом (×${ratio(decision.dscr)})`;
  return `денег хватает с запасом (×${ratio(decision.dscr)})`;
}

/** Как банк оценил бизнес — для клиента: надёжность, запас на платежи и сколько можно взять */
export function RiskStats({ decision }: { decision: Decision }) {
  if (!decision.modelVersion) return null;
  const coverage = paymentCoverage(decision);
  // Лимит политики (поток, оборот, максимум продукта), а не только расчёт по потоку
  const more = decision.offer && decision.limit > decision.offer.amount;
  return (
    <div className="risk-stats">
      <span title="Оценка по сроку бизнеса, кредитной истории, оборотам и динамике выручки">
        <span className="label">Надёжность бизнеса</span>
        <b>{reliability(decision)}</b>
      </span>
      <span title={`Во сколько раз денежный поток бизнеса покрывает все платежи по кредитам, включая новый. Банку нужно от ×${ratio(coverage.minimum)}`}>
        <span className="label">{decision.outcome === 'COUNTER_OFFER' ? 'Запас на платежи по запросу' : 'Запас на платежи'}</span>
        <b className={coverage.sufficient ? undefined : 'warn'}>×{ratio(decision.dscr)}</b>
      </span>
      {more && (
        <span title="Лимит по политике банка: меньшее из того, что бизнес может обслуживать на этот срок с запасом, лимита по обороту и максимума продукта">
          <span className="label">Можно взять до</span>
          <b>{formatRubShort(decision.limit)}</b>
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
      <p className="small muted" style={{ margin: '4px 0 0' }}>
        Оценка выше — для запрошенной суммы. Каждый вариант банк оценил заново, у него свой запас на платежи.
      </p>
      <ul className="alternatives">
        {decision.alternatives.map((a) => (
          <li key={a.title}>
            <div>
              <b>{a.title}</b>
              <div className="small muted">
                {formatPercent(a.offer.rate)} · {a.offer.revolving ? overdraftCostLine(a.offer.revolving) : `платёж ${formatRub(a.offer.monthlyPayment)}/мес.`} · запас на платежи ×{ratio(a.dscr)}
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

/**
 * Паспорт решения: главные факторы, стоп-факторы и план — человеческим языком.
 * У контроферты причины, PD и DSCR считаны для запрошенной суммы, а у каждого варианта — свои PD и DSCR.
 * После решения аналитика advice — его решение, а причины остаются от автоматической оценки.
 */
export function DecisionPassport({ decision, compact = false, showTech = false }: { decision: Decision; compact?: boolean; showTech?: boolean }) {
  const coverage = paymentCoverage(decision);
  const reasons = compact ? decision.reasons.filter((r) => r.points !== 0).slice(0, 5) : decision.reasons;
  if (compact && !showTech && !coverage.sufficient && coverage.reason && !reasons.includes(coverage.reason)) {
    reasons.splice(4, 1, coverage.reason);
  }
  const counter = decision.outcome === 'COUNTER_OFFER';
  const byUnderwriter = decision.decidedBy === 'underwriter';
  const reasonsTitle = byUnderwriter
    ? 'Что повлияло на автоматическую оценку'
    : counter
      ? 'Что повлияло на оценку запрошенной суммы'
      : 'Что повлияло на решение';
  const asked = counter ? ' по запросу' : '';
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
        <div className="label">{reasonsTitle}</div>
        <ul className="reasons" style={{ marginTop: 6 }}>
          {reasons.map((r) => {
            const isCoverage = !showTech && r === coverage.reason;
            const impact = isCoverage ? (coverage.sufficient ? 'positive' : 'negative') : r.impact;
            return (
              <li key={r.code}>
                <span className={`sign ${impact}`} aria-hidden="true">
                  {impact === 'positive' ? '+' : impact === 'negative' ? '−' : '✓'}
                </span>
                <span>
                  {impact === 'neutral' && <span className="sr-only">Учтено: </span>}
                  {r.text}
                  {isCoverage && !coverage.sufficient && `. Ниже минимума банка (×${ratio(coverage.minimum)}).`}
                  {isCoverage && !coverage.sufficient && decision.dscr === coverage.minimum && ' Показатель на экране округлён.'}
                </span>
                <span className="pts">{showTech && r.points !== 0 ? `${r.points > 0 ? '+' : ''}${r.points}` : ''}</span>
              </li>
            );
          })}
        </ul>
      </div>
      {/* Советы движка обращены к клиенту («Обычно это занимает…») — аналитику не показываем; его же решение — показываем */}
      {/* Аналитику — его решение по существу, без клиентских формулировок «примите и подпишите» */}
      {showTech && byUnderwriter && decision.offer && (
        <div>
          <div className="label">Решение аналитика</div>
          <p style={{ margin: '6px 0 0', fontSize: 14 }}>
            {decision.outcome === 'COUNTER_OFFER' ? 'Контроферта' : 'Одобрено'}: {formatRubShort(decision.offer.amount)} на {decision.offer.termMonths} мес. под{' '}
            {formatPercent(decision.offer.rate)}
          </p>
        </div>
      )}
      {decision.advice.length > 0 && (!showTech || (byUnderwriter && !decision.offer)) && (
        <div>
          <div className="label">{byUnderwriter ? 'Решение аналитика' : 'Что можно сделать'}</div>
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
          {decision.modelVersion && (
            <span className="chip">
              PD{asked} {formatPercent(decision.pd!)}
            </span>
          )}
          <span className="chip">Грейд {decision.riskClass}</span>
          {decision.modelVersion && (
            <span className="chip">
              DSCR{asked} {ratio(decision.dscr)}
            </span>
          )}
          {decision.offerDscr !== undefined && decision.offerPd !== undefined && decision.offer && (
            <span className="chip">
              Оферта {formatRubShort(decision.offer.amount)}: PD {formatPercent(decision.offerPd)}, DSCR {ratio(decision.offerDscr)}
            </span>
          )}
          {decision.limitReason && <span className="chip">Ограничивает: {decision.limitReason.text}</span>}
          {decision.modelVersion && <span className="chip">{decision.modelVersion}</span>}
          <span className="chip">{decision.policyVersion}</span>
          {/* Заявка у аналитика: конвейер только оценил её, решения ещё нет */}
          <span className="chip">
            {decision.decidedBy === 'underwriter' ? 'Решение: аналитик' : decision.outcome === 'MANUAL_REVIEW' ? 'Автоматическая оценка' : 'Решение: автоматически'}
          </span>
        </div>
      )}
      {showTech && decision.alternatives.length > 0 && (
        <div>
          <div className="label">Варианты: собственные PD и DSCR каждого</div>
          <div className="passport-alts" tabIndex={0} role="region" aria-label="Варианты: PD и DSCR">
            <table className="table small">
              <thead>
                <tr>
                  <th>Вариант</th>
                  <th className="num">Сумма</th>
                  <th className="num">Срок</th>
                  <th className="num">PD</th>
                  <th className="num">DSCR</th>
                </tr>
              </thead>
              <tbody>
                {decision.alternatives.map((a) => (
                  <tr key={a.title}>
                    <th scope="row">{a.title}</th>
                    <td className="num">{formatRubShort(a.offer.amount)}</td>
                    <td className="num">{a.offer.termMonths} мес.</td>
                    <td className="num">{formatPercent(a.pd!)}</td>
                    <td className="num">{ratio(a.dscr)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </div>
  );
}
