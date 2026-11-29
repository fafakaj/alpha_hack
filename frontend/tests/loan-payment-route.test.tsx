// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { LoanPage } from '../src/apps/client/LoanPage';
import { Loans } from '../src/apps/client/Loans';
import { loansApi } from '../src/shared/api/loans';
import { ApiError } from '../src/shared/api/client';
import { formatMoney } from '../src/shared/domain/loans';
import { PERSONAS } from '../src/shared/domain/personas';
import * as persona from '../src/shared/state/usePersona';
import { details } from './loan-example';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

it.each([true, false])('Закрытый договор открывается из свёрнутого архива (есть просроченный: %s)', async (withOverdue) => {
  vi.spyOn(persona, 'usePersona').mockReturnValue({ persona: PERSONAS[0], businessAgeMonths: 80 });
  vi.stubGlobal('matchMedia', () => ({ matches: false, addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {} }));
  const closed = { ...details.loan, id: 'closed', number: 'К-2', status: 'CLOSED' as const };
  vi.spyOn(loansApi, 'list').mockResolvedValue(withOverdue ? [{ ...details.loan, status: 'OVERDUE' }, closed] : [closed]);
  render(<MemoryRouter><Loans /></MemoryRouter>);
  const toggle = await screen.findByText('Архив закрытых кредитов (1)');
  const archive = toggle.closest('details')!;
  expect(archive.open).toBe(false);
  if (withOverdue) expect(screen.getByRole('link', { name: /К-1$/ }).closest('details')).toBeNull();
  else expect(screen.getByText(/Действующих кредитов нет/)).toBeTruthy();
  fireEvent.click(toggle);
  expect(archive.open).toBe(true);
  const link = screen.getByRole('link', { name: /К-2$/ });
  expect(link.closest('details')).toBe(archive);
  expect(link.getAttribute('href')).toBe('/app/loans/closed');
});

it('Платёж до первой даты виден авансом в договоре и в списке кредитов', async () => {
  vi.stubGlobal('matchMedia', () => ({ matches: false, addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {} }));
  vi.spyOn(persona, 'usePersona').mockReturnValue({ persona: PERSONAS[0], businessAgeMonths: 80 });
  const loan = {
    ...details.loan, product: 'GROWTH', productName: 'Кредит на развитие', revolving: false,
    principalOutstanding: 5_200_000, principalDisbursed: 5_200_000, paymentsPaid: 0, paymentsTotal: 36, advanceBalance: 1_195_910.35,
    nextStep: { title: 'Платёж 28.12.2026', text: 'Из аванса зачтётся 195 910,35 ₽.', amount: 0 },
  };
  vi.spyOn(loansApi, 'get').mockResolvedValue({ ...details, loan, availableActions: [], maxPayment: 4_004_089.65 });
  vi.spyOn(loansApi, 'list').mockResolvedValue([loan]);
  render(<MemoryRouter initialEntries={['/app/loans/loan-1']}><Routes>
    <Route path="/app/loans/:id" element={<LoanPage />} />
    <Route path="/app/loans" element={<Loans />} />
  </Routes></MemoryRouter>);
  const zero = formatMoney(0);
  expect((await screen.findByRole('heading', { name: loan.nextStep.title })).nextElementSibling?.textContent).toBe(zero);
  expect(screen.getByText('Внесено вперёд').nextElementSibling?.textContent).toBe(formatMoney(loan.advanceBalance));
  fireEvent.click(screen.getByRole('link', { name: '← Мои кредиты' }));
  expect((await screen.findByText('Внесено вперёд')).nextElementSibling?.textContent).toBe(formatMoney(loan.advanceBalance));
  expect(screen.getByText('Основной долг').nextElementSibling?.textContent).toBe(formatMoney(loan.principalOutstanding));
  expect(screen.getByText(loan.nextStep.title).nextElementSibling?.textContent).toBe(zero);
  expect(screen.getByText('Погашено платежей по графику: 0 из 36')).toBeTruthy();
  expect(screen.getByRole('progressbar').getAttribute('aria-valuenow')).toBe('0');
});

it('Полоса показывает погашенную часть выданных денег до первого полного платежа по графику', async () => {
  vi.spyOn(persona, 'usePersona').mockReturnValue({ persona: PERSONAS[0], businessAgeMonths: 80 });
  const loan = { ...details.loan, revolving: false, approvedAmount: 1_000_000, principalDisbursed: 400_000,
    principalOutstanding: 300_000, advanceBalance: 30_000, paymentsPaid: 0 };
  vi.spyOn(loansApi, 'list').mockResolvedValue([loan]);
  render(<MemoryRouter><Loans /></MemoryRouter>);
  const bar = await screen.findByRole('progressbar', { name: 'Погашено основного долга' });
  expect(bar.getAttribute('aria-valuenow')).toBe('25');
  expect((bar.firstElementChild as HTMLElement).style.width).toBe('25%');
  expect(screen.getByText(/25\s*%/)).toBeTruthy();
});

it('Овердрафт показывает причину до займа и разрешает погасить занятую сумму', async () => {
  vi.stubGlobal('matchMedia', () => ({ matches: false, addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {} }));
  vi.spyOn(persona, 'usePersona').mockReturnValue({ persona: PERSONAS[0], businessAgeMonths: 80 });
  const reason = 'Долга нет: плату за лимит внесёте в день платежа';
  const drawAction = { code: 'DRAW' as const, allowed: true };
  const unused = {
    ...details, maxPayment: 0,
    loan: { ...details.loan, principalOutstanding: 0, overdraftDebt: 0, overdraftInterestPerDay: 0, availableLimit: details.loan.approvedAmount },
    availableActions: [drawAction, { code: 'PAY' as const, allowed: false, reason }],
  };
  vi.spyOn(loansApi, 'get').mockResolvedValue(unused);
  vi.spyOn(loansApi, 'draw').mockResolvedValue({ ...details, availableActions: [drawAction, { code: 'PAY', allowed: true }] });
  const pay = vi.spyOn(loansApi, 'pay').mockResolvedValue(unused);
  render(<MemoryRouter initialEntries={['/app/loans/loan-1']}><Routes><Route path="/app/loans/:id" element={<LoanPage />} /></Routes></MemoryRouter>);
  const submit = await screen.findByRole('button', { name: 'Внести' });
  expect(submit.getAttribute('aria-disabled')).toBe('true');
  expect(screen.getByText(reason)).toBeTruthy();
  const dailyInterest = screen.getByText('Проценты за день на текущий долг').nextElementSibling!;
  expect(dailyInterest.textContent).toBe(formatMoney(0));
  fireEvent.submit(submit.closest('form')!);
  expect(pay).not.toHaveBeenCalled();
  const drawButton = screen.getByRole('button', { name: 'Занять' });
  fireEvent.change(drawButton.closest('section')!.querySelector('input')!, { target: { value: '20000' } });
  fireEvent.click(drawButton);
  await waitFor(() => expect(submit.hasAttribute('aria-disabled')).toBe(false));
  expect(dailyInterest.textContent).toBe(formatMoney(9.86));
  fireEvent.click(submit);
  await waitFor(() => expect(pay).toHaveBeenCalledWith(PERSONAS[0].company.inn, 'loan-1', 20000, expect.any(String)));
  await waitFor(() => expect(submit.getAttribute('aria-disabled')).toBe('true'));
});

it('J3-R11. Форма платежа на HTTP открывается и повторяет платёж с тем же ключом', async () => {
  const getRandomValues = crypto.getRandomValues.bind(crypto);
  vi.stubGlobal('crypto', { getRandomValues });
  vi.stubGlobal('matchMedia', () => ({ matches: false, addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {} }));
  vi.spyOn(persona, 'usePersona').mockReturnValue({ persona: PERSONAS[0], businessAgeMonths: 80 });
  const data = { ...details, availableActions: [{ code: 'PAY' as const, allowed: true }] };
  vi.spyOn(loansApi, 'get').mockResolvedValue(data);
  const pay = vi.spyOn(loansApi, 'pay').mockRejectedValueOnce(new ApiError('Ответ потерян', 0)).mockResolvedValueOnce(data);
  render(<MemoryRouter initialEntries={['/app/loans/loan-1']}><Routes><Route path="/app/loans/:id" element={<LoanPage />} /></Routes></MemoryRouter>);
  const submit = await screen.findByRole('button', { name: 'Внести' });
  const field = screen.getByLabelText('Сумма, ₽') as HTMLInputElement;
  fireEvent.change(field, { target: { value: '750,50' } });
  fireEvent.click(submit);
  await screen.findByText('Ответ потерян');
  expect(field.value).toBe('750,50');
  await waitFor(() => expect(submit.hasAttribute('disabled')).toBe(false));
  fireEvent.change(field, { target: { value: '750,5' } });
  fireEvent.click(submit);
  await screen.findByText(/Платёж .* принят/);
  expect(pay.mock.calls[0]).toEqual([PERSONAS[0].company.inn, 'loan-1', 750.5, expect.stringMatching(/^[\da-f-]{36}$/)]);
  expect(pay.mock.calls[1]).toEqual(pay.mock.calls[0]);
});
