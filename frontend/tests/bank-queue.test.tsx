// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { Backoffice } from '../src/apps/bank/Backoffice';
import type { AppStatus } from '../src/shared/domain/types';

const applications = [
  ['1', 'APPROVED'], ['2', 'MANUAL_REVIEW'], ['3', 'VALIDATION'],
  ['4', 'REJECTED'], ['5', 'CANCELLED'], ['6', 'DISBURSED'],
].map(([id, status]) => ({
  id, number: `A-${id}`, status: status as AppStatus, personaId: 'coffee', amount: 500000,
  updatedAt: Number(id), delay: id === '3' ? { reason: 'Нет ответа' } : null,
}));
vi.mock('../src/shared/state/store', () => ({ useStore: () => ({ applications }) }));
vi.mock('../src/shared/domain/products', () => ({ productById: () => ({ name: 'Экспресс-кредит' }) }));

afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

it('Очередь сохраняет приоритет активных заявок и переносит завершённые в соответствующую вкладку', () => {
  vi.stubGlobal('matchMedia', (query: string) => ({ matches: query.includes('prefers-reduced-motion'), addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {} }));
  vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} });
  const view = render(<MemoryRouter><Backoffice /></MemoryRouter>);
  const active = screen.getByRole('region', { name: 'Активные заявки' });
  const archive = screen.getByRole('region', { name: 'Завершённые заявки' });
  const numbers = (region: HTMLElement) => within(region).getAllByRole('rowheader').map(cell => cell.textContent);
  expect(numbers(active)).toEqual(['A-3', 'A-2', 'A-1']);
  expect(numbers(archive)).toEqual(['A-4']);
  for (const [tab, number] of [['Отменена', 'A-5'], ['Деньги на счёте', 'A-6']]) {
    fireEvent.click(within(archive).getByRole('tab', { name: `${tab} (1)` }));
    expect(numbers(archive)).toEqual([number]);
  }
  applications[0].status = 'DISBURSED';
  view.rerender(<MemoryRouter><Backoffice /></MemoryRouter>);
  expect(numbers(active)).toEqual(['A-3', 'A-2']);
  expect(numbers(archive)).toEqual(['A-6', 'A-1']);
  expect(within(archive).getByRole('tab', { name: 'Деньги на счёте (2)', selected: true })).toBeTruthy();
});
