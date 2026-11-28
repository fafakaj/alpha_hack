import type { PlannedTranche, TrancheAdviceRecord } from '../api/loans';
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
  revenueLastYear?: number;
  revenuePrevYear?: number;
  employees: number;
}

export interface RecurringPayment {
  name: string;
  amount: number;
  dayOfMonth: number;
  /** Месяцы (0 = январь), если платёж не ежемесячный */
  months?: number[];
}

export interface Persona {
  id: string;
  shortName: string;
  story: string;
  user: { name: string; role: string };
  company: Company;
  /** Есть ли у банка выписка по счёту (клиент РКО) */
  hasStatements: boolean;
  /** Что персонаж обычно просит — для демо-кнопки */
  demoRequest?: { productId: ProductId; amount: number; termMonths: number; purpose: string; collateral?: boolean; pledge?: Pledge };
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
  /** Срок решения на витрине («за 2 минуты», «3–5 рабочих дней») */
  decisionTime: string;
  /** Сколько заявку смотрит аналитик — для залогового продукта совпадает с decisionTime (считает сервер) */
  reviewTime: string;
  purposes: string[];
  /** Возобновляемый лимит (овердрафт): проценты за дни в минусе, не аннуитет */
  isRevolving?: boolean;
}

export type AppStatus =
  | 'DRAFT'
  | 'AWAITING_CLIENT'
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
  /** Овердрафт: плата за лимит (в год и в месяц) — платится, даже если лимит не занят */
  limitFeePerYear?: number;
  limitFeePerMonth?: number;
  /** До какого момента клиент может принять условия (ISO); просроченную оферту сервер не примет */
  validUntil?: string;
  tranches?: PlannedTranche[] | null;
  /** Овердрафт: стоимость лимита, посчитанная сервером; у кредита поля нет */
  revolving?: RevolvingCost;
}

/** Проценты при полностью занятом лимите; плата за лимит — отдельно, totalPerMonth — вместе */
export interface RevolvingCost {
  interestPerDay: number;
  interestPer10Days: number;
  interestPerMonth: number;
  limitFeePerMonth: number;
  totalPerMonth: number;
}

/** Вариант контрпредложения из перебора сетки «сумма × срок × обеспечение» */
export interface Alternative {
  title: string;
  offer: Offer;
  umbrella: boolean;
  /** PD варианта — только в бэк-офисе */
  pd?: number;
  dscr: number;
}

export interface Decision {
  outcome: Outcome;
  /** Надёжность бизнеса словами («хорошая») — то, что клиент видит вместо грейда */
  reliability: string;
  // Внутренняя оценка банка — только в бэк-офисе, клиенту сервер её не отдаёт
  /** Балл обученной скоркарты (WoE + логрегрессия) */
  score?: number;
  /** Вероятность дефолта за 12 месяцев */
  pd?: number;
  riskClass?: 'A' | 'B' | 'C' | 'D';
  /** Во сколько раз поток бизнеса покрывает платежи по кредитам */
  dscr: number;
  maxAmountByDscr: number;
  /** Сколько банк даёт под указанный залог (оценка × LTV); нет залога — нет поля */
  maxAmountByCollateral?: number;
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
  /** Что ограничило сумму контрпредложения: код и текст («лимит овердрафта — до 30% месячного оборота») */
  limitReason?: { code: 'CASHFLOW' | 'TURNOVER' | 'COLLATERAL' | 'CLIENT_LIMIT' | 'PRODUCT_MAX' | 'RISK'; text: string };
  /** Запас на платежи на предложенных условиях (dscr — на запрошенных) */
  offerDscr?: number;
  /** PD предложенных условий — только в бэк-офисе */
  offerPd?: number;
  /** Почему лимит именно такой: потолки суммы, потолок по срокам, граница авторешения. Агенту не отдаётся */
  breakdown?: LimitBreakdown;
}

export type LimitCode = NonNullable<Decision['limitReason']>['code'];

export interface LimitBreakdown {
  /** Потолки на запрошенных сроке и обеспечении; лимит — наименьший из них */
  ceilings: { code: LimitCode; amount: number; basis: string }[];
  binding: LimitCode;
  cap: number;
  /** Потолок на других сроках: от срока зависит платёж, а с ним и сколько выдержит поток */
  byTerm: { termMonths: number; amount: number }[];
  /** Лимит авторешения продукта; 0 — каждую сделку смотрит аналитик */
  productAutoLimit: number;
  /** Обязательства клиента в банке — они входят в лимит авторешения */
  ownExposure: number;
  /** Сколько клиент может получить без человека сейчас */
  autoLimit: number;
  /** С этой суммы (вместе с долгом в банке) решение подписывают два аналитика */
  twoSignaturesFrom: number;
  monthlyCfads: number;
  existingPayments: number;
  maxNewPayment: number;
  stressRate: number;
  minDscr: number;
}

export interface AppEvent {
  role?: string;
  at: number;
  from: AppStatus | null;
  to: AppStatus;
  actor: string;
  note?: string;
}

export interface ApplicationAgent { name: string; organization: string; revision: number; receivesCommission: boolean }

export interface OfferSchedule {
  undrawnFeeRate: number;
  interest: number;
  fee: number;
  payments: Array<{ month: number; principal: number; interest: number; fee: number; total: number }>;
}

export interface LoanApplication {
  offerSchedule?: OfferSchedule | null;
  draftRevision?: number;
  offerId?: string;
  agent?: ApplicationAgent;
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
  source: 'manual' | 'radar' | 'simulator' | 'bank_offer' | 'ai_agent';
  /** Возврат за подачу через ИИ-ассистента: доля и ожидаемая сумма. Нет — не обещан */
  cashbackRate?: number;
  cashbackExpected?: number;
  /** Что конвейер узнал из источников на этапе обогащения */
  checks: SourceCheck[];
  /** Вид и оценка залога, если заявка с залогом */
  pledge?: Pledge;
  /** Конвейер исчерпал повторы шага: заявка ждёт, message — текст для клиента */
  delay?: { since: number; reason: string; message: string };
  /** Решение от 50 млн ₽ предложено одним аналитиком и ждёт второй подписи (принцип четырёх глаз) */
  pendingDecision?: PendingDecision;
  /** Что банк просит загрузить, пока заявка в NEED_INFO: текст аналитика или проверки полноты (нужна выписка) */
  infoRequest?: InfoRequest;
  /** План траншей; нет — одной суммой */
  tranches?: PlannedTranche[];
  trancheAdvice?: TrancheAdviceRecord;
}

export interface InfoRequest {
  what: string;
  byAnalyst: boolean;
  at: number;
}

export type CollateralType = 'REAL_ESTATE' | 'EQUIPMENT';

/** Залог: вид и оценочная стоимость. Лимит под залог считает сервер: недвижимость — до 70% оценки, оборудование — до 50% */
export interface Pledge {
  type: CollateralType;
  value: number;
}

export const COLLATERAL_LABEL: Record<CollateralType, string> = {
  REAL_ESTATE: 'Недвижимость',
  EQUIPMENT: 'Оборудование',
};

export interface PendingDecision {
  tranches?: PlannedTranche[];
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
