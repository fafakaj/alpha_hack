// Формы ответов бэкенда и перевод в модель экранов. Вызовы — у каждого приложения свои: apps/client/api.ts, apps/bank/api.ts.
import type { PlannedTranche, TrancheAdviceRecord } from './loans';
import type { AvailableApplicationAction } from '../access/actions';
import { PERSONAS } from '../domain/personas';
import type { AppStatus, CollateralType, Decision, LoanApplication, Offer, Pledge, ProductId, Reason, SourceCheck } from '../domain/types';

// ---------- DTO бэкенда ----------

interface ReasonDto {
  code: string;
  text: string;
  points: number;
  impact: 'POSITIVE' | 'NEGATIVE' | 'NEUTRAL';
}

export interface DecisionDto extends Omit<Decision, 'reasons' | 'decidedBy' | 'alternatives' | 'modelVersion'> {
  reasons: ReasonDto[];
  decidedBy: 'AUTO' | 'UNDERWRITER';
  alternatives?: Decision['alternatives'];
  modelVersion?: string;
}

export type LoanPurpose = 'CASH_GAP' | 'INVENTORY' | 'EQUIPMENT' | 'NEW_LOCATION' | 'VEHICLE' | 'REAL_ESTATE' | 'REFINANCE' | 'TENDER' | 'OTHER';

export interface ParsedNeed {
  purpose?: LoanPurpose;
  amount?: number;
  termMonths?: number;
  collateral?: boolean;
  confidence: number;
  missing: string[];
  /** llm — разобрала локальная модель по JSON-схеме, rules — правила, form — выбор плитки */
  source: 'llm' | 'rules' | 'form';
  /** radar — сумму клиент не назвал, её подставил радар по прогнозу разрыва */
  amountSource?: 'radar';
}

export interface ProductRecommendation {
  product: string;
  name: string;
  eligible: boolean;
  score: number;
  approvalChance: number;
  clientValue: number;
  outcome?: Decision['outcome'];
  offer?: Decision['offer'];
  why: string[];
  whyNot: string[];
}

export interface RecommendationResult {
  need: ParsedNeed;
  products: ProductRecommendation[];
  nothingFits?: string;
  weights: { fit: number; cost: number; speed: number; noCollateral: number };
}

/** Условия андеррайтера: сумма, срок и ставка контроферты */
export interface UnderwriterTerms {
  amount?: number;
  termMonths?: number;
  rate?: number;
  /** План траншей в контроферте; нет — прежний с теми же долями */
  tranches?: PlannedTranche[];
}

/** Предпросмотр контроферты: платёж и минимальная ставка — с сервера, problem — почему такие условия не примут */
export interface CounterOfferPreview {
  offer?: Offer;
  minRate: number;
  maxRate: number;
  limit: number;
  problem?: string;
}

export interface ApplicationDto {
  availableActions?: AvailableApplicationAction[];
  agent?: import('../domain/types').ApplicationAgent;
  tranches?: PlannedTranche[];
  trancheAdvice?: TrancheAdviceRecord;
  id: string;
  number: string;
  companyInn: string;
  product: string;
  productName: string;
  amount: number;
  termMonths: number;
  purpose: string;
  collateral: boolean;
  umbrella: boolean;
  collateralType?: CollateralType;
  collateralValue?: number;
  /** Конвейер исчерпал повторы шага (dead letter): с какого момента, причина для банка, текст для клиента */
  delay?: { since: string; reason: string; message: string };
  source: 'MANUAL' | 'RADAR' | 'SIMULATOR';
  status: AppStatus;
  createdAt: string;
  updatedAt: string;
  enrichmentAttempts: number;
  decision?: DecisionDto;
  history: Array<{ at: string; from?: AppStatus; to: AppStatus; actor: string; role?: string; note?: string }>;
  documents: Array<{ id: string; fileName: string; kind: string }>;
  checks?: SourceCheck[];
  pendingDecision?: { verdict: 'APPROVE' | 'COUNTER_OFFER'; amount: number; termMonths: number; rate?: number | null; comment?: string | null; proposedBy: string; at: string; tranches?: PlannedTranche[] | null };
  infoRequest?: { what: string; byAnalyst: boolean; at: string } | null;
}

export function toDecision(d: DecisionDto): Decision {
  return {
    ...d,
    alternatives: d.alternatives ?? [],
    modelVersion: d.modelVersion ?? '',
    reasons: d.reasons.map((r): Reason => ({ code: r.code, text: r.text, points: r.points, impact: r.impact.toLowerCase() as Reason['impact'] })),
    decidedBy: d.decidedBy === 'AUTO' ? 'auto' : 'underwriter',
  };
}

export function toApplication(a: ApplicationDto): LoanApplication {
  return {
    id: a.id,
    number: a.number,
    companyInn: a.companyInn,
    personaId: PERSONAS.find((p) => p.company.inn === a.companyInn)?.id ?? 'unknown',
    productId: a.product.toLowerCase() as ProductId,
    amount: a.amount,
    termMonths: a.termMonths,
    purpose: a.purpose,
    collateral: a.collateral,
    umbrella: a.umbrella,
    pledge: a.collateralType && a.collateralValue !== undefined ? { type: a.collateralType, value: a.collateralValue } : undefined,
    delay: a.delay ? { ...a.delay, since: Date.parse(a.delay.since) } : undefined,
    status: a.status,
    createdAt: Date.parse(a.createdAt),
    updatedAt: Date.parse(a.updatedAt),
    agent: a.agent,
    events: a.history.map((h) => ({ at: Date.parse(h.at), from: h.from ?? null, to: h.to, actor: h.actor, role: h.role, note: h.note })),
    documents: a.documents.map((d) => d.fileName),
    decision: a.decision ? toDecision(a.decision) : undefined,
    enrichmentRetries: a.enrichmentAttempts,
    availableActions: a.availableActions,
    tranches: a.tranches,
    trancheAdvice: a.trancheAdvice,
    source: a.source.toLowerCase() as LoanApplication['source'],
    checks: a.checks ?? [],
    pendingDecision: a.pendingDecision
      ? { ...a.pendingDecision, rate: a.pendingDecision.rate ?? undefined, tranches: a.pendingDecision.tranches ?? undefined, comment: a.pendingDecision.comment ?? undefined, at: Date.parse(a.pendingDecision.at) }
      : undefined,
    infoRequest: a.infoRequest ? { ...a.infoRequest, at: Date.parse(a.infoRequest.at) } : undefined,
  };
}


/** Залог в запросе — парой collateralType + collateralValue, или ничего */
export function pledgeFields(pledge: Pledge | undefined) {
  return pledge ? { collateralType: pledge.type, collateralValue: pledge.value } : {};
}

export interface SubmitInput {
  productId: ProductId;
  amount: number;
  termMonths: number;
  purpose: string;
  collateral: boolean;
  umbrella: boolean;
  /** Обязателен, когда collateral: без оценки сервер вернёт 422 */
  pledge?: Pledge;
  tranches?: PlannedTranche[];
  trancheAdvice?: TrancheAdviceRecord;
  /** Предложение банка, из которого пришёл клиент (J1) */
  offerId?: string;
  source: LoanApplication['source'];
  consents: { creditBureau: boolean; personalData: boolean; taxData: boolean };
}

export interface SimulationInput {
  productId: ProductId;
  amount: number;
  termMonths: number;
  collateral: boolean;
  umbrella: boolean;
  /** С оценкой залога сервер ограничит сумму: maxAmountByCollateral в ответе */
  pledge?: Pledge;
}

export interface CashflowDto {
  averageMonthlyTurnover: number;
  gap: {
    date: string;
    daysAhead: number;
    amount: number;
    causes: Array<{ name: string; amount: number }>;
    suggestedLimit: number;
    structural: boolean;
    recoveryDate: string | null;
  } | null;
  radarOffer: { product: string; amount: number; coversGap: boolean } | null;
  activeOverdraft: { product: string; amount: number; monthlyPayment: number; number: string } | null;
  /** Разрыв есть, а предложения нет: источник для оценки не ответил. Прогноз при этом актуален */
  radarNotice?: string;
  /** Сколько разрыва закрывает действующий овердрафт; нет поля — закрывать нечего */
  coverage?: { gap: number; covered: number; full: boolean };
  points: Array<{ date: string; balance: number; isForecast: boolean; payments: string[] }>;
}

export interface CompanyProfileDto {
  registration: { inn: string; ogrn: string; name: string; form: string; okved: string; region: string; registeredAt: string; director: string; employees: number };
  businessAgeMonths: number;
  bankSeesTurnover: boolean;
  averageMonthlyTurnover: number;
}

export interface AssistantAction {
  kind: 'apply' | 'simulator' | 'application' | 'offers';
  label: string;
  params: Record<string, string>;
}

export interface AssistantReply {
  text: string;
  mode: 'llm' | 'rules';
  model?: string;
  steps: Array<{ tool: string; label: string }>;
  actions: AssistantAction[];
}

export interface AiText {
  text: string;
  mode: 'llm' | 'rules';
  model?: string;
}

export interface AiPoints {
  points: string[];
  mode: 'llm' | 'rules';
  model?: string;
}

/** Снимок данных источников, на котором конвейер принял решение (бэк-офис) */
/** Долг клиента для сводки аналитика: в других банках (БКИ), в нашем банке (выдачи и заявки в работе), эта заявка */
export interface ClientDebtDto {
  bureau: number;
  bank: number;
  requested: number;
  total: number;
}

export interface EnrichmentSnapshotDto {
  registration: { inn: string; name: string; form: string; okved: string; region: string; registeredAt: string; status: 'ACTIVE' | 'LIQUIDATING' };
  flags: { massAddress: boolean; taxDebt: boolean; bankrupt?: boolean; accountsSuspended?: boolean; enforcementDebt?: number };
  statements: { revenueLastYear: number; revenuePrevYear: number };
  bureau: { loans: Array<{ creditor: string; balance: number; monthlyPayment: number }>; overdueNow: boolean; overdue30Last12m: number; inquiries30d: number };
  collectedAt: string;
}

// ---------- Лента: правила на сервере, контент — данные банка ----------

export type FeedKindDto = 'RADAR' | 'STATUS' | 'OFFER' | 'PROGRAM' | 'NEWS' | 'INSIGHT';

export interface FeedItemDto {
  id: string;
  kind: FeedKindDto;
  title: string;
  body: string;
  source?: string;
  action?: { label: string; to: string };
  why: string[];
  weight: number;
}

export interface FeedViewDto {
  signals: string[];
  items: FeedItemDto[];
  /** Пометка, почему нет карточки радара (источник для оценки не ответил) */
  notice?: string;
}

/** START — клиент открыл форму заявки; cardId — канал: start-radar, start-manual, start-simulator */
export type FeedEventKind = 'IMPRESSION' | 'CLICK' | 'DISMISS' | 'APPLY' | 'START';

export interface FeedEventDto {
  cardId: string;
  kind: FeedEventKind;
  applicationId?: string;
}

export interface FeedCardDto {
  id: string;
  kind: FeedKindDto;
  title: string;
  body: string;
  source?: string;
  priority: number;
  enabled: boolean;
  audience: { industries?: string[]; regions?: string[]; forms?: string[]; minAgeMonths?: number; maxAgeMonths?: number; months?: number[] };
  action?: { label: string; to: string };
  boosts: Array<{ signal: string; weight: number; why: string }>;
  startsOn?: string;
  endsOn?: string;
  updatedAt?: string;
  updatedBy?: string;
}

// ---------- Метрики пилота (бэк-офис) ----------

export interface DecisionTimingDto {
  count: number;
  medianSeconds?: number;
  p90Seconds?: number;
}

/** Показатели агента: sent — заявки, которые видел клиент; доли пустые, пока считать не из чего */
export interface AgentStatsDto {
  agentId: string;
  agent: string;
  organization: string;
  sent: number;
  confirmed: number;
  returned: number;
  declined: number;
  waiting: number;
  decided: number;
  approved: number;
  rejected: number;
  disbursed: number;
  disbursedVolume: number;
  commission: number;
  conversion?: number;
  returnRate?: number;
  rejectionRate?: number;
  toConfirm: DecisionTimingDto;
}

export interface PilotMetricsDto {
  generatedAt: string;
  applications: number;
  funnels: Array<{ source: 'RADAR' | 'MANUAL' | 'SIMULATOR'; title: string; shown?: number; clicked?: number; applications: number; decided: number; approved: number; disbursed: number; started: number; sent: number; startToSent?: number }>;
  feed: {
    shown: number;
    clicked: number;
    dismissed: number;
    applications: number;
    clickRate?: number;
    cards: Array<{ cardId: string; title: string; shown: number; clicked: number; dismissed: number; applications: number }>;
  };
  decisions: {
    decided: number;
    auto: number;
    autoShare?: number;
    approved: number;
    counterOffers: number;
    rejected: number;
    approvalRate?: number;
    time: DecisionTimingDto;
    autoTime: DecisionTimingDto;
    manualTime: DecisionTimingDto;
    /** Заявок, побывавших у аналитика, и их доля от поданных */
    manualReviewed: number;
    manualShareOfSubmitted?: number;
  };
  rejectionReasons: Array<{ reason: string; count: number }>;
  attention: {
    manualReview: number;
    needInfo: number;
    stuck: number;
    items: Array<{ id: string; number: string; status: AppStatus; why: string; minutesInStatus: number }>;
  };
  model: { modelVersion: string; windowDays: number; scored: number; psi?: number; level: 'NO_DATA' | 'INSUFFICIENT_DATA' | 'STABLE' | 'WATCH' | 'REVIEW'; smallSample: boolean };
  money: {
    approvedVolume: number;
    disbursedVolume: number;
    rates: Array<{ source: 'RADAR' | 'MANUAL' | 'SIMULATOR'; title: string; approved: number; averageRate?: number }>;
    overdraft: { limits: number; limitVolume: number; daysInMinusShare?: number; averageUsage?: number };
  };
  /** Дополнительность радара: «взяли овердрафт» среди видевших карточку против контрольной группы */
  controlGroup: {
    holdoutPercent: number;
    shownCompanies: number;
    shownTook: number;
    shownRate?: number;
    holdoutCompanies: number;
    holdoutTook: number;
    holdoutRate?: number;
    uplift?: number;
  };
  agentChannel: { total: AgentStatsDto; agents: AgentStatsDto[] };
  trancheAdvice: { shown: number; applied: number; changed: number; declined: number; averageBenefit?: number; declineReasons: Array<{ reason: string; count: number }> };
}
