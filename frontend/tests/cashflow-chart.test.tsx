// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { CashflowChart } from '../src/shared/ui/CashflowChart';
import type { CashflowForecast, DayPoint } from '../src/shared/domain/cashflow';

const point = (day: number, balance: number, forecast: boolean): DayPoint => ({
  date: new Date(2026, 0, day), balance, forecast, income: 0, outflows: [],
});
const data: CashflowForecast = { history: [point(1, 50000, false), point(2, 20000, false)],
  forecast: [point(3, -10000, true), { ...point(4, 30000, true), outflows: [{ name: 'Аренда', amount: 5000, dayOfMonth: 4 }] }],
  monthlyTurnover: [], gap: { date: new Date(2026, 0, 3), daysAhead: 1, amount: 10000, causes: [], suggestedLimit: 15000 } };

beforeEach(() => vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} }));
afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

it('J15-R5. Дни и причины разрыва на графике доступны с клавиатуры', () => {
  render(<CashflowChart data={data} />);
  const days = screen.getByRole('slider');
  expect(days.getAttribute('aria-valuetext')).toContain('2 января, факт');
  fireEvent.focus(days);
  fireEvent.keyDown(days, { key: 'ArrowRight' });
  expect(days.getAttribute('aria-valuetext')).toContain('3 января, прогноз');
  expect(days.contains(screen.getByText('Уход в минус: 3 января'))).toBe(false);
  fireEvent.keyDown(days, { key: 'End' });
  expect(days.getAttribute('aria-valuetext')).toContain('Аренда');
  fireEvent.keyDown(days, { key: 'Home' });
  fireEvent.keyDown(days, { key: 'ArrowLeft' });
  expect(days.getAttribute('aria-valuenow')).toBe('0');
  fireEvent.keyDown(days, { key: 'Escape' });
  expect(days.getAttribute('aria-valuenow')).toBe('1');
});

it('J15-R3. Пустой прогноз может смениться одной точкой без поломки кабинета', () => {
  const view = render(<CashflowChart data={{ ...data, history: [], forecast: [], gap: null }} />);
  expect(screen.getByText('Данных об остатке пока нет')).toBeTruthy();
  view.rerender(<CashflowChart data={{ ...data, history: [], forecast: [point(1, 0, true)], gap: null }} />);
  const days = screen.getByRole('slider');
  expect(days.getAttribute('aria-valuetext')).toContain('1 января, прогноз');
  expect(days.innerHTML).not.toContain('NaN');
});
