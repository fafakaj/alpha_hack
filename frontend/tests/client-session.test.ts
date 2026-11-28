// @vitest-environment jsdom
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { api, clearClientSession, CLIENT_AUTH_EVENT, hasBankToken, hasClientToken, request, setBankToken } from '../src/shared/api/client';
import { PERSONAS } from '../src/shared/domain/personas';
import { sessionCached } from '../src/shared/api/sessionCache';

vi.hoisted(() => { vi.stubEnv('VITE_DEMO', 'true'); });

const inn = '9801234567';
const demoInn = PERSONAS[0].company.inn;
const http = vi.fn<typeof fetch>();
const token = (value: string) => Response.json({ accessToken: value, expiresIn: 3600 });

beforeEach(() => {
  http.mockReset();
  vi.stubGlobal('fetch', http);
  sessionStorage.clear();
  setBankToken(null);
  clearClientSession(inn);
  clearClientSession(demoInn);
});
afterEach(() => {
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

it('J16-R5. По регистрации отправляется выбранное согласие, пароль не хранится', async () => {
  http.mockResolvedValueOnce(token('client-access'));
  await api.clientRegister(inn, 'company-secret', true);
  const [url, options] = http.mock.calls[0];
  expect(url).toBe(`/api/v1/companies/${inn}/registration`);
  expect(JSON.parse(options!.body as string)).toEqual({ password: 'company-secret', softBureau: true });
  expect(hasClientToken(inn)).toBe(true);
  expect(JSON.stringify(sessionStorage)).not.toContain('company-secret');
});

it('J5-R1. Истечение токена банка не завершает сессию клиента', async () => {
  http.mockResolvedValueOnce(token('bank-token')).mockResolvedValueOnce(token('client-token'))
    .mockResolvedValueOnce(Response.json({ detail: 'Войдите снова' }, { status: 401 }))
    .mockResolvedValueOnce(Response.json([]));
  await api.bankLogin('analyst', 'bank-secret');
  await api.clientLogin(inn, 'client-secret');
  await expect(api.bankMe()).rejects.toMatchObject({ message: 'Войдите снова', status: 401 });
  expect(hasBankToken()).toBe(false);
  expect(await api.companyApplications(inn)).toEqual([]);
  expect(http.mock.calls[2][1]?.headers).toMatchObject({ Authorization: 'Bearer bank-token' });
  expect(http.mock.calls[3][1]?.headers).toMatchObject({ Authorization: 'Bearer client-token' });
});

it('J16-R5. Кабинет новой компании после 401 запрашивает её пароль', async () => {
  const signIn = vi.fn();
  window.addEventListener(CLIENT_AUTH_EVENT, signIn, { once: true });
  http.mockResolvedValueOnce(token('expired')).mockResolvedValueOnce(new Response('', { status: 401 }));
  await api.clientLogin(inn, 'client-secret');
  await expect(api.companyProfile(inn)).rejects.toMatchObject({ status: 401 });
  expect(signIn.mock.calls[0][0].detail).toBe(inn);
  expect(hasClientToken(inn)).toBe(false);
  expect(http).toHaveBeenCalledTimes(2);
});

it('J15-R3. Два запроса к демо-кабинету ждут один вход', async () => {
  http.mockResolvedValueOnce(token('demo-access')).mockImplementation(async () => Response.json([]));
  await Promise.all([api.companyApplications(demoInn), api.companyApplications(demoInn)]);
  expect(http.mock.calls.map(([url]) => url)).toEqual([
    `/api/v1/companies/${demoInn}/session`, `/api/v1/companies/${demoInn}/applications`, `/api/v1/companies/${demoInn}/applications`,
  ]);
});

it('J15-R3. Клиенту видна причина отказа API и ошибка соединения', async () => {
  http.mockResolvedValueOnce(Response.json({ title: 'Некорректная сумма' }, { status: 422 }))
    .mockRejectedValueOnce(new TypeError('offline'));
  await expect(request('GET', '/products')).rejects.toMatchObject({ message: 'Некорректная сумма', status: 422 });
  await expect(request('GET', '/products')).rejects.toMatchObject({ status: 0 });
});

it('J15-R3. Каталог повторно загружается после истечения срока кэша', async () => {
  vi.useFakeTimers();
  const loader = vi.fn().mockResolvedValueOnce(['old']).mockResolvedValueOnce(['new']);
  expect(await Promise.all([sessionCached('catalog', loader), sessionCached('catalog', loader)])).toEqual([['old'], ['old']]);
  await vi.advanceTimersByTimeAsync(59_999);
  expect(await sessionCached('catalog', loader)).toEqual(['old']);
  await vi.advanceTimersByTimeAsync(1);
  expect(await sessionCached('catalog', loader)).toEqual(['new']);
  expect(loader).toHaveBeenCalledTimes(2);
});

it('J15-R3. Сбой загрузки не мешает следующей попытке', async () => {
  const loader = vi.fn().mockRejectedValueOnce(new Error('offline')).mockResolvedValueOnce(['catalog']);
  await expect(sessionCached('catalog', loader)).rejects.toThrow('offline');
  expect(await sessionCached('catalog', loader)).toEqual(['catalog']);
});
