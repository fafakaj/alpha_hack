// Тонкий клиент к API бэкенда (/api/v1). Ошибки — RFC 9457 problem+json → ApiError с понятным текстом.
import { PERSONAS } from '../domain/personas';
import type { AppStatus, Decision, LoanApplication, ProductId, Reason } from '../domain/types';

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

async function request<T>(method: string, path: string, body?: unknown, extraHeaders?: Record<string, string>): Promise<T> {
  const headers: Record<string, string> = { 'X-Demo-User': encodeURIComponent(actorName), ...extraHeaders };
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

interface DecisionDto extends Omit<Decision, 'reasons' | 'decidedBy'> {
  reasons: ReasonDto[];
  decidedBy: 'AUTO' | 'UNDERWRITER';
}

export interface ApplicationDto {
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
  source: 'MANUAL' | 'RADAR' | 'SIMULATOR';
  status: AppStatus;
  createdAt: string;
  updatedAt: string;
  enrichmentAttempts: number;
  decision?: DecisionDto;
  history: Array<{ at: string; from?: AppStatus; to: AppStatus; actor: string; note?: string }>;
  documents: Array<{ id: string; fileName: string; kind: string }>;
}

function toDecision(d: DecisionDto): Decision {
  return {
    ...d,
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
    status: a.status,
    createdAt: Date.parse(a.createdAt),
    updatedAt: Date.parse(a.updatedAt),
    events: a.history.map((h) => ({ at: Date.parse(h.at), from: h.from ?? null, to: h.to, actor: h.actor, note: h.note })),
    documents: a.documents.map((d) => d.fileName),
    decision: a.decision ? toDecision(a.decision) : undefined,
    enrichmentRetries: a.enrichmentAttempts,
    source: a.source.toLowerCase() as LoanApplication['source'],
  };
}

// ---------- Вызовы ----------

export interface SubmitInput {
  productId: ProductId;
  amount: number;
  termMonths: number;
  purpose: string;
  collateral: boolean;
  umbrella: boolean;
  source: LoanApplication['source'];
}

export interface CompanyProfileDto {
  registration: { inn: string; ogrn: string; name: string; form: string; okved: string; region: string; registeredAt: string; director: string; employees: number };
  businessAgeMonths: number;
  bankSeesTurnover: boolean;
  averageMonthlyTurnover: number;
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

export const api = {
  companyProfile: (inn: string) => request<CompanyProfileDto>('GET', `/companies/${inn}`),

  allApplications: async () => (await request<ApplicationDto[]>('GET', '/backoffice/applications')).map(toApplication),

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
          source: input.source.toUpperCase(),
          consents: { creditBureau: true, personalData: true, taxData: true },
        },
        { 'Idempotency-Key': idempotencyKey },
      ),
    ),

  uploadStatement: async (id: string, file: File) => {
    const form = new FormData();
    form.append('kind', 'BANK_STATEMENT');
    form.append('file', file);
    return toApplication(await request<ApplicationDto>('POST', `/applications/${id}/documents`, form));
  },

  acceptOffer: async (id: string) => toApplication(await request<ApplicationDto>('POST', `/applications/${id}/offer/accept`)),
  sign: async (id: string) => toApplication(await request<ApplicationDto>('POST', `/applications/${id}/sign`)),
  cancel: async (id: string) => toApplication(await request<ApplicationDto>('POST', `/applications/${id}/cancel`)),

  decide: async (id: string, outcome: Verdict, comment: string) =>
    toApplication(await request<ApplicationDto>('POST', `/backoffice/applications/${id}/decision`, { verdict: VERDICT[outcome], comment })),

  setFault: (source: string, down: boolean) => request<unknown>('POST', '/demo/faults', { source, mode: down ? 'DOWN' : 'OK' }),
  reset: () => request<void>('POST', '/demo/reset'),

  aiStatus: () => request<{ llmAvailable: boolean; model?: string; mode: string }>('GET', '/ai/status'),
  ask: (inn: string, message: string, history: Array<{ role: 'user' | 'assistant'; content: string }>) =>
    request<AssistantReply>('POST', `/companies/${inn}/assistant`, { message, history }),
  explain: (id: string) => request<AiText>('GET', `/applications/${id}/explanation`),
  copilot: (id: string) => request<AiPoints>('GET', `/backoffice/applications/${id}/copilot`),
};
