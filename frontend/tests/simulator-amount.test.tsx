// @vitest-environment jsdom
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { Simulator } from '../src/apps/client/Simulator';

const state = vi.hoisted(() => ({ fresh: true, requests: [] as { amount: number; pledge?: { value: number } }[] }));
vi.mock('../src/shared/domain/products', () => {
  const products = [
    { id: 'secured', name: 'Под залог', minAmount: 5_000_000, maxAmount: 150_000_000, minTerm: 24, maxTerm: 120, collateral: 'required' },
    { id: 'growth', name: 'На развитие', minAmount: 1_000_000, maxAmount: 30_000_000, minTerm: 12, maxTerm: 60, collateral: 'optional' },
  ].map(p => ({ ...p, purposes: ['Развитие'], autoDecisionLimit: 0, reviewTime: '1 день' }));
  return { allProducts: () => products, productById: (id: string) => products.find(p => p.id === id) };
});
vi.mock('../src/shared/state/usePersona', () => ({
  usePersona: () => ({ persona: { company: { inn: 'test' } } }),
  useBankCashflow: () => ({ activeOverdraft: false }),
}));
vi.mock('../src/shared/state/useSimulation', () => ({
  useSimulation: (_inn: string, request: { productId: string; amount: number; pledge?: { value: number } }) => {
    state.requests.push(request);
    const minimum = request.productId === 'secured' ? 5_000_000 : 1_000_000;
    return { fresh: state.fresh, decisionProduct: request.productId, decision: {
      outcome: 'MANUAL_REVIEW', limit: minimum, alternatives: [], reasons: [], advice: [], stopFactors: [], dscr: 1.3,
      offer: { amount: minimum, termMonths: 120, rate: 0.2, monthlyPayment: 100_000, overpayment: 1_000_000 },
    } };
  },
}));
vi.mock('../src/shared/ui/TrancheAdvisor', () => ({ useTrancheAdvice: () => ({}), canSplit: () => false }));
vi.mock('../src/shared/access/Gated', () => ({ GatedSwitch: () => null }));
vi.mock('../src/shared/ui/DecisionPassport', () => ({ DecisionPassport: () => null, outcomeTitle: () => 'Решит аналитик', paymentCushion: () => '', reliability: () => '' }));
vi.mock('../src/shared/ui/CollateralFields', async importOriginal => {
  const original = await importOriginal<typeof import('../src/shared/ui/CollateralFields')>();
  return { ...original, CollateralFields: ({ value, onChange }: { value: { value?: number }; onChange: (v: unknown) => void }) =>
    <input aria-label="Стоимость залога" value={value.value ?? ''} onChange={e => onChange({ type: 'REAL_ESTATE', value: Number(e.target.value) })} /> };
});
// Replace the third-party widget only; LabeledSlider and Simulator handle the real events/state.
vi.mock('@alfalab/core-components/slider-input', () => ({
  SliderInput: ({ label, value, sliderValue, min, max, step, onSliderChange, customInputProps }: any) => <>
    <input aria-label={label} value={value} {...customInputProps} />
    <input aria-label={`Ползунок ${label}`} type="range" value={sliderValue} min={min} max={max} step={step}
      onChange={e => onSliderChange({ value: Number(e.target.value) })} />
  </>,
}));

beforeEach(() => vi.stubGlobal('matchMedia', vi.fn(() => ({ matches: false, addEventListener: vi.fn(), removeEventListener: vi.fn(), addListener: vi.fn(), removeListener: vi.fn() }))));
afterEach(() => { cleanup(); vi.unstubAllGlobals(); state.requests = []; state.fresh = true; });

it.each([true, false])('сохраняет сумму выше 5 млн при свежести ответа %s после ввода залога', fresh => {
  state.fresh = fresh;
  render(<MemoryRouter initialEntries={['/app/simulator?product=secured']}><Simulator /></MemoryRouter>);
  fireEvent.change(screen.getByLabelText('Стоимость залога'), { target: { value: '210000000' } });
  fireEvent.change(screen.getByLabelText('Ползунок Сумма'), { target: { value: '20000000' } });
  expect((screen.getByLabelText('Ползунок Сумма') as HTMLInputElement).value).toBe('20000000');
  expect(state.requests.at(-1)).toMatchObject({ amount: 20_000_000, pledge: { value: 210_000_000 } });
  fireEvent.change(screen.getByLabelText('Сумма'), { target: { value: '35000000' } });
  expect((screen.getByLabelText('Сумма') as HTMLInputElement).value).toBe('35000000');
  expect(state.requests.at(-1)?.amount).toBe(35_000_000);
  fireEvent.change(screen.getByLabelText('Ползунок Срок'), { target: { value: '120' } });
  expect(state.requests.at(-1)?.amount).toBe(35_000_000);
});

it('не сбрасывает запрос на минимум в других продуктах', () => {
  render(<MemoryRouter initialEntries={['/app/simulator?product=growth']}><Simulator /></MemoryRouter>);
  fireEvent.change(screen.getByLabelText('Ползунок Сумма'), { target: { value: '12000000' } });
  expect((screen.getByLabelText('Ползунок Сумма') as HTMLInputElement).value).toBe('12000000');
  expect(state.requests.at(-1)?.amount).toBe(12_000_000);
});
