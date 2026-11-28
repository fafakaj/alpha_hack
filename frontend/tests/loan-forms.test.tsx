// @vitest-environment jsdom
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { DrawForm, EarlyRepayment, RestructuringPanel, TranchesPanel } from '../src/shared/ui/LoanServicing';
import { ApiError } from '../src/shared/api/client';
import { loansApi } from '../src/shared/api/loans';
import type { TrancheDto } from '../src/shared/api/loans';
import { details } from './loan-example';

const props = { inn: 'company', details, onDone: vi.fn() };
const tranche = (no: number, status: TrancheDto['status']): TrancheDto => ({
  no, status, amount: 5000, plannedOn: '2026-05-01', purpose: 'Оборудование', document: 'Счёт', documents: [],
});
beforeEach(() => vi.stubGlobal('matchMedia', vi.fn(() => ({ matches: false, addEventListener: vi.fn(), removeEventListener: vi.fn(), addListener: vi.fn(), removeListener: vi.fn() }))));
afterEach(() => { cleanup(); vi.unstubAllGlobals(); vi.restoreAllMocks(); props.onDone.mockClear(); });

it('J2-R5. После перехода к следующему траншу старое разрешение сразу теряет силу', async () => {
  const verify = vi.spyOn(loansApi, 'trancheChecks').mockResolvedValueOnce([{ code: 'OK', passed: true, text: 'Документы есть' }])
    .mockRejectedValueOnce(new Error('Банк недоступен')).mockResolvedValueOnce([{ code: 'BASIS', passed: false, text: 'Добавьте основание' }]);
  const request = vi.spyOn(loansApi, 'requestTranche').mockResolvedValue(details);
  const upload = vi.spyOn(loansApi, 'uploadTrancheDocument').mockResolvedValue(details);
  const panel = render(<TranchesPanel {...props} details={{ ...details, tranches: [tranche(1, 'PLANNED')] }} />);
  await screen.findByText('Документы есть');
  const next = { ...details, tranches: [tranche(1, 'DISBURSED'), tranche(2, 'PLANNED')] };
  panel.rerender(<TranchesPanel {...props} details={next} />);
  const submit = screen.getByRole('button', { name: 'Запросить транш 2' });
  expect(submit.getAttribute('aria-disabled')).toBe('true');
  fireEvent.click(submit);
  await waitFor(() => expect(screen.getAllByText('Банк недоступен').length).toBeGreaterThan(0));
  expect(request).not.toHaveBeenCalled();
  const proof = new File(['%PDF-1.4 report'], 'акт.pdf');
  fireEvent.change(screen.getByLabelText('Траты транша 1'), { target: { files: [proof] } });
  await screen.findByText('Документ загружен');
  expect(upload).toHaveBeenCalledWith('company', 'loan-1', 1, 'USAGE_PROOF', proof);
  panel.rerender(<TranchesPanel {...props} details={{ ...next, loan: { ...next.loan, businessDate: '2026-04-02' } }} />);
  await waitFor(() => expect(screen.getAllByText('Добавьте основание').length).toBeGreaterThan(0));
  expect(verify).toHaveBeenLastCalledWith('company', 'loan-1', 2);
  expect(submit.getAttribute('aria-disabled')).toBe('true');
});

it('Документы транша: неподходящий файл не отправляется, после ошибки можно загрузить правильный', async () => {
  vi.spyOn(loansApi, 'trancheChecks').mockResolvedValue([]);
  const upload = vi.spyOn(loansApi, 'uploadTrancheDocument').mockResolvedValue(details);
  render(<TranchesPanel {...props} details={{ ...details, tranches: [tranche(1, 'PLANNED')] }} />);
  const input = screen.getByLabelText('Основание: Счёт');
  for (const [file, error] of [
    [new File(['date;amount'], 'счёт.csv'), /Неподходящий формат/],
    [new File(['not a pdf'], 'счёт.pdf'), /не похоже на PDF/],
    [new File([new Uint8Array(5 * 1024 * 1024 + 1)], 'счёт.pdf'), /больше 5 МБ/],
  ] as const) {
    fireEvent.change(input, { target: { files: [file] } });
    await screen.findByText(error);
    expect(upload).not.toHaveBeenCalled();
  }
  const valid = new File(['%PDF-1.4 invoice'], 'счёт.pdf');
  fireEvent.change(input, { target: { files: [valid] } });
  await screen.findByText('Документ загружен');
  expect(upload).toHaveBeenCalledExactlyOnceWith('company', 'loan-1', 1, 'BASIS', valid);
});

it('J3-R11. Овердрафт сохраняет сумму и ключ операции после обрыва связи', async () => {
  const draw = vi.spyOn(loansApi, 'draw').mockRejectedValueOnce(new ApiError('Связь прервалась', 0)).mockResolvedValueOnce(details);
  render(<DrawForm {...props} />);
  const amount = screen.getByLabelText('Сумма, ₽') as HTMLInputElement;
  const submit = screen.getByRole('button', { name: 'Занять' });
  // Больше лимита ввести нельзя: поле само становится лимитом, рядом подсказка
  fireEvent.change(amount, { target: { value: '90000' } });
  expect(Number(amount.value.replace(',', '.'))).toBe(props.details.loan.availableLimit);
  expect(screen.getByText(/Больше нельзя: максимум/)).toBeTruthy();
  expect(draw).not.toHaveBeenCalled();
  fireEvent.change(amount, { target: { value: '1500' } });
  fireEvent.click(submit);
  await screen.findByText('Связь прервалась');
  expect(amount.value).toBe('1500');
  await waitFor(() => expect(submit.hasAttribute('disabled')).toBe(false));
  fireEvent.click(submit);
  await screen.findByText('Деньги на счёте');
  expect(draw.mock.calls[1]).toEqual(draw.mock.calls[0]);
  expect(amount.value).toBe('');
});

it('J3-R11. Новая сумма выборки получает свой ключ', async () => {
  const draw = vi.spyOn(loansApi, 'draw').mockRejectedValueOnce(new ApiError('Нет ответа', 503)).mockResolvedValueOnce(details);
  render(<DrawForm {...props} />);
  const field = screen.getByLabelText('Сумма, ₽');
  const submit = screen.getByRole('button', { name: 'Занять' });
  fireEvent.change(field, { target: { value: '1500' } });
  fireEvent.click(submit);
  await screen.findByText('Нет ответа');
  await waitFor(() => expect(submit.hasAttribute('disabled')).toBe(false));
  fireEvent.change(field, { target: { value: '1800' } });
  fireEvent.click(submit);
  await screen.findByText('Деньги на счёте');
  expect(draw.mock.calls.map(args => args[2])).toEqual([1500, 1800]);
  expect(draw.mock.calls[1][3]).not.toBe(draw.mock.calls[0][3]);
});

it('J3-R10. После ошибки запроса изменения графика пользователь может повторить отправку', async () => {
  vi.spyOn(loansApi, 'previewRestructuring').mockResolvedValue({ principal: 20000, paymentsLeft: 9, oldPayment: 500,
    gracePayment: 100, newPayment: 400, oldLastPayment: '2026-12-01', newLastPayment: '2027-12-01' });
  const request = vi.spyOn(loansApi, 'requestRestructuring').mockRejectedValueOnce(new Error('Сервис занят')).mockResolvedValueOnce(details);
  render(<RestructuringPanel {...props} offerId="offer-1" />);
  const reason = screen.getByRole('textbox');
  fireEvent.change(reason, { target: { value: 'Продлить договор' } });
  fireEvent.click(screen.getByRole('button', { name: 'Отправить запрос' }));
  await screen.findByText('Сервис занят');
  expect(screen.getByRole('textbox')).toBe(reason);
  await waitFor(() => expect(screen.getByRole('button', { name: 'Отправить запрос' }).hasAttribute('disabled')).toBe(false));
  fireEvent.click(screen.getByRole('button', { name: 'Отправить запрос' }));
  await screen.findByText('Запрос отправлен, решает аналитик');
  expect(request).toHaveBeenLastCalledWith('company', 'loan-1', 0, 12, 'Продлить договор', 'offer-1');
});

it('J3-R9. Перед досрочным погашением клиент подтверждает показанную сумму', async () => {
  vi.spyOn(loansApi, 'quoteEarly').mockResolvedValue({ businessDate: '2026-04-01', fee: 0, full: true, mode: 'SHORTER_TERM', total: 20110, interest: 110, principal: 20000,
    fromAdvance: 50, saving: 1200, oldPayment: 500, newPayment: 0, oldLastPayment: '2026-12-01', newLastPayment: '2026-04-01', paymentsLeft: 0 });
  const repay = vi.spyOn(loansApi, 'repayEarly').mockResolvedValue(details);
  render(<EarlyRepayment {...props} />);
  fireEvent.click(screen.getByRole('button', { name: 'Рассчитать' }));
  fireEvent.click(await screen.findByRole('button', { name: /Погасить 20/ }));
  await screen.findByText('Погашение принято');
  expect(repay).toHaveBeenCalledWith('company', 'loan-1', null, 'SHORTER_TERM', 20110, expect.any(String), '2026-04-01');
});

it('J2-R12. Новую редакцию плана подписывают по идентификатору из карточки', async () => {
  const sign = vi.spyOn(loansApi, 'signPlan').mockResolvedValue(details);
  render(<TranchesPanel {...props} details={{ ...details,
    tranches: [{ no: 1, amount: 20000, plannedOn: '2026-01-01', status: 'DISBURSED', documents: [], document: 'Договор', purpose: 'Монтаж' }],
    planChange: { id: 'amendment', proposedAt: '2026-04-01', plan: [{ no: 2, amount: 5000, month: 3, purpose: 'Склад', document: 'Акт' }] },
  }} />);
  expect(screen.getByText(/Склад · Акт/)).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Подписать новый план' }));
  await waitFor(() => expect(sign).toHaveBeenCalledWith('company', 'loan-1', 'amendment'));
  await screen.findByText('Новый план подписан');
});
