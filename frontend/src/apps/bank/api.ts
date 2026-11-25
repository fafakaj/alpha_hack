// API бэк-офиса и вход сотрудника. Кабинета клиента здесь нет: у него своё приложение и свой токен.
import { request, setAuth } from '../../shared/api/http';
import { toApplication, type AiPoints, type ApplicationDto, type ClientDebtDto, type CounterOfferPreview, type EnrichmentSnapshotDto, type FeedCardDto, type PilotMetricsDto, type UnderwriterTerms } from '../../shared/api/dto';

// ---------- Вход сотрудника: bearer-токен на сессию вкладки ----------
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

/** Методы под токеном сотрудника: бэк-офис и демо-настройки стенда */
const staffPath = (path: string) => (path.startsWith('/backoffice') && path !== '/backoffice/login') || path.startsWith('/demo/');

setAuth({
  token: (path) => Promise.resolve(staffPath(path) ? bankToken : null),
  expired: (path) => {
    if (staffPath(path) && bankToken) setBankToken(null);
    return false;
  },
});

const VERDICT = { APPROVED: 'APPROVE', COUNTER_OFFER: 'COUNTER_OFFER', NEED_INFO: 'REQUEST_INFO', REJECTED: 'REJECT' } as const;

export type Verdict = keyof typeof VERDICT;

export const api = {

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
  copilot: (id: string) => request<AiPoints>('GET', `/backoffice/applications/${id}/copilot`),
  feedCards: () => request<FeedCardDto[]>('GET', '/backoffice/feed/cards'),
  configureCard: (id: string, enabled: boolean, priority: number) => request<FeedCardDto>('POST', `/backoffice/feed/cards/${id}`, { enabled, priority }),
  metrics: () => request<PilotMetricsDto>('GET', '/backoffice/metrics'),
};
