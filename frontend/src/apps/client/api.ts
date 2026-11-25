// API кабинета клиента и вход в него. Бэк-офиса здесь нет: у него своё приложение, свой токен и свой вход.
import type { AiStreamOptions } from '../../shared/api/aiStream';
import { ApiError, request, requestBlob, setAuth } from '../../shared/api/http';
import { sessionCached } from '../../shared/api/sessionCache';
import {
  pledgeFields,
  toApplication,
  toDecision,
  type AiText,
  type ApplicationDto,
  type AssistantReply,
  type CashflowDto,
  type CompanyProfileDto,
  type DecisionDto,
  type FeedEventDto,
  type FeedViewDto,
  type LoanPurpose,
  type RecommendationResult,
  type SimulationInput,
  type SubmitInput,
} from '../../shared/api/dto';
import { PERSONAS } from '../../shared/domain/personas';

// ---------- Вход клиента в кабинет компании: bearer-токен на ИНН ----------
// Сервер пускает в методы /companies/{inn}/… только с токеном этой компании (8 ч). Токен выдаёт вход по паролю
// (POST /companies/{inn}/session) или регистрация нового кабинета. Пароль не храним: у демо-компаний он общий
// для стенда и подставляется сам — жюри ничего не вводит; свой кабинет при 401 снова спрашивает пароль.
// Токены — в sessionStorage по ИНН.

/** Демо-пароль стенда (CLIENT_DEMO_PASSWORD в .env) — им входят демо-компании */
export const DEMO_PASSWORD: string = import.meta.env.VITE_CLIENT_DEMO_PASSWORD ?? 'alfa-demo';
const DEMO_INNS = new Set(PERSONAS.map((p) => p.company.inn));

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

setAuth({
  token: async (path) => {
    const inn = clientInn(path);
    return inn ? clientToken(inn) : null;
  },
  // Токен клиента истёк или сервер сменил ключи: демо-компания входит заново и повторяет запрос один раз,
  // свой кабинет — снова на вход по паролю
  expired: (path) => {
    const inn = clientInn(path);
    if (!inn) return false;
    saveClientToken(inn, null);
    if (DEMO_INNS.has(inn)) return true;
    window.dispatchEvent(new CustomEvent(CLIENT_AUTH_EVENT, { detail: inn }));
    return false;
  },
});

export const api = {
  companyProfile: (inn: string) => request<CompanyProfileDto>('GET', `/companies/${inn}`),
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
  clientRegister: async (inn: string, password: string) =>
    saveClientToken(inn, await request<AccessToken>('POST', `/companies/${inn}/registration`, { password })),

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

  /** Статус ассистента — из кэша сессии: его спрашивает каждая страница, а меняется он редко */
  aiStatus: () => sessionCached('ai-status', () => request<{ llmAvailable: boolean; model?: string; mode: string }>('GET', '/ai/status')),
  ask: (inn: string, message: string, history: Array<{ role: 'user' | 'assistant'; content: string }>, stream?: AiStreamOptions<AssistantReply>) =>
    request<AssistantReply>('POST', `/companies/${inn}/assistant`, { message, history }, undefined, false, stream),
  explain: (inn: string, id: string) => request<AiText>('GET', `/companies/${inn}/applications/${id}/explanation`),

  feed: (inn: string) => request<FeedViewDto>('GET', `/companies/${inn}/feed`),
  feedEvents: (inn: string, events: FeedEventDto[]) => request<void>('POST', `/companies/${inn}/feed/events`, { events }),
};
