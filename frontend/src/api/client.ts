// Тонкий клиент к API бэкенда (/api/v1). Ошибки — RFC 9457 problem+json → ApiError с понятным текстом.
// Кабинет ходит с токеном клиента (ИНН компании внутри токена), бэк-офис — с токеном аналитика.
import type { AppStatus, CreditProduct, Decision, Industry, LoanApplication, Offer, ProductId, Reason, SourceCheck } from '../domain/types';

const BASE = '/api/v1';

export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

// ---------- Токены: клиент (кабинет) и аналитик (бэк-офис), на сессию вкладки ----------
const BANK_TOKEN_KEY = 'alfa-vovremya-bank-token';
const CLIENT_TOKEN_KEY = 'alfa-vovremya-client-token';

function readToken(key: string): string | null {
  try {
    return sessionStorage.getItem(key);
  } catch {
    return null;
  }
}

function writeToken(key: string, token: string | null) {
  try {
    if (token) sessionStorage.setItem(key, token);
    else sessionStorage.removeItem(key);
  } catch {
    // приватный режим — токен живёт до перезагрузки
  }
}

let bankToken: string | null = readToken(BANK_TOKEN_KEY);
let clientToken: string | null = readToken(CLIENT_TOKEN_KEY);

export function hasBankToken(): boolean {
  return bankToken !== null;
}

export function hasClientToken(): boolean {
  return clientToken !== null;
}

/** Событие для стора: токен аналитика выдан или больше не действует */
export const BANK_AUTH_EVENT = 'alfa-bank-auth';
/** Событие для стора: токен клиента истёк — нужно войти снова */
export const CLIENT_AUTH_EVENT = 'alfa-client-auth';

export function setBankToken(token: string | null) {
  bankToken = token;
  writeToken(BANK_TOKEN_KEY, token);
  window.dispatchEvent(new Event(BANK_AUTH_EVENT));
}

export function setClientToken(token: string | null) {
  clientToken = token;
  writeToken(CLIENT_TOKEN_KEY, token);
  if (!token) window.dispatchEvent(new Event(CLIENT_AUTH_EVENT));
}

async function request<T>(method: string, path: string, body?: unknown, extraHeaders?: Record<string, string>): Promise<T> {
  const headers: Record<string, string> = { ...extraHeaders };
  const bankCall = path.startsWith('/backoffice');
  const token = bankCall ? bankToken : clientToken;
  if (token) headers.Authorization = `Bearer ${token}`;
  let payload: BodyInit | undefined;
  if (body instanceof FormData) payload = body;
  else if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
    payload = JSON.stringify(body);
  }
  let response: Response;
  try {
    response = await fetch(BASE + path, { method, headers, body: payload });
  } catch {
    throw new ApiError('Нет связи с сервером. Запустите docker compose up', 0);
  }
  if (response.status === 204) return undefined as T;
  const text = await response.text();
  let data: unknown;
  try {
    data = text ? JSON.parse(text) : undefined;
  } catch {
    data = undefined;
  }
  if (response.status === 401 && bankCall && bankToken) setBankToken(null);
  if (response.status === 401 && !bankCall && clientToken) setClientToken(null);
  if (!response.ok) {
    const problem = data as { detail?: string; title?: string } | undefined;
    throw new ApiError(problem?.detail ?? problem?.title ?? `Ошибка ${response.status}`, response.status);
  }
  return data as T;
}

// ---------- DTO бэкенда ----------

interface ReasonDto {
  code: string;
  text: string;
  points: number;
  impact: 'POSITIVE' | 'NEGATIVE' | 'NEUTRAL';
}

export interface DecisionDto extends Omit<Decision, 'reasons' | 'decidedBy' | 'alternatives' | 'modelVersion' | 'conditions'> {
  reasons: ReasonDto[];
  decidedBy: 'AUTO' | 'UNDERWRITER';
  alternatives?: Decision['alternatives'];
  modelVersion?: string;
  conditions?: string[];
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
  pd?: number;
  why: string[];
  whyNot: string[];
}

export interface RecommendationResult {
  need: ParsedNeed;
  products: ProductRecommendation[];
  nothingFits?: string;
  weights: { fit: number; cost: number; speed: number; noCollateral: number };
  hint?: string;
}

/** Условия андеррайтера: сумма, срок и ставка контроферты */
export interface UnderwriterTerms {
  amount?: number;
  termMonths?: number;
  rate?: number;
}

export interface ApplicationDto {
  id: string;
  number: string;
  companyInn: string;
  companyName?: string;
  product: string;
  productName: string;
  amount: number;
  termMonths: number;
  purpose: string;
  collateral: boolean;
  collateralValue?: number;
  umbrella: boolean;
  source: 'MANUAL' | 'RADAR' | 'SIMULATOR';
  status: AppStatus;
  createdAt: string;
  updatedAt: string;
  enrichmentAttempts: number;
  decision?: DecisionDto;
  history: Array<{ at: string; from?: AppStatus; to: AppStatus; actor: string; note?: string }>;
  documents: Array<{ id: string; fileName: string; kind: string; sizeBytes: number; sha256?: string }>;
  checks?: SourceCheck[];
  offerDigest?: string;
  pipelineIssue?: string;
  statementMonths?: number;
}

export function toDecision(d: DecisionDto): Decision {
  return {
    ...d,
    alternatives: d.alternatives ?? [],
    modelVersion: d.modelVersion ?? '',
    conditions: d.conditions ?? [],
    reasons: d.reasons.map((r): Reason => ({ code: r.code, text: r.text, points: r.points, impact: r.impact.toLowerCase() as Reason['impact'] })),
    decidedBy: d.decidedBy === 'AUTO' ? 'auto' : 'underwriter',
  };
}

export function toApplication(a: ApplicationDto): LoanApplication {
  return {
    id: a.id,
    number: a.number,
    companyInn: a.companyInn,
    companyName: a.companyName ?? '',
    productId: a.product.toLowerCase() as ProductId,
    amount: a.amount,
    termMonths: a.termMonths,
    purpose: a.purpose,
    collateral: a.collateral,
    collateralValue: a.collateralValue,
    umbrella: a.umbrella,
    status: a.status,
    createdAt: Date.parse(a.createdAt),
    updatedAt: Date.parse(a.updatedAt),
    events: a.history.map((h) => ({ at: Date.parse(h.at), from: h.from ?? null, to: h.to, actor: h.actor, note: h.note })),
    documents: a.documents.map((d) => ({ id: d.id, name: d.fileName, kind: d.kind, sha256: d.sha256 })),
    decision: a.decision ? toDecision(a.decision) : undefined,
    enrichmentRetries: a.enrichmentAttempts,
    source: a.source.toLowerCase() as LoanApplication['source'],
    checks: a.checks ?? [],
    offerDigest: a.offerDigest,
    pipelineIssue: a.pipelineIssue,
    statementMonths: a.statementMonths,
  };
}

interface ProductDto extends Omit<CreditProduct, 'id' | 'collateral'> {
  code: string;
  collateral: 'NONE' | 'OPTIONAL' | 'REQUIRED';
}

export function toProduct(p: ProductDto): CreditProduct {
  const { code, collateral, ...rest } = p;
  return { ...rest, id: code.toLowerCase() as ProductId, collateral: collateral.toLowerCase() as CreditProduct['collateral'] };
}

export interface PolicyDto {
  version: string;
  minDscr: number;
  pdCeiling: number;
  lgdUnsecured: number;
  maxLtv: number;
  umbrellaCoverage: number;
  umbrellaFeeRate: number;
  existingDebtStress: number;
  overdraftZeroBalanceDays: number;
  products: ProductDto[];
}

// ---------- Вызовы ----------

export interface SubmitInput {
  productId: ProductId;
  amount: number;
  termMonths: number;
  purpose: string;
  collateral: boolean;
  collateralValue?: number;
  umbrella: boolean;
  source: LoanApplication['source'];
  consents: { creditBureau: boolean; personalData: boolean; taxData: boolean };
}

export interface SimulationInput {
  productId: ProductId;
  amount: number;
  termMonths: number;
  collateral: boolean;
  collateralValue?: number;
  umbrella: boolean;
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
    troughDate: string | null;
  } | null;
  radarOffer: { product: string; amount: number; coversGap: boolean } | null;
  activeOverdraft: { product: string; amount: number; monthlyPayment: number; number: string } | null;
  points: Array<{ date: string; balance: number; isForecast: boolean; payments: string[] }>;
}

export interface CompanyProfileDto {
  registration: { inn: string; ogrn: string; name: string; form: string; okved: string; industry: string; region: string; registeredAt: string; director: string; employees: number };
  businessAgeMonths: number;
  bankSeesTurnover: boolean;
  averageMonthlyTurnover: number;
  balanceToday: number;
}

export interface DemoCompany {
  inn: string;
  name: string;
  shortName: string;
  userName: string;
  userRole: string;
}

export interface ClientMe {
  name: string;
  inn: string;
  companyName: string;
}

export type FeedKind = 'RADAR' | 'STATUS' | 'OFFER' | 'PROGRAM' | 'NEWS' | 'INSIGHT';

export interface FeedItem {
  id: string;
  kind: FeedKind;
  title: string;
  body: string;
  source?: string;
  action?: { label: string; to: string };
  why: string[];
  weight: number;
}

export interface FeedResult {
  items: FeedItem[];
  signals: { industry: string; region: string; businessAgeMonths: number; cashGap: boolean; structuralOutflow: boolean; openApplications: number };
}

export interface FeedTargeting {
  industries?: string[];
  regions?: string[];
  forms?: string[];
  minAgeMonths?: number;
  maxAgeMonths?: number;
  months?: number[];
  productHint?: string;
  boostOnStruggle?: boolean;
}

export interface FeedArticle {
  id: string;
  kind: FeedKind;
  title: string;
  body: string;
  source: string;
  targeting: FeedTargeting;
  active: boolean;
  priority: number;
  updatedAt: string;
  updatedBy?: string;
}

export interface FunnelStep {
  title: string;
  count: number;
  conversionFromPrevious?: number;
}

export interface PilotMetrics {
  since: string;
  radarFunnel: FunnelStep[];
  applicationFunnel: FunnelStep[];
  autoDecisionShare?: number;
  approvalRate?: number;
  bySource: Record<string, number>;
  model: { modelVersion: string; policyVersion: string; scoredApplications: number; psi: number; psiStatus: string; grades: Record<string, number>; averageApprovedPd?: number };
  pipeline: { inPipeline: number; needAttention: number; manualQueue: number; medianMinutesToDecision?: number };
  targets: Array<{ metric: string; target: string; actual: string; met?: boolean }>;
}

export interface BackofficeSnapshot {
  registration: { inn: string; ogrn: string; name: string; form: string; okved: string; industry: string; region: string; registeredAt: string; director: string; employees: number; status: string };
  flags: { massAddress: boolean; taxDebt: boolean; bankrupt: boolean; accountsSuspended: boolean; enforcementDebt: number };
  statements: { revenueLastYear: number; revenuePrevYear: number };
  bureau: { loans: Array<{ creditor: string; balance: number; monthlyPayment: number }>; overdueNow: boolean; overdue30Last12m: number; inquiries30d: number; hasHistory?: boolean };
  account: { balanceToday: number; avgDailyIncome: number; hasStatements: boolean; source: 'RKO' | 'STATEMENT'; statementMonths: number };
  sme?: { included: boolean; category: string };
  collectedAt: string;
}

export interface AssistantAction {
  kind: 'apply' | 'simulator' | 'application';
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

const VERDICT = { APPROVED: 'APPROVE', COUNTER_OFFER: 'COUNTER_OFFER', NEED_INFO: 'REQUEST_INFO', REJECTED: 'REJECT' } as const;

export type Verdict = keyof typeof VERDICT;

export const INDUSTRY_FROM_API: Record<string, Industry> = {
  HORECA: 'horeca',
  LOGISTICS: 'logistics',
  CONSTRUCTION: 'construction',
  RETAIL: 'retail',
  MANUFACTURING: 'manufacturing',
};

export const api = {
  policy: () => request<PolicyDto>('GET', '/policy'),
  demoCompanies: () => request<DemoCompany[]>('GET', '/companies'),

  /** Демо-вход клиента по ИНН: токен с ИНН компании (в целевой версии — Альфа ID / OIDC) */
  clientLogin: async (inn: string) => {
    const r = await request<{ accessToken: string }>('POST', '/auth/demo-login', { inn });
    setClientToken(r.accessToken);
    return request<ClientMe>('GET', '/auth/me');
  },
  clientMe: () => request<ClientMe>('GET', '/auth/me'),
  companyProfile: (inn: string) => request<CompanyProfileDto>('GET', `/companies/${inn}`),

  /** Очередь бэк-офиса: все заявки (только для экранов банка) */
  queue: async () => (await request<ApplicationDto[]>('GET', '/backoffice/applications')).map(toApplication),
  attention: async () => (await request<ApplicationDto[]>('GET', '/backoffice/attention')).map(toApplication),
  backofficeCard: async (id: string) => {
    const r = await request<{ application: ApplicationDto; snapshot?: BackofficeSnapshot }>('GET', `/backoffice/applications/${id}`);
    return { application: toApplication(r.application), snapshot: r.snapshot ?? null };
  },
  restart: async (id: string) => toApplication(await request<ApplicationDto>('POST', `/backoffice/applications/${id}/restart`)),
  metrics: (days = 30) => request<PilotMetrics>('GET', `/backoffice/metrics?days=${days}`),
  feedArticles: () => request<FeedArticle[]>('GET', '/backoffice/feed/articles'),
  saveArticle: (a: FeedArticle) => request<FeedArticle>('PUT', `/backoffice/feed/articles/${encodeURIComponent(a.id)}`, a),
  setArticleActive: (id: string, active: boolean) => request<FeedArticle>('POST', `/backoffice/feed/articles/${encodeURIComponent(id)}/active`, { active }),
  documentUrl: (appId: string, docId: string) => `${BASE}/backoffice/applications/${appId}/documents/${docId}`,
  downloadDocument: async (appId: string, docId: string, fileName: string) => {
    const response = await fetch(`${BASE}/backoffice/applications/${appId}/documents/${docId}`, { headers: bankToken ? { Authorization: `Bearer ${bankToken}` } : {} });
    if (!response.ok) throw new ApiError('Не удалось скачать документ', response.status);
    const url = URL.createObjectURL(await response.blob());
    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    link.click();
    URL.revokeObjectURL(url);
  },
  bankLogin: async (login: string, password: string) => {
    const r = await request<{ accessToken: string }>('POST', '/backoffice/login', { login, password });
    setBankToken(r.accessToken);
  },
  bankMe: () => request<{ name: string; role: string }>('GET', '/backoffice/me'),
  /** Заявки одной компании — кабинет клиента не видит чужие */
  companyApplications: async (inn: string) => (await request<ApplicationDto[]>('GET', `/companies/${inn}/applications`)).map(toApplication),

  simulate: async (inn: string, r: SimulationInput) =>
    toDecision(
      await request<DecisionDto>('POST', `/companies/${inn}/simulations`, {
        product: r.productId.toUpperCase(),
        amount: r.amount,
        termMonths: r.termMonths,
        collateral: r.collateral,
        collateralValue: r.collateral ? r.collateralValue : undefined,
        umbrella: r.umbrella,
      }),
    ),
  cashflow: (inn: string) => request<CashflowDto>('GET', `/companies/${inn}/cashflow`),
  feed: (inn: string) => request<FeedResult>('GET', `/companies/${inn}/feed`),
  feedEvents: (inn: string, events: Array<{ itemId: string; itemKind: FeedKind; type: 'IMPRESSION' | 'CLICK' }>) =>
    request<void>('POST', `/companies/${inn}/feed/events`, { events }),
  recommend: (inn: string, need: { text?: string; purpose?: LoanPurpose; amount?: number; termMonths?: number; collateral?: boolean }) =>
    request<RecommendationResult>('POST', `/companies/${inn}/recommendations`, need),

  submit: async (inn: string, input: SubmitInput, idempotencyKey: string) =>
    toApplication(
      await request<ApplicationDto>(
        'POST',
        `/companies/${inn}/applications`,
        {
          product: input.productId.toUpperCase(),
          amount: input.amount,
          termMonths: input.termMonths,
          purpose: input.purpose,
          collateral: input.collateral,
          collateralValue: input.collateral ? input.collateralValue : undefined,
          umbrella: input.umbrella,
          source: input.source.toUpperCase(),
          consents: input.consents,
        },
        { 'Idempotency-Key': idempotencyKey },
      ),
    ),

  uploadStatement: async (inn: string, id: string, file: File) => {
    const form = new FormData();
    form.append('kind', 'BANK_STATEMENT');
    form.append('file', file);
    return toApplication(await request<ApplicationDto>('POST', `/companies/${inn}/applications/${id}/documents`, form));
  },

  acceptOffer: async (inn: string, id: string) => toApplication(await request<ApplicationDto>('POST', `/companies/${inn}/applications/${id}/offer/accept`)),
  sign: async (inn: string, id: string, offerDigest: string) =>
    toApplication(await request<ApplicationDto>('POST', `/companies/${inn}/applications/${id}/sign`, { offerDigest })),
  cancel: async (inn: string, id: string) => toApplication(await request<ApplicationDto>('POST', `/companies/${inn}/applications/${id}/cancel`)),

  decide: async (id: string, outcome: Verdict, comment: string, terms?: UnderwriterTerms) =>
    toApplication(await request<ApplicationDto>('POST', `/backoffice/applications/${id}/decision`, { verdict: VERDICT[outcome], comment, ...terms })),

  /** Демо-выписка компании в формате 1С (как выгрузка из интернет-банка другого банка) */
  demoStatement: async (inn: string) => {
    const response = await fetch(`${BASE}/demo/statement/${inn}`, { headers: clientToken ? { Authorization: `Bearer ${clientToken}` } : {} });
    if (!response.ok) throw new ApiError('Демо-выписка недоступна на этом стенде', response.status);
    return response.text();
  },
  setFault: (source: string, down: boolean) => request<unknown>('POST', '/demo/faults', { source, mode: down ? 'DOWN' : 'OK' }),
  reset: () => request<void>('POST', '/demo/reset'),

  aiStatus: () => request<{ llmAvailable: boolean; model?: string; mode: string }>('GET', '/ai/status'),
  ask: (inn: string, message: string, history: Array<{ role: 'user' | 'assistant'; content: string }>) =>
    request<AssistantReply>('POST', `/companies/${inn}/assistant`, { message, history }),
  explain: (inn: string, id: string) => request<AiText>('GET', `/companies/${inn}/applications/${id}/explanation`),
  copilot: (id: string) => request<AiPoints>('GET', `/backoffice/applications/${id}/copilot`),
};

export type { Offer };
