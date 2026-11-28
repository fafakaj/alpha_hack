// Калькулятор: раскрывающийся разбор «почему лимит именно такой» — потолки суммы, лимит по срокам и кто решает.
// Все цифры — из ответа движка (decision.breakdown), здесь только подписи.
import { useId, useState } from 'react';
import { formatPercent, formatRubShort } from '../../shared/domain/money';
import type { CreditProduct, Decision, LimitCode } from '../../shared/domain/types';
import './limitexplainer.css';

const TITLE: Record<LimitCode, string> = {
  CASHFLOW: 'Поток бизнеса',
  TURNOVER: 'Оборот',
  COLLATERAL: 'Залог',
  CLIENT_LIMIT: 'Весь долг клиента',
  PRODUCT_MAX: 'Максимум продукта',
  RISK: 'Оценка риска',
};

/** Сумма не разрывается между строк */
const rub = (n: number) => formatRubShort(n).replace(/ /g, ' ');

export function LimitExplainer({ decision, product, term }: { decision: Decision; product: CreditProduct; term: number }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  const b = decision.breakdown;
  if (!b || decision.stopFactors.length > 0) return null;

  // Лимит ниже потолка — значит, на большей сумме не прошла оценка риска (PD выше порога продукта)
  const byRisk = decision.limitReason?.code === 'RISK' && decision.limit < b.cap;
  const tooSmall = (byRisk ? decision.limit : b.cap) < product.minAmount;
  const ladder = b.byTerm.length > 1 ? b.byTerm : [];
  const bestTerm = ladder.reduce<(typeof ladder)[number] | undefined>((best, t) => (!best || t.amount > best.amount ? t : best), undefined);
  const reviewUpTo = byRisk ? decision.limit : b.cap;

  return (
    <section className="calc-section limit-explainer">
      <button type="button" className="limit-explainer-toggle" aria-expanded={open} aria-controls={id} onClick={() => setOpen((v) => !v)}>
        <span>
          <b>Почему лимит именно такой</b>
          <small>
            {tooSmall
              ? `На ${term} мес. нет доступной суммы; минимум продукта — ${rub(product.minAmount)}`
              : `До ${rub(byRisk ? decision.limit : b.cap)} на ${term} мес. · ограничивает ${TITLE[byRisk ? 'RISK' : b.binding].toLowerCase()}`}
          </small>
        </span>
        <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true" className="limit-explainer-chevron">
          <path d="m6 9 6 6 6-6" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
        </svg>
      </button>

      {open && (
        <div className="card limit-explainer-body" id={id}>
          <h3>Расчётные ограничения суммы</h3>
          <p className="muted">
            Банк считает несколько потолков и даёт не больше наименьшего. Каждый защищает от своего риска: залог — от потерь, если бизнес не сможет
            платить, а поток — от того, что платить будет не из чего. Поэтому дорогой залог не поднимает сумму выше того, что выдерживает поток бизнеса.
          </p>
          <table className="limit-table">
            <thead>
              <tr>
                <th scope="col">Ограничение</th>
                <th scope="col">До</th>
                <th scope="col">Как считается</th>
              </tr>
            </thead>
            <tbody>
              {b.ceilings.map((c) => {
                const binding = !byRisk && c.code === b.binding;
                return (
                  <tr key={c.code} className={binding ? 'binding' : undefined}>
                    <th scope="row">
                      {TITLE[c.code]}
                      {binding && <em>ограничивает</em>}
                    </th>
                    <td>{rub(c.amount)}</td>
                    <td>{c.basis}</td>
                  </tr>
                );
              })}
              {byRisk && (
                <tr className="binding">
                  <th scope="row">
                    {TITLE.RISK}
                    <em>ограничивает</em>
                  </th>
                  <td>{rub(decision.limit)}</td>
                  <td>На большей сумме растёт долговая нагрузка, и вероятность дефолта по модели выходит выше порога продукта</td>
                </tr>
              )}
            </tbody>
          </table>
          <p className="limit-note">
            Стресс-ставка {formatPercent(b.stressRate)} — самая высокая ставка продукта при вашем обеспечении плюс 1 п. п. на рост ставок: банк
            проверяет, что платёж выдержит и плохой сценарий. Точная ставка указана в оферте.
          </p>

          {ladder.length > 0 && (
            <>
              <h3>Как сумма зависит от срока</h3>
              <p className="muted">
                Залог и оборот от срока не зависят, а платёж — зависит: чем длиннее срок, тем меньше платёж и тем большую сумму выдерживает поток.
                {bestTerm && bestTerm.termMonths !== term && bestTerm.amount > b.cap && bestTerm.amount >= product.minAmount
                  ? ` Самый большой лимит — на ${bestTerm.termMonths} мес.: до ${rub(bestTerm.amount)}.`
                  : ''}
              </p>
              <div className="limit-terms" role="list">
                {ladder.map((t) => (
                  <div key={t.termMonths} role="listitem" className={`${t.termMonths === term ? 'current' : ''}${t.amount < product.minAmount ? ' none' : ''}`}>
                    <span>{t.termMonths} мес.</span>
                    <b>{t.amount < product.minAmount ? 'нет' : rub(t.amount)}</b>
                  </div>
                ))}
              </div>
              <p className="limit-note">Это потолки по расчёту. На большой сумме модель риска может предложить меньше — точную сумму покажет расчёт выше.</p>
            </>
          )}

          <h3>Кто принимает решение</h3>
          <table className="limit-table limit-routes">
            <tbody>
              <tr className={b.autoLimit > 0 ? 'fast' : 'off'}>
                <th scope="row">
                  Автоматически — при прохождении проверок
                  <small>{product.decisionTime}</small>
                </th>
                <td>{b.autoLimit > 0 ? `до ${rub(b.autoLimit)}` : 'нет'}</td>
                <td>
                  {b.productAutoLimit === 0
                    ? `По продукту «${product.name}» каждую сделку смотрит аналитик: нужно проверить залог и его оценку.`
                    : `Лимит авторешения продукта — ${rub(b.productAutoLimit)} на клиента${b.ownExposure > 0 ? `, из них уже занято ${rub(b.ownExposure)} — ваши кредиты и заявки в банке` : ''}. `
                      + 'Движок решает сам, если ожидаемые потери в пределах аппетита продукта и решение не держится на залоге или поручительстве со слов клиента — их проверяет человек.'}
                  {b.productAutoLimit > 0 && b.autoLimit === 0 && ' Сейчас лимит авторешения исчерпан или меньше минимума продукта.'}
                </td>
              </tr>
              <tr className="review">
                <th scope="row">
                  Кредитный аналитик
                  <small>{product.reviewTime}</small>
                </th>
                <td>{tooSmall ? 'нет' : b.autoLimit > 0 && b.autoLimit < reviewUpTo ? `${rub(b.autoLimit)} – ${rub(reviewUpTo)}` : `до ${rub(reviewUpTo)}`}</td>
                <td>
                  Всё, что выше лимита авторешения, но в пределах потолка. Аналитик проверяет документы и может одобрить, предложить другие условия или
                  отказать.
                  {reviewUpTo + b.ownExposure >= b.twoSignaturesFrom && ` От ${rub(b.twoSignaturesFrom)} вместе с долгом в банке решение подписывают два аналитика.`}
                </td>
              </tr>
              <tr className="agent">
                <th scope="row">
                  Через агента
                  <small>по вашему доступу</small>
                </th>
                <td>те же границы</td>
                <td>
                  Агент-партнёр готовит и подаёт заявку от вашего имени — решает тот же движок или аналитик, лимиты те же. Агент видит ответ только на свою
                  сумму: ваш лимит ему не показываем.
                </td>
              </tr>
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
