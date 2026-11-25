// Запросы к API (/api/v1), общие для всех приложений. Ошибки — RFC 9457 problem+json → ApiError с понятным текстом.
// Чей токен прикладывать, решает приложение (setAuth): кабинет клиента не знает о токене сотрудника, бэк-офис — о токене клиента.
import { readAiStream, type AiStreamOptions } from './aiStream';

export const BASE = '/api/v1';

export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

export interface AuthProvider {
  /** Токен для этого метода; null — метод открытый */
  token(path: string): Promise<string | null>;
  /** Сервер ответил 401. true — токен обновлён, запрос стоит повторить один раз */
  expired(path: string): boolean;
}

let auth: AuthProvider = { token: () => Promise.resolve(null), expired: () => false };

export function setAuth(provider: AuthProvider) {
  auth = provider;
}

let actorName = 'Клиент';

/** Кто действует: вход в прототипе упрощён, имя передаётся демо-заголовком (URL-кодированным) */
export function setActor(name: string) {
  actorName = name;
}

async function bearer(path: string): Promise<Record<string, string>> {
  const token = await auth.token(path);
  return token ? { Authorization: `Bearer ${token}` } : {};
}

/** Файл под тем же токеном, что и обычные запросы */
export async function requestBlob(path: string): Promise<Blob> {
  const response = await fetch(BASE + path, { headers: await bearer(path) });
  if (!response.ok) throw new ApiError(`Файл не загрузился: ошибка ${response.status}`, response.status);
  return response.blob();
}

export async function request<T>(method: string, path: string, body?: unknown, extraHeaders?: Record<string, string>, retried = false, stream?: AiStreamOptions<T>): Promise<T> {
  const headers: Record<string, string> = { 'X-Demo-User': encodeURIComponent(actorName), ...extraHeaders };
  if (stream) headers.Accept = 'application/x-ndjson';
  Object.assign(headers, await bearer(path));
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
    throw new ApiError('Нет связи с сервером. Запустите docker compose up', 0);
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
  if (response.status === 401 && auth.expired(path) && !retried) return request<T>(method, path, body, extraHeaders, true, stream);
  if (!response.ok) {
    const problem = data as { detail?: string; title?: string } | undefined;
    throw new ApiError(problem?.detail ?? problem?.title ?? `Ошибка ${response.status}`, response.status);
  }
  return data as T;
}
