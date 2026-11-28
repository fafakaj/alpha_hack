import type { ApplicationDto, AiPoints } from '../../shared/api/client';
import type { ClientOffer } from '../../shared/api/offers';
import { readAiStream, type AiStreamOptions } from '../../shared/api/aiStream';
import type { CollateralType, Offer } from '../../shared/domain/types';

export interface Me {
  id: string;
  name: string;
  organization: string;
}
export const rights = {
  VIEW_APPLICATIONS: 'Просмотр заявок',
  PREPARE_APPLICATIONS: 'Подготовка заявок',
  UPLOAD_DOCUMENTS: 'Загрузка документов',
};
export type Right = keyof typeof rights;
export type MandateStatus = 'PENDING' | 'ACTIVE' | 'REVOKED' | 'EXPIRED';
export interface Mandate {
  id: string;
  companyInn: string;
  companyName?: string;
  companyShortName?: string;
  status: MandateStatus;
  validUntil: string;
  renewal?: { id: string; proposedUntil: string };
  rights: Right[];
}
/** Название клиента, пока доступ действует; нет названия — ИНН */
export function clientName(clients: Mandate[], inn: string): string {
  const row = clients.find(c => c.companyInn === inn && c.status === 'ACTIVE' && c.rights.includes('VIEW_APPLICATIONS'));
  return row?.companyShortName || row?.companyName || `ИНН ${inn}`;
}
/** «Кофейня «Зерно» · ИНН 165…» — название вместе с ИНН, чтобы не спутать однофамильцев */
export function clientLabel(clients: Mandate[], inn: string): string {
  const name = clientName(clients, inn);
  return name === `ИНН ${inn}` ? name : `${name} · ИНН ${inn}`;
}
export interface ClientProfile {
  inn: string;
  ogrn: string;
  name: string;
  form: string;
  region: string;
  okved: string;
}
export interface Step {
  turn: 'AGENT' | 'CLIENT' | 'BANK' | 'NOBODY';
  title: string;
  hint: string;
  yours: boolean;
}
export interface ContactAgreement {
  owner: 'BANK' | 'CLIENT' | 'AGENT';
  channel: string;
  evidence: string;
  promisedAt?: string;
  checkAt?: string;
}
export type Application = Omit<ApplicationDto, 'agent' | 'nextStep'> & {
  nextStep: Step;
  agent: { revision: number };
  submittedAt?: string;
  activeContact?: ContactAgreement;
};
export interface Task {
  application: Application;
  step: Step;
  waitingMinutes: number;
}
export interface Commission {
  trancheNo: number;
  id: string;
  applicationId: string;
  baseAmount: number;
  amount: number;
  accruedAt: string;
  rate: number;
  /** До какого дня банк перечислит по акту за месяц начисления. */
  payoutDue?: string;
}
export interface Note {
  id: string;
  text: string;
  title: string;
  read: boolean;
  applicationId?: string;
  mandateId?: string;
  createdAt: string;
}
export interface Notes {
  unread: number;
  items: Note[];
}

export type AssignedOffer = ClientOffer & {
  companyInn: string;
  collateralType?: CollateralType;
  collateralValue?: number;
};
export interface Check {
  revision: number;
  isStale: boolean;
  retryPending?: boolean;
  gate: string;
  status: string;
  message: string;
  action?: string;
  attempt: number;
}
export interface Checks {
  revision: number;
  token: string;
  items: Check[];
  previous?: Check[];
}
/** Расчёт для агента: условия — только если банк согласен ровно на запрошенное, иначе подсказка без цифр банка (P1). */
export interface Quote {
  outcome: 'PRELIMINARY' | 'AFTER_REVIEW' | 'NOT_ON_THESE_TERMS';
  needsStatement: boolean;
  offer?: Offer | null;
  hint: string;
}
export interface Picks {
  products: { product: string; name: string; eligible: boolean; offer?: Offer | null }[];
  nothingFits?: string;
}
export type Hint = AiPoints;
export class AgentError extends Error {
  constructor(
    public status: number,
    message: string,
  ) {
    super(message);
  }
}
const tokenKey = 'alfa-vovremya-agent-token';
export function getToken() {
  return sessionStorage.getItem(tokenKey);
}
export function saveToken(value: string | null) {
  if (value) sessionStorage.setItem(tokenKey, value);
  else sessionStorage.removeItem(tokenKey);
}
export async function call<T>(
  path: string,
  method = 'GET',
  body?: unknown,
  extra?: Record<string, string>,
  stream?: AiStreamOptions<T>,
): Promise<T> {
  const token = getToken();
  const headers: Record<string, string> = { ...extra };
  if (stream) headers.Accept = 'application/x-ndjson';
  if (token && path !== '/login') headers.Authorization = `Bearer ${token}`;
  const form = body instanceof FormData;
  if (body !== undefined && !form) headers['Content-Type'] = 'application/json';
  let response: Response;
  try {
    response = await fetch(`/api/v1/agent${path}`, {
      method,
      headers,
      signal: stream?.signal,
      body: form ? body : body === undefined ? undefined : JSON.stringify(body),
    });
  } catch {
    stream?.signal.throwIfAborted();
    throw new AgentError(0, 'Нет связи с сервером. Попробуйте ещё раз.');
  }
  if (!response.ok) {
    if (response.status === 401 && token && token === getToken() && path !== '/login') {
      saveToken(null);
      window.dispatchEvent(new Event('agent-session-ended'));
    }
    const problem = await response.json().catch(() => ({}));
    throw new AgentError(response.status, problem.detail ?? problem.title ?? `Ошибка ${response.status}`);
  }
  if (stream) return readAiStream(response, stream);
  return response.status === 204 ? (undefined as T) : (response.json() as Promise<T>);
}
export const appPath = (inn: string, id: string) => `/clients/${encodeURIComponent(inn)}/applications/${encodeURIComponent(id)}`;
export const appUrl = (a: Pick<Application, 'companyInn' | 'id'>) => `/agent${appPath(a.companyInn, a.id)}`;
