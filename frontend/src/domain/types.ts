export type Industry = 'horeca' | 'logistics' | 'construction' | 'retail' | 'manufacturing';

export const INDUSTRY_LABEL: Record<Industry, string> = {
  horeca: 'Общепит',
  logistics: 'Логистика',
  construction: 'Строительство',
  retail: 'Розничная торговля',
  manufacturing: 'Производство',
};

export interface Company {
  inn: string;
  ogrn: string;
  name: string;
  form: 'ИП' | 'ООО';
  okved: string;
  industry: Industry;
  region: string;
  registeredAt: string; // ISO date
  director: string;
  revenueLastYear: number;
  revenuePrevYear: number;
  employees: number;
}

export interface BureauLoan {
  bank: string;
  balance: number;
  monthlyPayment: number;
}

export interface BureauReport {
  loans: BureauLoan[];
  overdueNow: boolean;
  overdue30Last12m: number;
  inquiries30d: number;
}

export interface RegistryFlags {
  status: 'ACTIVE' | 'LIQUIDATING';
  massAddress: boolean;
  taxDebt: boolean;
}

export interface RecurringPayment {
  name: string;
  amount: number;
  dayOfMonth: number;
  /** Месяцы (0 = январь), если платёж не ежемесячный */
  months?: number[];
}

export interface CashProfile {
  balanceToday: number;
  avgDailyIncome: number;
  /** Множители выручки по месяцам, индекс 0 = январь */
  seasonality: number[];
  recurring: RecurringPayment[];
  noise: number;
}

export interface Persona {
  id: string;
  shortName: string;
  story: string;
  user: { name: string; role: string };
  company: Company;
  bureau: BureauReport;
  flags: RegistryFlags;
  cash: CashProfile;
  /** Есть ли у банка выписка по счёту (клиент РКО) */
  hasStatements: boolean;
  /** Что персонаж обычно просит — для демо-кнопки */
  demoRequest: { productId: ProductId; amount: number; termMonths: number; purpose: string; collateral?: boolean };
}

export type ProductId = 'overdraft' | 'express' | 'growth' | 'secured';

export interface CreditProduct {
  id: ProductId;
  name: string;
  tagline: string;
  minAmount: number;
  maxAmount: number;
  minTerm: number;
  maxTerm: number;
  baseRate: number; // годовых, доля
  collateral: 'none' | 'optional' | 'required';
  minBusinessAgeMonths: number;
  /** До какой суммы возможно решение без человека */
  autoDecisionLimit: number;
  /** Множитель лимита к среднемесячному обороту */
  turnoverMultiplier: number;
  /** До какой вероятности дефолта (PD) решение принимается автоматически */
  maxPdAuto: number;
  /** Выше этой PD заявку не рассматриваем */
  maxPdManual: number;
  decisionTime: string;
  purposes: string[];
}

export type AppStatus =
  | 'DRAFT'
  | 'SUBMITTED'
  | 'VALIDATION'
  | 'NEED_INFO'
  | 'ENRICHMENT'
  | 'SCORING'
  | 'MANUAL_REVIEW'
  | 'APPROVED'
  | 'COUNTER_OFFER'
  | 'REJECTED'
  | 'OFFER_ACCEPTED'
  | 'SIGNING'
  | 'DISBURSED'
  | 'CANCELLED';

export interface Reason {
  code: string;
  text: string;
  impact: 'positive' | 'negative' | 'neutral';
  points: number;
}

export type Outcome = 'APPROVED' | 'COUNTER_OFFER' | 'MANUAL_REVIEW' | 'REJECTED';

export interface Offer {
  amount: number;
  termMonths: number;
  rate: number;
  monthlyPayment: number;
  overpayment: number;
}

/** Вариант контрпредложения из перебора сетки «сумма × срок × обеспечение» */
export interface Alternative {
  title: string;
  offer: Offer;
  umbrella: boolean;
  pd: number;
  dscr: number;
}

export interface Decision {
  outcome: Outcome;
  /** Балл обученной скоркарты (WoE + логрегрессия) */
  score: number;
  /** Вероятность дефолта за 12 месяцев */
  pd: number;
  riskClass: 'A' | 'B' | 'C' | 'D';
  /** Во сколько раз поток бизнеса покрывает платежи по кредитам */
  dscr: number;
  maxAmountByDscr: number;
  reasons: Reason[];
  stopFactors: string[];
  limit: number;
  offer?: Offer;
  alternatives: Alternative[];
  advice: string[];
  policyVersion: string;
  modelVersion: string;
  decidedBy: 'auto' | 'underwriter';
  /** Расчёт предварительный: банк не видит счёт клиента, в заявке попросят выписку (advice[0] — текст для клиента) */
  needsStatement?: boolean;
}

export interface AppEvent {
  at: number;
  from: AppStatus | null;
  to: AppStatus;
  actor: string;
  note?: string;
}

export interface LoanApplication {
  id: string;
  /** Человекочитаемый номер «A-1001» */
  number: string;
  companyInn: string;
  personaId: string;
  productId: ProductId;
  amount: number;
  termMonths: number;
  purpose: string;
  collateral: boolean;
  umbrella: boolean;
  status: AppStatus;
  createdAt: number;
  updatedAt: number;
  events: AppEvent[];
  documents: string[];
  decision?: Decision;
  enrichmentRetries: number;
  source: 'manual' | 'radar' | 'simulator';
  /** Что конвейер узнал из источников на этапе обогащения */
  checks: SourceCheck[];
  /** Решение от 50 млн ₽ предложено одним аналитиком и ждёт второй подписи (принцип четырёх глаз) */
  pendingDecision?: PendingDecision;
}

export interface PendingDecision {
  verdict: 'APPROVE' | 'COUNTER_OFFER';
  amount: number;
  termMonths: number;
  rate?: number;
  comment?: string;
  /** «Андеррайтер Е. Волкова» */
  proposedBy: string;
  at: number;
}

export interface SourceCheck {
  source: string;
  result: string;
  ok: boolean;
}
