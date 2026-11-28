import { formatRub } from '../domain/money';
import './agentDeal.css';

/** Чей кабинет: его сторона подсвечена, тексты — с его точки зрения. */
export type DealSide = 'client' | 'bank' | 'agent';

/** Агентский договор банка с агентом — как его отдаёт API (агенту и банку целиком, клиенту — номер и сторона). */
export interface AgentAgreement {
  number: string;
  signedOn: string;
  legalName: string;
  inn: string;
  ogrnip?: string;
  taxRegime?: 'USN_INCOME';
  taxRate?: number;
  vatExempt?: boolean;
  rate?: number;
  maxAmount?: number;
  payoutDay?: number;
}

const parties: Record<DealSide, string> = { client: 'Клиент', bank: 'Банк', agent: 'Агент' };

/** Дата договора с годом: «01.09.2026». */
export const fullDate = (iso: string) => new Date(iso).toLocaleDateString('ru-RU');

/** Доля в процентах по-русски: 0.005 → «0,5%». */
export const percent = (rate: number) => `${(rate * 100).toLocaleString('ru-RU', { maximumFractionDigits: 2 })}%`;

interface Link {
  sides: [DealSide, DealSide];
  title: string;
  basis: string;
  facts: string[];
}

function links(you: DealSide, agreement?: AgentAgreement): Link[] {
  const terms = agreement?.rate != null && agreement.maxAmount != null
    ? `${percent(agreement.rate)} выданной суммы, не больше ${formatRub(agreement.maxAmount)} на заявку`
    : '0,5% выданной суммы, не больше 150 000 ₽ на заявку';
  return [
    {
      sides: ['client', 'bank'],
      title: 'Кредитный договор и ДБО',
      basis: 'гл. 42 ГК РФ',
      facts: ['Решение, ставку и договор определяет только банк', 'Оферту и согласия клиент подписывает сам, в своём кабинете'],
    },
    {
      sides: ['bank', 'agent'],
      // Банку схема общая для всех агентов — номер одного договора там лишний
      title: agreement && you !== 'bank' ? `Агентский договор № ${agreement.number}` : 'Агентский договор',
      basis: 'гл. 52 ГК РФ',
      facts: you === 'client'
        ? ['Агент действует от имени банка, банк отвечает за его работу', 'Агенту платит банк — условия кредита для вас от этого не меняются']
        : ['Агент — ИП, действует от имени и за счёт банка: готовит заявки, но не решает', `Банк платит ${terms} — одинаково для всех продуктов`],
    },
    {
      sides: ['client', 'agent'],
      title: 'Согласие на доступ',
      basis: 'ст. 26 закона «О банках», 152-ФЗ',
      facts: ['Договора и оплаты между клиентом и агентом нет', 'Права и срок выбирает клиент, отозвать можно в любой момент'],
    },
  ];
}

/**
 * Трёхсторонняя схема «клиент — банк — агент»: кто с кем и на каком основании связан.
 * В пилоте один способ сотрудничества — агент банка по агентскому договору; клиент агенту не платит.
 */
export function DealScheme({ you, agreement }: { you: DealSide; agreement?: AgentAgreement }) {
  return (
    <div className="deal" data-you={you}>
      <div className="deal-map" aria-hidden="true">
        {(['client', 'bank', 'agent'] as const).map((side, i) => (
          <span key={side} className="deal-map-row">
            {i > 0 && <span className="deal-line">{i === 1 ? 'кредитный договор' : 'агентский договор'}</span>}
            <span className={'deal-node' + (side === you ? ' you' : '')}>
              {parties[side]}
              {side === you && <small>вы</small>}
            </span>
          </span>
        ))}
        <span className="deal-arc">согласие клиента · без оплаты</span>
      </div>
      <ul className="deal-links">
        {links(you, agreement).map((link) => (
          <li key={link.sides.join()} className={you !== 'client' && link.sides.includes(you) ? 'mine' : undefined}>
            <span className="deal-pair">{parties[link.sides[0]]} ↔ {parties[link.sides[1]]}</span>
            <b>{link.title}</b>
            <small className="deal-basis">{link.basis}</small>
            <ul>
              {link.facts.map((fact) => <li key={fact}>{fact}</li>)}
            </ul>
          </li>
        ))}
      </ul>
    </div>
  );
}

/** Налоги агента: ИП на УСН «Доходы» платит сам, банк перечисляет всю сумму. Сумма — для ориентира. */
export function DealTaxes({ agreement, amount, bank }: { agreement?: AgentAgreement; amount?: number; bank?: boolean }) {
  const rate = agreement?.taxRate ?? 0.06;
  return (
    <p className="deal-taxes">
      <b>Налоги.</b>{' '}
      {bank ? 'Агент' : 'Вы'} — ИП на УСН «Доходы»: {percent(rate)} с вознаграждения {bank ? 'платит сам' : 'платите сами'}
      {amount ? <> (с начисленного — около {formatRub(Math.round(amount * rate))})</> : null}.
      {' '}НДС нет, пока доход за год не больше 20 млн ₽. Банк перечисляет всю сумму и налог не удерживает.
      {bank && ' Самозанятых в программе нет: НПД нельзя применять по агентскому договору (422-ФЗ).'}
    </p>
  );
}

/** Строка договора для клиента: агент подтверждает полномочия договором с банком. */
export function AgreementLine({ agreement }: { agreement?: AgentAgreement }) {
  if (!agreement) return <span className="deal-line-text warn">Договор агента с банком не найден — не передавайте ему данные</span>;
  return (
    <span className="deal-line-text">
      Агент банка · договор № {agreement.number} от {fullDate(agreement.signedOn)} · {agreement.legalName}, ИНН {agreement.inn}
    </span>
  );
}
