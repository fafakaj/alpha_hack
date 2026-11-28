// Тонкий клиент к API бэкенда (/api/v1). Ошибки — RFC 9457 problem+json → ApiError с понятным текстом.
import type { PlannedTranche, TrancheAdviceRecord } from './loans';
import { sessionCached } from './sessionCache';
import { readAiStream, type AiStreamOptions } from './aiStream';
import { PERSONAS } from '../domain/personas';
import type { AppStatus, CollateralType, Decision, Industry, LoanApplication, Offer, Pledge, ProductId, Reason, SourceCheck } from '../domain/types';

const BASE = '/api/v1';

export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

let actorName = 'Клиент';

/** Кто действует: вход в прототипе отключён, имя передаётся демо-заголовком (URL-кодированным) */
export function setActor(name: string) {
  actorName = name;
}

// ---------- Вход аналитика в бэк-офис: bearer-токен на сессию вкладки ----------
const BANK_TOKEN_KEY = 'alfa-vovremya-bank-token';
let bankToken: string | null = (() => {
  try {
    return sessionStorage.getItem(BANK_TOKEN_KEY);
  } catch {
    return null;
  }
})();

export function hasBankToken(): boolean {
  return bankToken !== null;
}

/** Событие для стора: токен аналитика выдан или больше не действует */
export const BANK_AUTH_EVENT = 'alfa-bank-auth';

export function setBankToken(token: string | null) {
  bankToken = token;
  try {
    if (token) sessionStorage.setItem(BANK_TOKEN_KEY, token);
    else sessionStorage.removeItem(BANK_TOKEN_KEY);
  } catch {
    // приватный режим — токен живёт до перезагрузки
  }
  window.dispatchEvent(new Event(BANK_AUTH_EVENT));
}

// ---------- Вход клиента в кабинет компании: bearer-токен на ИНН ----------
// Сервер пускает в методы /companies/{inn}/… только с токеном этой компании (8 ч). Токен выдаёт вход по паролю
// (POST /companies/{inn}/session) или регистрация нового кабинета. Пароль не храним: у демо-компаний он общий
// для стенда и подставляется сам — жюри ничего не вводит; свой кабинет при 401 снова спрашивает пароль.
// Токены — в sessionStorage по ИНН, отдельно от токена аналитика.

/** Демо-пароль стенда (CLIENT_DEMO_PASSWORD в .env) — им входят демо-компании */
export const DEMO_PASSWORD: string = import.meta.env.VITE_CLIENT_DEMO_PASSWORD ?? 'alfa-demo';
const DEMO_INNS = new Set(import.meta.env.VITE_DEMO === 'true' ? PERSONAS.map((p) => p.company.inn) : []);

const CLIENT_TOKENS_KEY = 'alfa-vovremya-client-tokens';
interface ClientToken {
  token: string;
  /** Когда истекает, мс; за минуту до срока считаем истёкшим */
  expiresAt: number;
}
interface AccessToken {
  accessToken: string;
  expiresIn: number;
}
const clientTokens: Record<string, ClientToken> = (() => {
  try {
    return JSON.parse(sessionStorage.getItem(CLIENT_TOKENS_KEY) ?? '{}') as Record<string, ClientToken>;
  } catch {
    return {};
  }
})();
const pendingDemoLogins = new Map<string, Promise<string>>();

/** Событие для стора: кабинет компании требует входа по паролю (токена нет или он истёк) */
export const CLIENT_AUTH_EVENT = 'alfa-client-auth';

function saveClientToken(inn: string, t: AccessToken | null) {
  if (t) clientTokens[inn] = { token: t.accessToken, expiresAt: Date.now() + t.expiresIn * 1000 };
  else delete clientTokens[inn];
  try {
    sessionStorage.setItem(CLIENT_TOKENS_KEY, JSON.stringify(clientTokens));
  } catch {
    // приватный режим — токены живут до перезагрузки
  }
}

/** ИНН компании, если метод — кабинет клиента (/companies/{inn}/…, кроме входа и регистрации) */
function clientInn(path: string): string | null {
  const m = /^\/companies\/(\d{10}|\d{12})(\/|$|\?)/.exec(path);
  return m && !/\/(session|registration)$/.test(path) ? m[1] : null;
}

export function clearClientSession(inn: string): void {
  saveClientToken(inn, null);
}

/** Есть действующий токен кабинета этой компании */
export function hasClientToken(inn: string): boolean {
  const saved = clientTokens[inn];
  return saved !== undefined && saved.expiresAt - 60_000 > Date.now();
}

/** Вход по паролю; токен сохраняется. 401 — неверный пароль или кабинета ещё нет */
async function clientLogin(inn: string, password: string): Promise<void> {
  saveClientToken(inn, await request<AccessToken>('POST', `/companies/${inn}/session`, { password }));
}

/** Токен компании: сохранённый или — у демо-компании — вход демо-паролем; параллельные вызовы ждут один вход */
async function clientToken(inn: string): Promise<string> {
  if (hasClientToken(inn)) return clientTokens[inn].token;
  if (!DEMO_INNS.has(inn)) {
    window.dispatchEvent(new CustomEvent(CLIENT_AUTH_EVENT, { detail: inn }));
    throw new ApiError('Войдите в кабинет компании', 401);
  }
  let pending = pendingDemoLogins.get(inn);
  if (!pending) {
    pending = clientLogin(inn, DEMO_PASSWORD)
      .then(() => clientTokens[inn].token)
      .finally(() => pendingDemoLogins.delete(inn));
    pendingDemoLogins.set(inn, pending);
  }
  return pending;
}

/** Компания выбрана (лендинг, демо-панель, сохранённая сессия): у демо-компании сразу входим демо-паролем */
export function startClientSession(inn: string): void {
  if (DEMO_INNS.has(inn)) void clientToken(inn).catch(() => undefined);
}

/** Файл под тем же токеном, что и обычные запросы */
export async function requestBlob(path: string): Promise<Blob> {
  const headers: Record<string, string> = {};
  const inn = clientInn(path);
  if (inn) headers.Authorization = `Bearer ${await clientToken(inn)}`;
  else if (bankToken) headers.Authorization = `Bearer ${bankToken}`;
  const response = await fetch(BASE + path, { headers });
  if (!response.ok) throw new ApiError(`Файл не загрузился: ошибка ${response.status}`, response.status);
  return response.blob();
}

export async function request<T>(method: string, path: string, body?: unknown, extraHeaders?: Record<string, string>, retried = false, stream?: AiStreamOptions<T>): Promise<T> {
  const headers: Record<string, string> = { 'X-Demo-User': encodeURIComponent(actorName), ...extraHeaders };
  if (stream) headers.Accept = 'application/x-ndjson';
  // Имитация времени по кредиту — демо-метод, но под токеном аналитика
  const bankCall = path.startsWith('/backoffice') || path.startsWith('/demo/');
  if (bankCall && bankToken) headers.Authorization = `Bearer ${bankToken}`;
  const inn = clientInn(path);
  if (inn) headers.Authorization = `Bearer ${await clientToken(inn)}`;
  let payload: BodyInit | undefined;
  if (body instanceof FormData) payload = body;
  else if (body !== undefined) {
    headers['Content-Type'] = 'application/json';
    payload = JSON.stringify(body);
  }
  let response: Response;
  try {
    response = await fetch(BASE + path, { method, headers, body: payload, signal: stream?.signal });
  } catch {
    stream?.signal.throwIfAborted();
    throw new ApiError('Нет связи с сервером. Проверьте подключение и повторите запрос.', 0);
  }
  if (response.status === 204) return undefined as T;
  if (response.ok && stream) return readAiStream(response, stream);
  const text = await response.text();
  let data: unknown;
  try {
    data = text ? JSON.parse(text) : undefined;
  } catch {
    data = undefined;
  }
  if (response.status === 401 && bankCall && bankToken) setBankToken(null);
  // Токен клиента истёк или сервер сменил ключи: демо-компания входит заново и повторяет запрос один раз,
  // свой кабинет — снова на вход по паролю
  if (response.status === 401 && inn) {
    saveClientToken(inn, null);
    if (!retried && DEMO_INNS.has(inn)) return request<T>(method, path, body, extraHeaders, true, stream);
    window.dispatchEvent(new CustomEvent(CLIENT_AUTH_EVENT, { detail: inn }));
  }
  if (!response.ok) {
    const problem = data as { detail?: string; title?: string } | undefined;
    const fallback = response.status === 403
      ? (bankCall && !data ? 'Банковский шлюз ограничил доступ. Проверьте адрес кабинета и подключение к банковской сети.' : 'У вашей роли нет прав на это действие.')
      : response.status === 401 ? 'Войдите в кабинет повторно.' : response.status >= 500 ? 'Сервер временно недоступен. Повторите запрос.' : `Ошибка ${response.status}`;
    throw new ApiError(problem?.detail ?? problem?.title ?? fallback, response.status);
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
  tranches?: PlannedTranche[];
  amount?: number;
  termMonths?: number;
  rate?: number;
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
  offerSchedule?: LoanApplication['offerSchedule'];
  draftRevision?: number;
  offerId?: string;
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
  source: 'MANUAL' | 'RADAR' | 'SIMULATOR' | 'BANK_OFFER' | 'AI_AGENT';
  status: AppStatus;
  cashbackRate?: number | null;
  cashbackExpected?: number | null;
  createdAt: string;
  updatedAt: string;
  enrichmentAttempts: number;
  decision?: DecisionDto;
  history: Array<{ at: string; from?: AppStatus; to: AppStatus; actor: string; role?: string; note?: string }>;
  documents: Array<{ id: string; fileName: string; kind: string }>;
  checks?: SourceCheck[];
  pendingDecision?: { tranches?: PlannedTranche[]; verdict: 'APPROVE' | 'COUNTER_OFFER'; amount: number; termMonths: number; rate?: number | null; comment?: string | null; proposedBy: string; at: string };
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
    offerSchedule: a.offerSchedule,
    id: a.id,
    number: a.number,
    companyInn: a.companyInn,
    personaId: PERSONAS.find((p) => p.company.inn === a.companyInn)?.id ?? a.companyInn,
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
    tranches: a.tranches,
    trancheAdvice: a.trancheAdvice,
    draftRevision: a.draftRevision,
    offerId: a.offerId,
    source: a.source.toLowerCase() as LoanApplication['source'],
    cashbackRate: a.cashbackRate ?? undefined,
    cashbackExpected: a.cashbackExpected ?? undefined,
    checks: a.checks ?? [],
    pendingDecision: a.pendingDecision
      ? { ...a.pendingDecision, rate: a.pendingDecision.rate ?? undefined, comment: a.pendingDecision.comment ?? undefined, at: Date.parse(a.pendingDecision.at) }
      : undefined,
    infoRequest: a.infoRequest ? { ...a.infoRequest, at: Date.parse(a.infoRequest.at) } : undefined,
  };
}

// ---------- Вызовы ----------

/** Залог в запросе — парой collateralType + collateralValue, или ничего */
function pledgeFields(pledge: Pledge | undefined) {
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
  registration: { inn: string; ogrn: string; name: string; form: string; okved: string; industry: string; synthetic?: boolean; region: string; registeredAt: string; director: string; employees: number };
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
  registration: { inn: string; name: string; form: 'ООО' | 'ИП'; okved: string; industry: Uppercase<Industry>; region: string; registeredAt: string; status: 'ACTIVE' | 'LIQUIDATING' };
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
  trancheAdvice: { shown: number; applied: number; changed: number; declined: number; averageBenefit?: number; declineReasons: Array<{ reason: string; count: number }> };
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
}

const VERDICT = { APPROVED: 'APPROVE', COUNTER_OFFER: 'COUNTER_OFFER', NEED_INFO: 'REQUEST_INFO', REJECTED: 'REJECT' } as const;

export type Verdict = keyof typeof VERDICT;

// ---------- ИИ-ассистент ----------

/** Строка досье ИИ-ассистента: значение и откуда оно; missing — без этого банк заявку не рассмотрит */
export interface DossierField { key: string; label: string; value?: string | null; source: string; missing: boolean }
export interface AiCashbackTerms { rate: number; maxAmount: number; expected?: number | null }
export interface AiAgentFileReading { fileName: string; statement: boolean; attached: boolean; summary: string; problem?: string | null }

interface AiAgentReplyDto {
  text: string;
  steps: string[];
  questions: string[];
  draft?: ApplicationDto | null;
  dossier: DossierField[];
  file?: AiAgentFileReading | null;
  ready: boolean;
  cashback?: AiCashbackTerms | null;
  /** guard — сообщение не о кредите: модель не вызывалась, досье не менялось */
  mode: 'llm' | 'rules' | 'guard';
  model?: string | null;
}
export type AiAgentReply = Omit<AiAgentReplyDto, 'draft'> & { draft?: LoanApplication };

export interface AiAgentOverview {
  promo?: AiCashbackTerms | null;
  applications: LoanApplication[];
  cashbacks: Array<{ applicationId: string; number: string; trancheNo: number; baseAmount: number; rate: number; amount: number; accruedAt: string }>;
  cashbackTotal: number;
}

const toAiReply = (r: AiAgentReplyDto): AiAgentReply => ({ ...r, draft: r.draft ? toApplication(r.draft) : undefined });

export const aiAgentApi = {
  overview: async (inn: string): Promise<AiAgentOverview> => {
    const o = await request<Omit<AiAgentOverview, 'applications'> & { applications: ApplicationDto[] }>('GET', `/companies/${inn}/ai-agent`);
    return { ...o, applications: o.applications.map(toApplication) };
  },
  dossier: async (inn: string, id: string) => toAiReply(await request<AiAgentReplyDto>('GET', `/companies/${inn}/ai-agent/dossiers/${id}`)),
  /** Сообщение и/или файл: выписку 1С/CSV агент прочитает сразу и приложит к досье */
  say: async (inn: string, id: string, message: string, file?: File) => {
    const form = new FormData();
    if (message) form.append('message', message);
    if (file) form.append('file', file);
    return toAiReply(await request<AiAgentReplyDto>('POST', `/companies/${inn}/ai-agent/dossiers/${id}/messages`, form));
  },
};

export const api = {
  companyProfile: (inn: string) => request<CompanyProfileDto>('GET', `/companies/${inn}`),

  /** Очередь бэк-офиса: все заявки (только для экранов банка) */
  queue: async () => (await request<ApplicationDto[]>('GET', '/backoffice/applications')).map(toApplication),
  bankLogin: async (login: string, password: string) => {
    const r = await request<{ accessToken: string }>('POST', '/backoffice/login', { login, password });
    setBankToken(r.accessToken);
  },
  /** Карточка заявки для аналитика: заявка + снимок источников */
  backofficeApplication: async (id: string) => {
    const r = await request<{ application: ApplicationDto; snapshot?: EnrichmentSnapshotDto; debt?: ClientDebtDto }>('GET', `/backoffice/applications/${id}`);
    return { application: toApplication(r.application), snapshot: r.snapshot ?? null, debt: r.debt ?? null };
  },
  bankMe: () => request<{ name: string; role: string; roles: string[] }>('GET', '/backoffice/me'),
  /** Заявки одной компании — кабинет клиента не видит чужие */
  companyApplications: async (inn: string) => (await request<ApplicationDto[]>('GET', `/companies/${inn}/applications`)).map(toApplication),

  simulate: async (inn: string, r: SimulationInput) =>
    toDecision(
      await request<DecisionDto>('POST', `/companies/${inn}/simulations`, {
        product: r.productId.toUpperCase(),
        amount: r.amount,
        termMonths: r.termMonths,
        collateral: r.collateral,
        umbrella: r.umbrella,
        ...pledgeFields(r.collateral ? r.pledge : undefined),
      }),
    ),
  cashflow: (inn: string) => request<CashflowDto>('GET', `/companies/${inn}/cashflow`),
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
          umbrella: input.umbrella,
          ...pledgeFields(input.collateral ? input.pledge : undefined),
          source: input.source.toUpperCase(),
          consents: input.consents,
          tranches: input.tranches,
          trancheAdvice: input.trancheAdvice,
          offerId: input.offerId,
        },
        { 'Idempotency-Key': idempotencyKey },
      ),
    ),

  /** Вход в кабинет по паролю (демо-компании — DEMO_PASSWORD) */
  clientLogin,
  /** Новый кабинет: регистрация сразу входит. 409 — кабинет уже есть, 404 — компании нет в реестре */
  clientRegister: async (inn: string, password: string, softBureau = false) =>
    saveClientToken(inn, await request<AccessToken>('POST', `/companies/${inn}/registration`, { password, softBureau })),

  uploadStatement: async (inn: string, id: string, file: File) => {
    const form = new FormData();
    form.append('kind', 'BANK_STATEMENT');
    form.append('file', file);
    return toApplication(await request<ApplicationDto>('POST', `/companies/${inn}/applications/${id}/documents`, form));
  },

  /** Документ по запросу аналитика: скан или фото — «прочее», выгрузку 1С/CSV сервер узнает и разберёт как выписку */
  uploadDocument: async (inn: string, id: string, file: File) => {
    const form = new FormData();
    if (/\.(pdf|jpe?g|png)$/i.test(file.name)) form.append('kind', 'OTHER');
    form.append('file', file);
    return toApplication(await request<ApplicationDto>('POST', `/companies/${inn}/applications/${id}/documents`, form));
  },

  /** Демо-выписка «из другого банка» (1CClientBankExchange, Windows-1251) — байты как есть */
  demoStatement: (inn: string) => requestBlob(`/companies/${inn}/demo-statement`),

  acceptOffer: async (inn: string, id: string) => toApplication(await request<ApplicationDto>('POST', `/companies/${inn}/applications/${id}/offer/accept`)),
  sign: async (inn: string, id: string) => toApplication(await request<ApplicationDto>('POST', `/companies/${inn}/applications/${id}/sign`)),
  cancel: async (inn: string, id: string) => toApplication(await request<ApplicationDto>('POST', `/companies/${inn}/applications/${id}/cancel`)),

  decide: async (id: string, outcome: Verdict, comment: string, terms?: UnderwriterTerms) =>
    toApplication(await request<ApplicationDto>('POST', `/backoffice/applications/${id}/decision`, { verdict: VERDICT[outcome], comment, ...terms })),
  previewCounterOffer: (id: string, terms: UnderwriterTerms) => request<CounterOfferPreview>('POST', `/backoffice/applications/${id}/decision/preview`, terms),
  /** Второй аналитик не подтверждает крупное решение: снимает его с причиной, заявка остаётся у аналитика */
  returnForRework: async (id: string, comment: string) =>
    toApplication(await request<ApplicationDto>('POST', `/backoffice/applications/${id}/decision`, { verdict: 'RETURN_FOR_REWORK', comment })),
  /** Повторить задержанный шаг конвейера (dead letter); 422 — заявка не задержана */
  retryPipeline: async (id: string) => toApplication(await request<ApplicationDto>('POST', `/backoffice/applications/${id}/retry`)),

  setFault: (source: string, down: boolean) => request<unknown>('POST', '/demo/faults', { source, mode: down ? 'DOWN' : 'OK' }),
  reset: () => request<void>('POST', '/demo/reset'),

  /** Статус ассистента — из кэша сессии: его спрашивает каждая страница, а меняется он редко */
  aiStatus: () => sessionCached('ai-status', () => request<{ llmAvailable: boolean; model?: string; mode: string }>('GET', '/ai/status')),
  ask: (inn: string, message: string, history: Array<{ role: 'user' | 'assistant'; content: string }>, stream?: AiStreamOptions<AssistantReply>) =>
    request<AssistantReply>('POST', `/companies/${inn}/assistant`, { message, history }, undefined, false, stream),
  explain: (inn: string, id: string) => request<AiText>('GET', `/companies/${inn}/applications/${id}/explanation`),
  copilot: (id: string) => request<AiPoints>('GET', `/backoffice/applications/${id}/copilot`),

  feed: (inn: string) => request<FeedViewDto>('GET', `/companies/${inn}/feed`),
  feedEvents: (inn: string, events: FeedEventDto[]) => request<void>('POST', `/companies/${inn}/feed/events`, { events }),
  feedCards: () => request<FeedCardDto[]>('GET', '/backoffice/feed/cards'),
  configureCard: (id: string, enabled: boolean, priority: number) => request<FeedCardDto>('POST', `/backoffice/feed/cards/${id}`, { enabled, priority }),
  metrics: () => request<PilotMetricsDto>('GET', '/backoffice/metrics'),
};
