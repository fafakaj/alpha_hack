// Движок решений. Один и тот же код используют симулятор, конвейер и бэк-офис —
// поэтому то, что клиент видит в симуляторе, совпадает с тем, что решит банк.
import { buildForecast, averageMonthlyTurnover } from './cashflow';
import { annuityPayment, formatPercent, formatRubShort, principalForPayment } from './money';
import { productById } from './products';
import type { CreditProduct, Decision, Offer, Outcome, Persona, Reason } from './types';

export const POLICY_VERSION = 'policy-2026.10.1';
const BASE_SCORE = 600;
const MAX_DEBT_LOAD = 0.3;

export interface LoanRequest {
  productId: CreditProduct['id'];
  amount: number;
  termMonths: number;
  collateral: boolean;
  umbrella: boolean;
}

export interface ScoringContext {
  persona: Persona;
  product: CreditProduct;
  request: LoanRequest;
  businessAgeMonths: number;
  avgMonthlyTurnover: number;
  turnoverVariation: number;
  existingPayments: number;
  newPayment: number;
}

// ---------- Факторы скоринга (Strategy + Composite) ----------

export interface ScoringFactor {
  evaluate(ctx: ScoringContext): Reason;
}

class BusinessAgeFactor implements ScoringFactor {
  evaluate({ businessAgeMonths: m }: ScoringContext): Reason {
    if (m >= 36) return reason('AGE_MATURE', `Бизнесу ${years(m)} — устойчивый срок`, 45);
    if (m >= 12) return reason('AGE_OK', `Бизнесу ${years(m)}`, 15);
    return reason('AGE_YOUNG', `Бизнесу всего ${m} мес. — мало истории`, -60);
  }
}

class PaymentDisciplineFactor implements ScoringFactor {
  evaluate({ persona }: ScoringContext): Reason {
    const { overdue30Last12m, loans } = persona.bureau;
    if (overdue30Last12m > 0) return reason('OVERDUE_HISTORY', `Просрочки 30+ дней за год: ${overdue30Last12m}`, -45 * overdue30Last12m);
    if (loans.length > 0) return reason('GOOD_HISTORY', 'Кредиты гасились без просрочек', 40);
    return reason('NO_HISTORY', 'Кредитной истории пока нет', -10);
  }
}

class DebtLoadFactor implements ScoringFactor {
  evaluate({ existingPayments, newPayment, avgMonthlyTurnover }: ScoringContext): Reason {
    const load = (existingPayments + newPayment) / avgMonthlyTurnover;
    const text = `Платежи по кредитам — ${formatPercent(load)} от оборота`;
    if (load <= 0.1) return reason('DEBT_LOW', text, 40);
    if (load <= 0.2) return reason('DEBT_MODERATE', text, 10);
    if (load <= MAX_DEBT_LOAD) return reason('DEBT_HIGH', text, -30);
    return reason('DEBT_EXCESSIVE', `${text} — выше допустимых ${formatPercent(MAX_DEBT_LOAD)}`, -70);
  }
}

class TurnoverStabilityFactor implements ScoringFactor {
  evaluate({ turnoverVariation: cv }: ScoringContext): Reason {
    if (cv <= 0.15) return reason('TURNOVER_STABLE', 'Стабильные поступления на счёт', 35);
    if (cv <= 0.3) return reason('TURNOVER_SEASONAL', 'Выручка заметно колеблется по сезонам', 0);
    return reason('TURNOVER_VOLATILE', 'Сильные колебания выручки', -35);
  }
}

class RevenueGrowthFactor implements ScoringFactor {
  evaluate({ persona }: ScoringContext): Reason {
    const { revenueLastYear: now, revenuePrevYear: prev } = persona.company;
    if (prev <= 0) return reason('REVENUE_UNKNOWN', 'Нет годовой отчётности для сравнения', -15);
    const growth = now / prev - 1;
    if (growth >= 0.1) return reason('REVENUE_GROWTH', `Выручка выросла на ${formatPercent(growth)} за год`, 30);
    if (growth >= -0.05) return reason('REVENUE_FLAT', 'Выручка на уровне прошлого года', 5);
    return reason('REVENUE_DROP', `Выручка снизилась на ${formatPercent(-growth)}`, -40);
  }
}

class CreditHungerFactor implements ScoringFactor {
  evaluate({ persona }: ScoringContext): Reason {
    const n = persona.bureau.inquiries30d;
    if (n >= 4) return reason('MANY_INQUIRIES', `${n} запроса кредитной истории за месяц — признак «кредитного голода»`, -30);
    return reason('FEW_INQUIRIES', 'Нет всплеска обращений в другие банки', 5);
  }
}

class RegistryFlagsFactor implements ScoringFactor {
  evaluate({ persona }: ScoringContext): Reason {
    if (persona.flags.massAddress) return reason('MASS_ADDRESS', 'ФНС: адрес массовой регистрации', -40);
    return reason('REGISTRY_CLEAN', 'ФНС: нет признаков недостоверности', 10);
  }
}

class SupportFactor implements ScoringFactor {
  evaluate({ request }: ScoringContext): Reason {
    if (request.umbrella) return reason('UMBRELLA', 'Поручительство Корпорации МСП покрывает 50% риска', 45);
    if (request.collateral) return reason('COLLATERAL', 'Есть залог', 35);
    return reason('NO_SUPPORT', 'Без залога и поручительства', 0);
  }
}

export class Scorecard {
  constructor(private readonly factors: ScoringFactor[]) {}

  score(ctx: ScoringContext): { score: number; reasons: Reason[] } {
    const reasons = this.factors.map((f) => f.evaluate(ctx));
    const score = clamp(BASE_SCORE + reasons.reduce((s, r) => s + r.points, 0), 300, 850);
    return { score, reasons };
  }
}

// ---------- Стоп-факторы (Chain of Responsibility) ----------

interface StopRule {
  check(ctx: ScoringContext): string | null;
}

const STOP_RULES: StopRule[] = [
  { check: ({ persona }) => (persona.flags.status !== 'ACTIVE' ? 'Компания в процессе ликвидации' : null) },
  { check: ({ persona }) => (persona.bureau.overdueNow ? 'Есть текущая просроченная задолженность' : null) },
  { check: ({ persona }) => (persona.flags.taxDebt ? 'Задолженность перед бюджетом' : null) },
  {
    check: ({ businessAgeMonths, product }) =>
      businessAgeMonths < product.minBusinessAgeMonths
        ? `Срок бизнеса ${businessAgeMonths} мес. — для продукта «${product.name}» нужно от ${product.minBusinessAgeMonths}`
        : null,
  },
  {
    check: ({ product, request }) =>
      product.collateral === 'required' && !request.collateral ? 'Для продукта обязателен залог' : null,
  },
];

// ---------- Политика продукта и итоговое решение ----------

export class DecisionEngine {
  constructor(private readonly scorecard: Scorecard = DEFAULT_SCORECARD) {}

  decide(persona: Persona, request: LoanRequest, today: Date = new Date()): Decision {
    const product = productById(request.productId);
    const ctx = buildContext(persona, product, request, today);
    const stopFactors = STOP_RULES.map((r) => r.check(ctx)).filter((s): s is string => s !== null);
    const { score, reasons } = this.scorecard.score(ctx);
    const riskClass = toRiskClass(score);
    const rate = rateFor(product, riskClass, request);
    const limit = limitFor(product, ctx, rate, request);

    const outcome = chooseOutcome(product, request, score, limit, stopFactors);
    const offerAmount = outcome === 'COUNTER_OFFER' ? limit : request.amount;
    const offer = outcome === 'REJECTED' ? undefined : makeOffer(offerAmount, request.termMonths, rate);

    return {
      outcome,
      score,
      riskClass,
      reasons: [...reasons].sort((a, b) => Math.abs(b.points) - Math.abs(a.points)),
      stopFactors,
      limit,
      offer,
      advice: adviceFor(outcome, ctx, stopFactors, reasons, limit),
      policyVersion: POLICY_VERSION,
      decidedBy: 'auto',
    };
  }
}

const DEFAULT_SCORECARD = new Scorecard([
  new BusinessAgeFactor(),
  new PaymentDisciplineFactor(),
  new DebtLoadFactor(),
  new TurnoverStabilityFactor(),
  new RevenueGrowthFactor(),
  new CreditHungerFactor(),
  new RegistryFlagsFactor(),
  new SupportFactor(),
]);

export const engine = new DecisionEngine();

function chooseOutcome(
  product: CreditProduct,
  request: LoanRequest,
  score: number,
  limit: number,
  stopFactors: string[],
): Outcome {
  if (stopFactors.length > 0) return 'REJECTED';
  const minAuto = product.minScoreAuto - (request.umbrella ? 30 : 0);
  if (score < product.minScoreManual) return 'REJECTED';
  if (request.amount > limit) return limit >= product.minAmount ? 'COUNTER_OFFER' : 'REJECTED';
  if (request.amount > product.autoDecisionLimit || score < minAuto) return 'MANUAL_REVIEW';
  return 'APPROVED';
}

export function makeOffer(amount: number, termMonths: number, rate: number): Offer {
  const monthlyPayment = annuityPayment(amount, rate, termMonths);
  return { amount, termMonths, rate, monthlyPayment, overpayment: monthlyPayment * termMonths - amount };
}

function buildContext(persona: Persona, product: CreditProduct, request: LoanRequest, today: Date): ScoringContext {
  const forecast = buildForecast(persona, today);
  const avg = averageMonthlyTurnover(forecast);
  const variance = forecast.monthlyTurnover.reduce((s, v) => s + (v - avg) ** 2, 0) / forecast.monthlyTurnover.length;
  const rate = product.baseRate;
  return {
    persona,
    product,
    request,
    businessAgeMonths: monthsBetween(new Date(persona.company.registeredAt), today),
    avgMonthlyTurnover: avg,
    turnoverVariation: Math.sqrt(variance) / avg,
    existingPayments: persona.bureau.loans.reduce((s, l) => s + l.monthlyPayment, 0),
    newPayment: annuityPayment(request.amount, rate, request.termMonths),
  };
}

function limitFor(product: CreditProduct, ctx: ScoringContext, rate: number, request: LoanRequest): number {
  const byTurnover = ctx.avgMonthlyTurnover * product.turnoverMultiplier * (request.umbrella ? 1.3 : 1);
  const freePayment = Math.max(0, ctx.avgMonthlyTurnover * MAX_DEBT_LOAD - ctx.existingPayments);
  const byLoad = principalForPayment(freePayment, rate, request.termMonths);
  const limit = Math.min(product.maxAmount, byTurnover, byLoad);
  return Math.max(0, Math.floor(limit / 100_000) * 100_000);
}

function rateFor(product: CreditProduct, riskClass: Decision['riskClass'], request: LoanRequest): number {
  const premium = { A: 0, B: 0.015, C: 0.035, D: 0.06 }[riskClass];
  const support = request.umbrella ? -0.02 : request.collateral && product.collateral !== 'required' ? -0.01 : 0;
  return product.baseRate + premium + support;
}

function toRiskClass(score: number): Decision['riskClass'] {
  if (score >= 720) return 'A';
  if (score >= 650) return 'B';
  if (score >= 580) return 'C';
  return 'D';
}

function adviceFor(
  outcome: Outcome,
  ctx: ScoringContext,
  stopFactors: string[],
  reasons: Reason[],
  limit: number,
): string[] {
  const advice: string[] = [];
  const { product, businessAgeMonths, request } = ctx;
  if (stopFactors.some((s) => s.startsWith('Срок бизнеса'))) {
    const wait = product.minBusinessAgeMonths - businessAgeMonths;
    advice.push(`Вернитесь через ${wait} мес. — мы напомним в ленте. Или попробуйте овердрафт: для него хватает 6 месяцев.`);
  }
  if (outcome === 'COUNTER_OFFER') {
    const how = request.umbrella ? 'увеличьте срок' : 'увеличьте срок или добавьте поручительство Корпорации МСП';
    advice.push(`Сейчас можем дать ${formatRubShort(limit)}. Чтобы получить больше — ${how}.`);
  }
  if (reasons.some((r) => r.code === 'DEBT_EXCESSIVE' || r.code === 'DEBT_HIGH')) {
    advice.push('Снизьте долговую нагрузку: досрочно погасите часть текущих кредитов или лизинга.');
  }
  if (reasons.some((r) => r.code === 'MASS_ADDRESS')) {
    advice.push('Подтвердите фактический адрес: договор аренды снимет флаг ФНС.');
  }
  if (outcome === 'MANUAL_REVIEW') advice.push('Заявку смотрит кредитный аналитик. Обычно это занимает до 1 рабочего дня.');
  if (!request.umbrella && outcome !== 'APPROVED') advice.push('Проверьте госпрограммы: зонтичное поручительство повышает шанс одобрения и снижает ставку.');
  return advice;
}

function reason(code: string, text: string, points: number): Reason {
  return { code, text, points, impact: points > 0 ? 'positive' : points < 0 ? 'negative' : 'neutral' };
}

function monthsBetween(from: Date, to: Date): number {
  return (to.getFullYear() - from.getFullYear()) * 12 + (to.getMonth() - from.getMonth()) - (to.getDate() < from.getDate() ? 1 : 0);
}

function years(months: number): string {
  const y = Math.floor(months / 12);
  if (y === 0) return `${months} мес.`;
  const word = y === 1 ? 'год' : y < 5 ? 'года' : 'лет';
  return `${y} ${word}`;
}

function clamp(v: number, lo: number, hi: number): number {
  return Math.min(hi, Math.max(lo, v));
}
