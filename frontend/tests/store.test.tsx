// @vitest-environment jsdom
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { api, CLIENT_AUTH_EVENT, setBankToken } from '../src/shared/api/client';
import { PERSONAS } from '../src/shared/domain/personas';
import { StoreProvider, useBankUser, useStore } from '../src/shared/state/store';
import { useBankCashflow, useCompanyProfile } from '../src/shared/state/usePersona';

const first = PERSONAS[0], second = PERSONAS[1];
const session = (p: typeof first) => ({ personaId: p.id, userName: p.user.name, role: p.user.role });
beforeEach(() => {
  localStorage.clear();
  sessionStorage.clear();
  setBankToken(null);
  vi.spyOn(api, 'aiStatus').mockResolvedValue({ llmAvailable: false, mode: 'rules' });
  vi.spyOn(api, 'companyApplications').mockResolvedValue([]);
  vi.stubGlobal('fetch', vi.fn(async () => Response.json({ accessToken: 'demo-token', expiresIn: 3600 })));
});
afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

it('J16-R5. При выходе удаляется только сессия выбранной компании', async () => {
  const { result } = renderHook(() => useStore(), { wrapper: StoreProvider });
  act(() => result.current.login(session(first)));
  await waitFor(() => expect(api.companyApplications).toHaveBeenCalledWith(first.company.inn));
  act(() => result.current.switchCompany(second.id));
  expect(result.current.persona.company.inn).toBe(second.company.inn);
  expect(JSON.parse(localStorage.getItem('alfa-vovremya-session')!).personaId).toBe(second.id);
  act(() => window.dispatchEvent(new CustomEvent(CLIENT_AUTH_EVENT, { detail: first.company.inn })));
  expect(result.current.session?.personaId).toBe(second.id);
  act(() => result.current.logout());
  expect(localStorage.getItem('alfa-vovremya-session')).toBeNull();
  expect(result.current.session).toBeNull();
});

it('J16-R5. Повреждённая привязка нового кабинета требует входа', async () => {
  localStorage.setItem('alfa-vovremya-session', JSON.stringify({ ...session(first), personaId: 'another', registeredPersona: first }));
  const { result } = renderHook(() => useStore(), { wrapper: StoreProvider });
  await waitFor(() => expect(result.current.online).toBe(true));
  expect(result.current.session).toBeNull();
  expect(api.companyApplications).not.toHaveBeenCalled();
});

it('J5-R1. Ответ о правах старого сотрудника после выхода не возвращает кнопки', async () => {
  const late = Promise.withResolvers<Awaited<ReturnType<typeof api.bankMe>>>();
  vi.spyOn(api, 'bankMe').mockReturnValue(late.promise);
  setBankToken('analyst');
  const { result } = renderHook(() => useBankUser());
  act(() => result.current.logout());
  await act(async () => late.resolve({ name: 'Аналитик', role: 'underwriter', roles: ['underwriter'] }));
  expect(result.current.isUnderwriter).toBe(false);
  expect(result.current.name).toBeNull();
});

it('J15-R3. Ошибка действия сохраняет сообщение и не показывает успех', async () => {
  localStorage.setItem('alfa-vovremya-session', JSON.stringify(session(first)));
  vi.spyOn(api, 'sign').mockRejectedValueOnce(new Error('Условия изменились'));
  const { result } = renderHook(() => useStore(), { wrapper: StoreProvider });
  await act(async () => { await expect(result.current.sign('app-1')).rejects.toThrow('Условия изменились'); });
  expect(result.current.error).toBe('Условия изменились');
  act(() => result.current.clearError());
  expect(result.current.error).toBeNull();
});

it('J16-R4. Кабинет рассчитывает остаток и покрытие разрыва по ответу своего банка', async () => {
  localStorage.setItem('alfa-vovremya-session', JSON.stringify(session(first)));
  const account = first.company;
  vi.spyOn(api, 'companyProfile').mockResolvedValue({ registration: { ...account, industry: 'HORECA' },
    businessAgeMonths: 37, bankSeesTurnover: true, averageMonthlyTurnover: 500_000 });
  vi.spyOn(api, 'cashflow').mockResolvedValue({ averageMonthlyTurnover: 500_000, radarOffer: null, points: [
    { date: '2026-05-01', balance: 15000, isForecast: false, payments: [] },
    { date: '2026-05-02', balance: -5000, isForecast: true, payments: ['Аренда'] },
  ], gap: { date: '2026-05-02', daysAhead: 1, amount: 5000, causes: [{ name: 'Аренда', amount: 20000 }],
    suggestedLimit: 6000, structural: false, recoveryDate: '2026-05-03' }, coverage: { gap: 5000, covered: 5000, full: true },
    activeOverdraft: { product: 'OVERDRAFT', monthlyPayment: 500, number: 'К-1', amount: 10000 } });
  const { result } = renderHook(() => ({ cash: useBankCashflow(), profile: useCompanyProfile() }), { wrapper: StoreProvider });
  await waitFor(() => expect(result.current.profile?.registration.inn).toBe(account.inn));
  expect(result.current.cash.balanceToday).toBe(15000);
  expect(result.current.cash.forecast?.forecast[0].outflows[0].name).toBe('Аренда');
  expect(result.current.cash.activeOverdraft?.number).toBe('К-1');
  expect(result.current.cash.coverage?.full).toBe(true);
});
