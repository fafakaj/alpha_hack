// @vitest-environment jsdom
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { api, clearClientSession, setBankToken, type ApplicationDto } from '../src/shared/api/client';
import { loansApi } from '../src/shared/api/loans';
import { offersApi } from '../src/shared/api/offers';

const inn = '9801234567';
const company = '/api/v1/companies/' + inn;
const http = vi.fn<typeof fetch>();
const at = '2026-04-02T14:00:00Z';
const application: ApplicationDto = {
  id: 'a1', number: 'К-1', companyInn: inn, product: 'GROWTH', productName: 'На развитие',
  amount: 200000, termMonths: 12, purpose: 'Расширение', source: 'SIMULATOR', status: 'SUBMITTED',
  collateral: true, collateralType: 'EQUIPMENT', collateralValue: 500000, umbrella: false,
  createdAt: at, updatedAt: at, enrichmentAttempts: 0,
  history: [{ at, to: 'SUBMITTED', actor: 'Директор' }], documents: [{ id: 'f1', fileName: 'счёт.pdf', kind: 'OTHER' }],
};
beforeEach(async () => {
  http.mockReset().mockResolvedValueOnce(Response.json({ accessToken: 'client', expiresIn: 3600 }));
  vi.stubGlobal('fetch', http);
  await api.clientLogin(inn, 'password');
  http.mockClear();
  setBankToken('employee');
});
afterEach(() => { clearClientSession(inn); setBankToken(null); vi.unstubAllGlobals(); });

it('J16. Заявка из калькулятора сохраняет сумму, оценку залога, автора и время', async () => {
  http.mockResolvedValueOnce(Response.json(application));
  const consents = { creditBureau: true, personalData: true, taxData: false };
  const result = await api.submit(inn, { productId: 'growth', amount: 200000, termMonths: 12, purpose: 'Расширение',
    collateral: true, umbrella: false, pledge: { type: 'EQUIPMENT', value: 500000 }, source: 'simulator', consents }, 'key-1');
  const [url, request] = http.mock.calls[0];
  expect(url).toBe(company + '/applications');
  expect(request?.headers).toMatchObject({ Authorization: 'Bearer client', 'Idempotency-Key': 'key-1' });
  expect(JSON.parse(String(request?.body))).toMatchObject({ product: 'GROWTH', source: 'SIMULATOR', amount: 200000, collateralValue: 500000, consents });
  expect(result).toMatchObject({ personaId: inn, amount: 200000, pledge: { type: 'EQUIPMENT', value: 500000 },
    documents: ['счёт.pdf'], events: [{ at: Date.parse(at), actor: 'Директор', to: 'SUBMITTED' }] });
});

it.each([
  ['счёт.PDF', 'OTHER', api.uploadDocument],
  ['выписка.csv', null, api.uploadDocument],
  ['операции.txt', 'BANK_STATEMENT', api.uploadStatement],
] as const)('J16. Документ %s загружается с исходным именем и корректным видом', async (name, kind, send) => {
  http.mockResolvedValueOnce(Response.json(application));
  await send(inn, 'a1', new File(['data'], name));
  const [url, options] = http.mock.calls[0];
  expect(url).toBe(company + '/applications/a1/documents');
  const form = options?.body as FormData;
  expect((form.get('file') as File).name).toBe(name);
  expect(form.get('kind')).toBe(kind);
  expect(options?.headers).not.toHaveProperty('Content-Type');
});

it('J3. Выборка, платёж и досрочное погашение передают ключ и подтверждённую сумму', async () => {
  http.mockImplementation(async () => Response.json({}));
  await loansApi.draw(inn, 'l1', 1200, 'draw-1');
  await loansApi.pay(inn, 'l1', 730, 'pay-1');
  await loansApi.repayEarly(inn, 'l1', null, 'SHORTER_TERM', 475.86, 'early-1');
  expect(http.mock.calls.map(([url, options]) => [url, new Headers(options?.headers).get('Idempotency-Key'), JSON.parse(String(options?.body))])).toEqual([
    [company + '/loans/l1/draws', 'draw-1', { amount: 1200 }],
    [company + '/loans/l1/payments', 'pay-1', { amount: 730 }],
    [company + '/loans/l1/early-repayment', 'early-1', { amount: null, mode: 'SHORTER_TERM', expectedTotal: 475.86 }],
  ]);
});

it('J2. Банк получает именно основание второго транша с указанием компании и назначения', async () => {
  http.mockResolvedValueOnce(Response.json({})).mockResolvedValueOnce(Response.json({}));
  await loansApi.uploadTrancheDocument(inn, 'l1', 2, 'BASIS', new File(['invoice'], 'счёт.pdf'));
  await loansApi.decideTranche('l1', 2, 'REQUEST_INFO', 'Нужна подпись');
  const [[upload, client], [decision, bank]] = http.mock.calls;
  expect(upload).toBe(company + '/loans/l1/tranches/2/documents');
  expect((client?.body as FormData).get('kind')).toBe('BASIS');
  expect((client?.body as FormData).get('file')).toHaveProperty('name', 'счёт.pdf');
  expect(decision).toBe('/api/v1/backoffice/loans/l1/tranches/2/decision');
  expect(bank?.headers).toMatchObject({ Authorization: 'Bearer employee' });
  expect(JSON.parse(String(bank?.body))).toEqual({ verdict: 'REQUEST_INFO', comment: 'Нужна подпись' });
});

it('J3. Экспорт операций клиента и графика банка использует соответствующие сессии', async () => {
  http.mockResolvedValueOnce(new Response('no,date')).mockResolvedValueOnce(new Response(null, { status: 403 }));
  expect(await (await loansApi.exportClient(inn, 'l1', 'operations')).text()).toBe('no,date');
  await expect(loansApi.exportBank('l2', 'schedule')).rejects.toMatchObject({ status: 403 });
  expect(http.mock.calls.map(([url, options]) => [url, new Headers(options?.headers).get('Authorization')])).toEqual([
    [company + '/loans/l1/export?kind=operations', 'Bearer client'], ['/api/v1/backoffice/loans/l2/export?kind=schedule', 'Bearer employee'],
  ]);
});

it('J1. Клиент может получать предложения без согласия на мягкий запрос в бюро', async () => {
  const prefs = { enabled: true, softBureau: false };
  http.mockResolvedValueOnce(Response.json(prefs)).mockResolvedValueOnce(Response.json({ status: 'DISMISSED' }));
  expect(await offersApi.setPreferences(inn, prefs)).toEqual(prefs);
  await offersApi.dismiss(inn, 'offer-2', 'Не подходит срок');
  expect(http.mock.calls.map(([url, options]) => [url, options?.method, JSON.parse(String(options?.body))])).toEqual([
    [company + '/offer-preferences', 'PUT', prefs], [company + '/offers/offer-2/dismiss', 'POST', { reason: 'Не подходит срок' }],
  ]);
});
