// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { Apply } from '../src/apps/client/Apply';
import { PERSONAS } from '../src/shared/domain/personas';
import type { TrancheAdvice } from '../src/shared/api/loans';

const response = vi.hoisted(() => ({ advice: undefined as TrancheAdvice | undefined }));
vi.mock('../src/shared/domain/products', () => {
  const product = { id: 'secured', name: 'Кредит под залог', minAmount: 1_000_000, maxAmount: 150_000_000,
    minTerm: 12, maxTerm: 60, collateral: 'required', purposes: ['Развитие'], rateFrom: 0.2 };
  return { allProducts: () => [product], productById: () => product };
});
vi.mock('../src/shared/state/store', () => ({ useStore: () => ({ applications: [], online: true }) }));
vi.mock('../src/shared/state/usePersona', () => ({
  usePersona: () => ({ persona: PERSONAS[0], businessAgeMonths: 36 }),
  useCompanyProfile: () => undefined,
}));
vi.mock('../src/shared/state/useSimulation', () => ({ useSimulation: () => ({ fresh: false }) }));
vi.mock('../src/shared/domain/feed', () => ({ sendFeedEvents: vi.fn() }));
vi.mock('../src/shared/ui/TrancheAdvisor', async importOriginal => ({
  ...await importOriginal<typeof import('../src/shared/ui/TrancheAdvisor')>(),
  useTrancheAdvice: () => ({ advice: response.advice, fresh: !!response.advice }),
  TrancheAdviceCard: () => null,
}));
beforeEach(() => {
  vi.stubGlobal('matchMedia', () => ({ matches: false, addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {} }));
});
afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

it.each(['pending', 'empty', 'suggested'])('Можно выбрать частями и вернуться к одной сумме: %s', state => {
  response.advice = state === 'pending' ? undefined : {
    advice: state === 'empty' ? 'SINGLE' : 'PARTS',
    plan: state === 'empty' ? [] : [
      { no: 1, amount: 6_000_000, month: 0, purpose: 'Первый этап', document: 'Договор' },
      { no: 2, amount: 4_000_000, month: 3, purpose: 'Второй этап', document: 'Акт' },
    ],
    interestSingle: 0, interestParts: 0, undrawnFee: 0, benefit: 0, reasons: [], isExample: true,
  };
  render(<MemoryRouter initialEntries={['/app/apply/secured?amount=10000000&term=36']}>
    <Routes><Route path="/app/apply/:productId" element={<Apply />} /></Routes>
  </MemoryRouter>);
  const choices = within(screen.getByRole('group', { name: 'Как получить деньги' }));
  expect(choices.getAllByRole('radio')).toHaveLength(2);
  expect(choices.queryByRole('checkbox')).toBeNull();
  const parts = choices.getByRole('radio', { name: 'Частями, под этапы' }) as HTMLInputElement;
  const single = choices.getByRole('radio', { name: 'Одной суммой' }) as HTMLInputElement;
  expect(parts.disabled).toBe(false);
  fireEvent.click(parts);
  expect(parts.checked).toBe(true);
  expect(single.checked).toBe(false);
  expect(screen.getByRole('group', { name: 'Транш 2' })).toBeTruthy();
  const months = screen.getAllByRole('spinbutton', { name: 'Через, мес.' }) as HTMLInputElement[];
  expect(months[1].value).toBe('0');
  fireEvent.change(months[1], { target: { value: '3' } });
  expect(months[1].value).toBe('3');
  fireEvent.click(single);
  expect(single.checked).toBe(true);
  expect(parts.checked).toBe(false);
  expect(screen.queryByRole('group', { name: 'Транш 2' })).toBeNull();
});
