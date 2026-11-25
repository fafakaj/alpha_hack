import { formatRub } from '../domain/money';
import type { RevolvingCost } from '../domain/types';

/** Сколько стоит овердрафт — одинаково в калькуляторе, заявке, оферте и у аналитика; числа считает сервер */
export function OverdraftCost({ cost }: { cost: RevolvingCost }) {
  return (
    <div className="od-cost">
      <div className="od-cost-title">Сколько стоит, если занят весь лимит</div>
      <dl className="calc-rows">
        <div>
          <dt>Проценты за день</dt>
          <dd>{formatRub(cost.interestPerDay)}</dd>
        </div>
        <div>
          <dt>Проценты за 10 дней</dt>
          <dd>{formatRub(cost.interestPer10Days)}</dd>
        </div>
        <div>
          <dt>Проценты за месяц</dt>
          <dd>{formatRub(cost.interestPerMonth)}</dd>
        </div>
        <div>
          <dt>Плата за лимит в месяц</dt>
          <dd>{formatRub(cost.limitFeePerMonth)}</dd>
        </div>
        <div>
          <dt>Итого за месяц</dt>
          <dd>{formatRub(cost.totalPerMonth)}</dd>
        </div>
      </dl>
      <p className="od-cost-note">Плата за лимит списывается, даже если он не занят.</p>
    </div>
  );
}

/** То же одной строкой — для вариантов */
export function overdraftCostLine(cost: RevolvingCost): string {
  return `проценты за день ${formatRub(cost.interestPerDay)} · за 10 дней ${formatRub(cost.interestPer10Days)} · за месяц ${formatRub(cost.interestPerMonth)} + плата за лимит ${formatRub(cost.limitFeePerMonth)} = ${formatRub(cost.totalPerMonth)}`;
}
