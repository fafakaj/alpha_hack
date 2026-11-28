// Калькулятор: где кончается быстрое решение и как подать заявку — шкала под ползунком суммы и выбор пути в итоге
import { Button } from '@alfalab/core-components/button';
import type { ApplyChoice, ApplyRoute, LimitZones } from '../../shared/domain/calculator';
import { formatPercent, formatRub, formatRubShort } from '../../shared/domain/money';
import type { CreditProduct } from '../../shared/domain/types';
import './fastlimit.css';

type Zone = 'fast' | 'review' | 'over';

/** Сумма не разрывается между строк: «2,5 млн ₽» целиком */
const rub = (n: number) => formatRubShort(n).replace(/ /g, '\u00a0');

export function zoneOf(z: LimitZones, amount: number): Zone {
  return amount <= z.fast ? 'fast' : amount <= z.limit ? 'review' : 'over';
}

/** Цветная шкала под ползунком: зелёная — решение сразу, оранжевая — через аналитика, штриховка — столько банк не даст */
export function LimitScale({ zones, amount, product }: { zones: LimitZones; amount: number; product: CreditProduct }) {
  const span = zones.max - zones.min;
  const at = (v: number) => Math.max(0, Math.min(100, ((v - zones.min) / span) * 100));
  const here = zoneOf(zones, amount);
  const items: { zone: Zone; title: string; text: string }[] = [];
  if (zones.fast > 0) items.push({ zone: 'fast', title: `Сразу — до ${rub(zones.fast)}`, text: `банк решает автоматически, ${product.decisionTime}` });
  if (zones.limit > zones.fast)
    items.push({
      zone: 'review',
      title: zones.fast > 0 ? `${rub(zones.fast)} – ${rub(zones.limit)} — через аналитика` : `До ${rub(zones.limit)} — через аналитика`,
      text: `решение ${product.reviewTime}`,
    });
  if (zones.limit < zones.max) items.push({ zone: 'over', title: `Больше ${rub(zones.limit)}`, text: 'столько банк сейчас не даст — предложит меньше' });
  return (
    <div className="limit-scale">
      <div className="limit-scale-bar" aria-hidden="true">
        {zones.fast > 0 && <span className="fast" style={{ width: `${at(zones.fast)}%` }} />}
        {zones.limit > zones.fast && <span className="review" style={{ width: `${at(zones.limit) - at(zones.fast)}%` }} />}
        {zones.limit < zones.max && <span className="over" style={{ width: `${100 - at(zones.limit)}%` }} />}
        <i className={`limit-scale-pin ${here}`} style={{ left: `${at(amount)}%` }} />
      </div>
      <ul className="limit-scale-legend">
        {items.map((it) => (
          <li key={it.zone} className={`${it.zone}${it.zone === here ? ' here' : ''}`}>
            <span className="dot" aria-hidden="true" />
            <span>
              <b>{it.title}</b>
              <span>{it.text}</span>
            </span>
            {it.zone === here && <em>ваша сумма</em>}
          </li>
        ))}
      </ul>
    </div>
  );
}

/** Название карточки. Два варианта у аналитика различаем по сумме: в пределах лимита банка или своя */
function routeTitle(c: ApplyChoice, choices: ApplyChoice[]) {
  if (c.route === 'fast') return 'Быстро, без аналитика';
  if (c.route === 'bank') return 'Заявка на свою сумму';
  const reviews = choices.filter((x) => x.route === 'review');
  if (reviews.length < 2) return 'Через кредитного аналитика';
  return reviews.some((x) => x.amount > c.amount) ? 'В пределах лимита банка' : 'Своя сумма';
}

function RouteIcon({ route }: { route: ApplyRoute }) {
  const path =
    route === 'fast'
      ? 'M13 2 4 14h7l-1 8 9-12h-7l1-8Z'
      : route === 'review'
        ? 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8Zm-7 8a7 7 0 0 1 14 0'
        : 'M7 3h7l4 4v14H7zM14 3v4h4M10 13h5M10 17h5';
  return (
    <span className={`route-icon ${route}`} aria-hidden="true">
      <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
        <path d={path} />
      </svg>
    </span>
  );
}

function routeTime(c: ApplyChoice, product: CreditProduct) {
  return c.route === 'fast' ? `автоматически, ${product.decisionTime}` : c.route === 'review' ? `решит аналитик, ${product.reviewTime}` : 'банк ответит после проверки заявки';
}

function routeNote(c: ApplyChoice, choices: ApplyChoice[]) {
  if (c.offer) {
    const o = c.offer;
    return o.revolving ? `ставка ${formatPercent(o.rate)} годовых` : `${formatRub(o.monthlyPayment)} в месяц · ${formatPercent(o.rate)} годовых`;
  }
  if (c.route === 'bank') return 'Если сумма не пройдёт, банк предложит свою';
  const smaller = choices.some((x) => x.amount < c.amount);
  return smaller ? 'Аналитик может одобрить всю сумму или предложить меньше' : 'Платёж и ставку назовёт аналитик';
}

/**
 * Два и больше пути подачи — карточки выбора и одна кнопка. Сумма на кнопке = сумма заявки (J16, баг 6).
 * Путь подписан по ответу движка: «без аналитика» — только если движок одобрил вариант сам.
 */
export function RouteChoice({
  choices,
  picked,
  onPick,
  onApply,
  product,
  disabled,
}: {
  choices: ApplyChoice[];
  picked: ApplyChoice;
  onPick(c: ApplyChoice): void;
  onApply(c: ApplyChoice): void;
  product: CreditProduct;
  disabled: boolean;
}) {
  return (
    <div className="route-choice">
      <p className="route-choice-title" id="route-choice-title">
        Как оформить
      </p>
      <div className="route-cards" role="radiogroup" aria-labelledby="route-choice-title">
        {choices.map((c) => {
          const on = c === picked;
          return (
            <button
              key={c.label}
              type="button"
              role="radio"
              aria-checked={on}
              disabled={disabled}
              className={`route-card ${c.route}${on ? ' on' : ''}`}
              onClick={() => onPick(c)}
            >
              <RouteIcon route={c.route} />
              <span className="route-body">
                <span className="route-head">
                  <b>{routeTitle(c, choices)}</b>
                  <span className="route-time">{routeTime(c, product)}</span>
                </span>
                <span className="route-amount">
                  {rub(c.amount)}
                  <small> · {c.termMonths} мес.</small>
                </span>
                <span className="route-note">{routeNote(c, choices)}</span>
              </span>
              <span className="route-radio" aria-hidden="true" />
            </button>
          );
        })}
      </div>
      <Button view="accent" size={56} block disabled={disabled} onClick={() => onApply(picked)}>
        {picked.label}
      </Button>
    </div>
  );
}
