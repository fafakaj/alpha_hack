export type Industry = 'horeca' | 'logistics' | 'construction' | 'retail' | 'manufacturing';

export const INDUSTRY_LABEL: Record<Industry, string> = {
  horeca: 'Общепит',
  logistics: 'Логистика',
  construction: 'Строительство',
  retail: 'Розничная торговля',
  manufacturing: 'Производство',
};

/** Компания из реестра (ЕГРЮЛ/ЕГРИП) — приходит из API, фронт не хранит её копию */
export interface Company {
  inn: string;
  ogrn: string;
  name: string;
  form: string;
  okved: string;
  industry: Industry;
  region: string;
  registeredAt: string; // ISO date
  director: string;
  employees: number;
}

export interface RecurringPayment {
  name: string;
  amount: number;
  dayOfMonth: number;
  /** Месяцы (0 = январь), если платёж не ежемесячный */
  months?: number[];
}

/** Демо-компания для лендинга и онбординга: сюжет и типичный запрос (финансовые данные — только в API) */
export interface DemoCompany {
  id: string;
  inn: string;
  shortName: string;
  story: string;
  user: { name: string; role: string };
  demoRequest: { productId: ProductId; amount: number; termMonths: number; purpose: string; collateral?: boolean; collateralValue?: number };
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
  /** Эталонная потеря при дефолте: пороги PD заданы при ней, обеспечение снижает LGD */
  referenceLgd: number;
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
  /** Кредит — аннуитетный платёж; овердрафт — проценты за месяц, если весь лимит занят все 30 дней */
  monthlyPayment: number;
  overpayment: number;
  /** Овердрафт: платежа по графику нет, проценты только за дни в минусе */
  revolving?: boolean;
  /** Овердрафт: проценты за один день на весь лимит */
  dailyInterest?: number;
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
  /** Потери при дефолте с учётом залога и поручительства */
  lgd?: number;
  /** Ожидаемые потери EL = PD × LGD */
  expectedLoss?: number;
  /** Оценка запрошенных условий, если банк предлагает другие */
  requested?: { amount: number; termMonths: number; score: number; riskClass: 'A' | 'B' | 'C' | 'D'; pd: number; dscr: number };
  /** Условия решения (например, «понадобится выписка») */
  conditions: string[];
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
  companyName: string;
  productId: ProductId;
  amount: number;
  termMonths: number;
  purpose: string;
  collateral: boolean;
  collateralValue?: number;
  umbrella: boolean;
  status: AppStatus;
  createdAt: number;
  updatedAt: number;
  events: AppEvent[];
  documents: Array<{ id: string; name: string; kind: string; sha256?: string }>;
  decision?: Decision;
  enrichmentRetries: number;
  source: 'manual' | 'radar' | 'simulator';
  /** Что конвейер узнал из источников на этапе обогащения */
  checks: SourceCheck[];
  /** Отпечаток условий оферты: клиент подписывает именно их */
  offerDigest?: string;
  /** Конвейер не может продвинуть заявку — задержка видна клиенту и аналитику */
  pipelineIssue?: string;
  /** Сколько месяцев покрывает разобранная выписка */
  statementMonths?: number;
}

export interface SourceCheck {
  source: string;
  result: string;
  ok: boolean;
}
