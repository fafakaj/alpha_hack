// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, renderHook, screen, waitFor } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { TrancheAdviceCard, TranchePlanEditor, useTrancheAdvice } from '../src/shared/ui/TrancheAdvisor';
import type { PlannedTranche, TrancheAdvice } from '../src/shared/api/loans';

const plan: PlannedTranche[] = [
  { no: 1, amount: 6_000_000, month: 0, purpose: 'Корпус', document: 'Договор' },
  { no: 2, amount: 4_000_000, month: 3, purpose: 'Отделка', document: 'Акт' },
];
const advice: TrancheAdvice = { advice: 'PARTS', plan, isExample: true, interestSingle: 20000, interestParts: 15000,
  undrawnFee: 500, benefit: 4500, reasons: ['Работы выполняются по этапам'] };
afterEach(() => { cleanup(); vi.unstubAllGlobals(); vi.useRealTimers(); });

it('J2-R20. Карточка сообщает о показе один раз, включая повтор при сетевой ошибке', async () => {
  vi.useFakeTimers();
  let intersect: (entries: { isIntersecting: boolean }[]) => void = () => {};
  const disconnect = vi.fn();
  vi.stubGlobal('IntersectionObserver', class {
    constructor(cb: typeof intersect) { intersect = cb; }
    observe() {} disconnect = disconnect;
  });
  const record = vi.fn().mockRejectedValueOnce(new Error('offline')).mockResolvedValue(undefined);
  render(<TrancheAdviceCard inn="company" advice={advice} recordImpression={record} />);
  expect(screen.getByText(/Выгоднее частями/)).toBeTruthy();
  expect(screen.getByText('Работы выполняются по этапам')).toBeTruthy();
  act(() => intersect([{ isIntersecting: false }]));
  expect(record).not.toHaveBeenCalled();
  await act(async () => intersect([{ isIntersecting: true }]));
  await act(() => vi.advanceTimersByTimeAsync(1000));
  expect(record).toHaveBeenCalledTimes(2);
  expect(record.mock.calls[1]).toEqual(record.mock.calls[0]);
  expect(disconnect).toHaveBeenCalled();
});

it('J2-R11 J2-R8. Сравнение показывает проценты по каждому плану, плату и итоговую выгоду', () => {
  vi.stubGlobal('IntersectionObserver', class { observe() {} disconnect() {} });
  render(<TrancheAdviceCard inn="company" advice={advice} recordImpression={vi.fn().mockResolvedValue(undefined)} />);
  for (const [label, amount] of [
    ['Проценты одной суммой', '20 000 ₽'], ['Проценты частями', '15 000 ₽'],
    ['Плата за невыбранное', '500 ₽'], ['Выгода частями', '4 500 ₽'],
  ]) {
    const value = screen.getByText(label).nextElementSibling;
    expect(value?.tagName).toBe('DD');
    expect(value?.textContent?.replace(/\s/g, ' ')).toBe(amount);
  }
});

it('J2-R15. Клиент задаёт этапы вручную, первый месяц фиксирован', () => {
  vi.stubGlobal('matchMedia', () => ({ matches: false, addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {} }));
  function Editor() {
    const [rows, setRows] = useState(plan);
    return <TranchePlanEditor plan={rows} onChange={setRows} amount={10_000_000} purpose="Этап" />;
  }
  render(<Editor />);
  const months = screen.getAllByRole('spinbutton', { name: 'Через, мес.' }) as HTMLInputElement[];
  expect(months[0].disabled).toBe(true);
  fireEvent.change(months[1], { target: { value: '5' } });
  expect(months[1].value).toBe('5');
  fireEvent.click(screen.getByRole('button', { name: 'Добавить транш' }));
  expect(screen.getByRole('group', { name: 'Транш 3' })).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Убрать последний' }));
  expect(screen.queryByRole('group', { name: 'Транш 3' })).toBeNull();
});

it('J2-R13. Овердрафт не запрашивает совет, для поэтапного кредита приходит расчёт', async () => {
  const fetchAdvice = vi.fn().mockResolvedValue(advice);
  const { result, rerender } = renderHook(({ product }: { product: 'growth' | 'overdraft' }) =>
    useTrancheAdvice('company', product, 10_000_000, 36, 'Корпус', 0.2, null, false, fetchAdvice),
    { initialProps: { product: 'overdraft' as 'growth' | 'overdraft' } });
  expect(fetchAdvice).not.toHaveBeenCalled();
  rerender({ product: 'growth' });
  await waitFor(() => expect(result.current.advice).toBe(advice));
  expect(fetchAdvice.mock.calls[0][1]).toMatchObject({ product: 'GROWTH', amount: 10_000_000 });
});
