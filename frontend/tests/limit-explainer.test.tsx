// @vitest-environment jsdom
import { afterEach, expect, it } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { LimitExplainer } from '../src/apps/client/LimitExplainer';
import type { CreditProduct, Decision, LimitBreakdown } from '../src/shared/domain/types';

afterEach(cleanup);
const breakdown: LimitBreakdown = {
  ceilings: [{ code: 'CASHFLOW', amount: 5_000_000, basis: 'Поток покрывает платёж' }, { code: 'COLLATERAL', amount: 147_000_000, basis: '70% оценки 210 млн' }],
  binding: 'CASHFLOW', cap: 5_000_000, byTerm: [{ termMonths: 36, amount: 5_000_000 }, { termMonths: 120, amount: 8_000_000 }],
  productAutoLimit: 0, ownExposure: 0, autoLimit: 0, twoSignaturesFrom: 10_000_000,
  monthlyCfads: 300_000, existingPayments: 0, maxNewPayment: 250_000, stressRate: 0.3, minDscr: 1.2,
};
const product = { name: 'Под залог', minAmount: 5_000_000, decisionTime: '3–5 дней', reviewTime: '3–5 дней' } as CreditProduct;
const decision = { outcome: 'MANUAL_REVIEW', limit: 5_000_000, stopFactors: [], breakdown } as unknown as Decision;
it('раскрывает потолки, сроки и объяснение роли агента по кнопке', () => {
  render(<LimitExplainer decision={decision} product={product} term={36} />);
  const toggle = screen.getByRole('button', { name: /Почему лимит/ });
  expect(toggle.getAttribute('aria-expanded')).toBe('false');
  expect(screen.queryByText('Через агента')).toBeNull();
  fireEvent.click(toggle);
  expect(toggle.getAttribute('aria-expanded')).toBe('true');
  expect(screen.getByText('70% оценки 210 млн')).toBeTruthy();
  expect(screen.getByText('Через агента')).toBeTruthy();
  expect(screen.getByText('120 мес.')).toBeTruthy();
  fireEvent.click(toggle);
  expect(screen.queryByText('Через агента')).toBeNull();
});
it('отказ по риску не выдаёт расчётный потолок за доступную сумму', () => {
  render(<LimitExplainer decision={{ ...decision, outcome: 'REJECTED', limit: 0, limitReason: { code: 'RISK', text: 'Риск' } }} product={product} term={36} />);
  expect(screen.getByRole('button').textContent).toContain('нет доступной суммы');
});
it('при стоп-факторах не показывает доступный кредит', () => {
  const { container } = render(<LimitExplainer decision={{ ...decision, stopFactors: ['Банкротство'] }} product={product} term={36} />);
  expect(container.innerHTML).toBe('');
});
