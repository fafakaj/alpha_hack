// Правила экрана калькулятора без React: их проверяют тесты (tests/calculator.test.ts). Денег здесь не считаем —
// платежи, лимиты и решение приходят с сервера.
import { formatRubShort } from './money';
import type { CreditProduct, Decision, Persona, ProductId } from './types';

export const clamp = (v: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, v));

export interface Draft {
  amount: number | string;
  term: number | string;
}

/** Что видит клиент, открыв продукт впервые: запрос из его сценария в границах продукта */
export function defaultDraft(product: CreditProduct, demo: Persona['demoRequest']): Draft {
  return {
    amount: clamp(demo?.amount ?? product.minAmount, product.minAmount, product.maxAmount),
    term: clamp(demo?.termMonths ?? product.minTerm, product.minTerm, product.maxTerm),
  };
}

/** Ввод клиента — свой у каждого продукта: срок овердрафта не переезжает в «Развитие», а возврат к продукту помнит введённое */
export function draftFor(drafts: Partial<Record<ProductId, Draft>>, product: CreditProduct, demo: Persona['demoRequest']): Draft {
  return drafts[product.id] ?? defaultDraft(product, demo);
}

export function parseCreditValue(raw: number | string, min: number, max: number, money = false): number | null {
  const text = String(raw).trim().replace(/[ \u00a0\u202f]/g, '');
  if (!(money ? /^\d+(?:[.,]\d{1,2})?$/ : /^\d+$/).test(text)) return null;
  const value = Number(text.replace(',', '.'));
  return Number.isFinite(value) && value >= min && value <= max ? value : null;
}

/**
 * Банк даёт не больше минимума продукта: ползунок по шкале продукта ничего бы не менял — любая сумма упирается в минимум,
 * и платёж стоит на месте. Тогда сумму показываем зафиксированной, а двигать можно срок или продукт.
 */
export function amountPinned(product: CreditProduct, decision: Decision | undefined): boolean {
  return !!decision?.offer && decision.outcome !== 'REJECTED' && decision.limit <= product.minAmount;
}

/** Шаг ползунка — около сотой доли шкалы, круглый */
export function sliderStep(top: number): number {
  return top > 30_000_000 ? 1_000_000 : top > 5_000_000 ? 100_000 : 50_000;
}

/**
 * Кто решает по варианту: fast — движок банка сам, review — кредитный аналитик,
 * bank — заявка на свою сумму при контрпредложении: банк пересчитает по документам и ответит.
 */
export type ApplyRoute = 'fast' | 'review' | 'bank';

export interface ApplyChoice {
  label: string;
  amount: number;
  termMonths: number;
  primary: boolean;
  route: ApplyRoute;
  /** Условия банка по варианту, если они уже посчитаны; для своей суммы у аналитика их ещё нет */
  offer?: Decision['offer'];
}

type Asked = { amount: number; termMonths: number };

/**
 * Кнопки подачи: сумма заявки всегда равна сумме на кнопке. Если банк предлагает меньше, а решает человек,
 * клиент сам выбирает — взять предложенное или подать на свою сумму.
 * fast — расчёт на сумме в пределах лимита быстрого решения (fastProbeAmount): если движок одобряет её сам,
 * первым вариантом идёт «оформить сразу».
 */
export function applyChoices(decision: Decision, asked: Asked, fast?: Decision): ApplyChoice[] {
  const own = (label: string, primary: boolean, route: ApplyRoute): ApplyChoice => ({ label, amount: asked.amount, termMonths: asked.termMonths, primary, route });
  if (decision.outcome === 'REJECTED') return decision.needsStatement ? [own(`Подать на ${formatRubShort(asked.amount)} с выпиской`, true, 'bank')] : [];
  const offer = decision.offer;
  const review = own(`Подать на ${formatRubShort(asked.amount)} — решит аналитик`, true, 'review');
  const sameAsAsked = !!offer && offer.amount === asked.amount && offer.termMonths === asked.termMonths;
  const take = (o: NonNullable<Decision['offer']>, route: ApplyRoute): ApplyChoice => ({
    label: `Оформить ${formatRubShort(o.amount)}${o.termMonths === asked.termMonths ? '' : ` на ${o.termMonths} мес.`}`,
    amount: o.amount,
    termMonths: o.termMonths,
    primary: true,
    route,
    offer: o,
  });
  let choices: ApplyChoice[];
  if (!offer) choices = [review];
  else if (decision.outcome === 'MANUAL_REVIEW') choices = sameAsAsked ? [{ ...review, offer }] : [take(offer, 'review'), { ...review, primary: false }];
  else if (decision.outcome === 'COUNTER_OFFER' && !sameAsAsked) choices = [take(offer, 'fast'), own(`Подать на запрошенные ${formatRubShort(asked.amount)} на ${asked.termMonths} мес.`, false, 'bank')];
  else return [take(offer, 'fast')];
  const quick = fast && decision.outcome === 'MANUAL_REVIEW' && autoOffer(fast);
  if (!quick || choices.some((c) => c.amount === quick.amount && c.termMonths === quick.termMonths)) return choices;
  return [{ ...take(quick, 'fast'), label: `Оформить ${formatRubShort(quick.amount)} сразу` }, ...choices.map((c) => ({ ...c, primary: false }))];
}

/** Предложение, которое движок выдаёт сам, без аналитика */
function autoOffer(d: Decision): Decision['offer'] | undefined {
  return d.outcome === 'APPROVED' || d.outcome === 'COUNTER_OFFER' ? d.offer : undefined;
}

/**
 * Сумма, на которой стоит пересчитать, чтобы предложить «оформить сразу»: заявку смотрит аналитик,
 * а у продукта есть лимит автоматического решения ниже запрошенного. Если меньшая сумма упирается
 * не в лимит (например, в текущие долги), пересчёт покажет это — и быстрого варианта не будет.
 */
export function fastProbeAmount(product: CreditProduct, decision: Decision | undefined, asked: Asked): number | null {
  const auto = autoLimitOf(product, decision);
  if (decision?.outcome !== 'MANUAL_REVIEW' || auto <= 0) return null;
  const wanted = decision.offer?.amount ?? asked.amount;
  const probe = Math.min(auto, wanted, decision.limit > 0 ? decision.limit : Infinity);
  return probe >= product.minAmount && probe < wanted ? probe : null;
}

/**
 * До какой суммы движок решает сам для этого клиента: лимит авторешения продукта минус то, что клиент уже должен
 * банку (сервер считает это в breakdown). Без разбора — лимит продукта.
 */
export function autoLimitOf(product: CreditProduct, decision: Decision | undefined): number {
  return decision?.breakdown?.autoLimit ?? product.autoDecisionLimit;
}

export interface LimitZones {
  /** Шкала суммы продукта */
  min: number;
  max: number;
  /** До этой суммы движок решает сам; 0 — быстрого решения для клиента сейчас нет */
  fast: number;
  /** До этой суммы банк готов рассмотреть заявку; выше — предложит меньше */
  limit: number;
}

/**
 * Зоны шкалы суммы для подсказки под ползунком: «сразу» — «с аналитиком» — «столько банк не даст».
 * Берём из ответа движка: limit — сколько банк даёт вообще, fast — до скольки решает без человека.
 * Если вся шкала — быстрое решение, объяснять нечего: null.
 */
export function limitZones(product: CreditProduct, decision: Decision | undefined, fast?: Decision): LimitZones | null {
  if (!decision || decision.outcome === 'REJECTED' || decision.limit <= 0) return null;
  const limit = Math.min(decision.limit, product.maxAmount);
  const quick = fast && autoOffer(fast);
  const edge = autoOffer(decision) ? Math.min(limit, autoLimitOf(product, decision)) : quick ? Math.min(quick.amount, limit) : 0;
  const zones = { min: product.minAmount, max: product.maxAmount, fast: edge >= product.minAmount ? edge : 0, limit };
  return zones.fast >= zones.max ? null : zones;
}

/** Что ограничило сумму — фактическая причина с сервера, а не общая фраза про поток */
export function counterOfferHint(decision: Decision): string {
  return decision.limitReason ? `Сумму ограничивает ${decision.limitReason.text}` : 'На запрошенных условиях не проходит — предлагаем другие';
}

/** Фраза про разрыв после подключения овердрафта: только если разрыв есть и лимит его закрывает — целиком или частью */
export function gapCoverageText(coverage: { gap: number; covered: number; full: boolean } | null | undefined): string | null {
  if (!coverage) return null;
  return coverage.full
    ? `Лимит закрывает прогнозируемый разрыв ${formatRubShort(coverage.gap)}.`
    : `Лимит закроет ${formatRubShort(coverage.covered)} из прогнозируемого разрыва ${formatRubShort(coverage.gap)}.`;
}
