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

export interface ApplyChoice {
  label: string;
  amount: number;
  termMonths: number;
  primary: boolean;
}

/**
 * Кнопки подачи: сумма заявки всегда равна сумме на кнопке. Если банк предлагает меньше, а решает человек,
 * клиент сам выбирает — взять предложенное или подать на свою сумму.
 */
export function applyChoices(decision: Decision, asked: { amount: number; termMonths: number }): ApplyChoice[] {
  const own = (label: string, primary: boolean): ApplyChoice => ({ label, amount: asked.amount, termMonths: asked.termMonths, primary });
  if (decision.outcome === 'REJECTED') return decision.needsStatement ? [own(`Подать на ${formatRubShort(asked.amount)} с выпиской`, true)] : [];
  const offer = decision.offer;
  const review = own(`Подать на ${formatRubShort(asked.amount)} — решит аналитик`, true);
  if (!offer) return [review];
  const same = offer.amount === asked.amount && offer.termMonths === asked.termMonths;
  if (decision.outcome === 'MANUAL_REVIEW' && same) return [review];
  const term = offer.termMonths === asked.termMonths ? '' : ` на ${offer.termMonths} мес.`;
  const take: ApplyChoice = { label: `Оформить ${formatRubShort(offer.amount)}${term}`, amount: offer.amount, termMonths: offer.termMonths, primary: true };
  if (decision.outcome === 'MANUAL_REVIEW') return [take, { ...review, primary: false }];
  if (decision.outcome === 'COUNTER_OFFER' && !same) return [take, own(`Подать на запрошенные ${formatRubShort(asked.amount)} на ${asked.termMonths} мес.`, false)];
  return [take];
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
