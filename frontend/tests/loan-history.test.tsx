// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { LoanOfApplication, LoanProgress, LoanTables, SignalList } from '../src/shared/ui/LoanBits';
import { loansApi, type LoanDetailsDto } from '../src/shared/api/loans';
import { details } from './loan-example';

afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('J15-R3. Клиент видит ближайшие платежи и может раскрыть весь график', async () => {
  const schedule: LoanDetailsDto['schedule'] = Array.from({ length: 12 }, (_, i) => ({
    no: i + 1, dueOn: `2026-${String(i + 1).padStart(2, '0')}-01`,
    total: 500, principal: 400, interest: 100, fee: 0, paid: i < 3 ? 500 : 0, state: i < 3 ? 'PAID' : 'PLANNED',
  }));
  const download = vi.fn().mockRejectedValue(new Error('Файл временно недоступен'));
  render(<><LoanProgress loan={details.loan} /><LoanTables details={{ ...details, schedule }} download={download} /></>);
  const grid = within(screen.getByRole('region', { name: 'График платежей' }));
  expect(grid.getAllByRole('row')).toHaveLength(9);
  fireEvent.click(screen.getByRole('button', { name: 'Показать все 12' }));
  expect(grid.getAllByRole('row')).toHaveLength(13);
  fireEvent.click(screen.getByRole('button', { name: 'Свернуть' }));
  expect(grid.getAllByRole('row')).toHaveLength(9);
  fireEvent.click(screen.getAllByRole('button', { name: 'Скачать CSV' })[0]);
  expect((await screen.findByRole('alert')).textContent).toBe('Файл временно недоступен');
  expect(download).toHaveBeenCalledWith('schedule');
});

it('J3-R12. У операции, разрешённой к сторно, доступна исходная запись', () => {
  const reverse = vi.fn();
  const row: LoanDetailsDto['operations'][number] = { no: 1, businessDate: '2026-04-01', at: '2026-04-01', id: 'op-1',
    kind: 'PAYMENT', canReverse: true, amount: 500, principal: 400, interest: 100, fee: 0, penalty: 0, actor: 'Клиент' };
  render(<LoanTables details={{ ...details, operations: [row] }} download={vi.fn()} onReverse={reverse} />);
  fireEvent.click(screen.getByRole('button', { name: 'Сторнировать' }));
  expect(reverse.mock.calls[0][0]).toMatchObject({ id: row.id, amount: 500 });
});

it('J3-R13. Сигнал объясняет риск и следующее действие', () => {
  render(<SignalList signals={[{ code: 'TEST', level: 'RED', message: 'Не хватает денег на платёж', advice: 'Пополните счёт',
    raisedAt: '2026-04-01T00:00:00Z', raisedOn: '2026-04-01' }]} />);
  const signals = within(screen.getByRole('list', { name: 'Сигналы по кредиту' }));
  expect(signals.getByText(/Риск:/)).toBeTruthy();
  expect(signals.getByText('Пополните счёт')).toBeTruthy();
});

it('J15-R3. По выдаче клиент открывает договор своей заявки', async () => {
  const list = vi.spyOn(loansApi, 'list').mockResolvedValue([details.loan]);
  render(<MemoryRouter><LoanOfApplication inn="company" applicationId={details.loan.applicationId} /></MemoryRouter>);
  const link = await screen.findByRole('link', { name: 'График и платежи' });
  expect(link.getAttribute('href')).toBe('/app/loans/loan-1');
  expect(list).toHaveBeenCalledWith('company');
});
