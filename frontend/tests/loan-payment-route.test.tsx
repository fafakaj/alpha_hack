// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, renderHook, screen, waitFor } from '@testing-library/react';
import { usePolled } from '../src/shared/ui/LoanBits';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { LoanPage } from '../src/apps/client/LoanPage';
import { loansApi } from '../src/shared/api/loans';
import { ApiError } from '../src/shared/api/client';
import { PERSONAS } from '../src/shared/domain/personas';
import * as persona from '../src/shared/state/usePersona';
import { details } from './loan-example';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

it('ответ операции по предыдущему кредиту не меняет текущую карточку', async () => {
  const { result, rerender } = renderHook(({ id }) => usePolled(id, async () => id), { initialProps: { id: 'A' } });
  await waitFor(() => expect(result.current.data).toBe('A'));
  const completeA = result.current.set;
  rerender({ id: 'B' });
  await waitFor(() => expect(result.current.data).toBe('B'));
  act(() => completeA('A'));
  expect(result.current.data).toBe('B');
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
