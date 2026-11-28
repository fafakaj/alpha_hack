// @vitest-environment jsdom
import { afterEach, expect, it } from 'vitest';
import { cleanup, render, screen } from '@testing-library/react';
import { AgreementLine, DealScheme, DealTaxes, type AgentAgreement } from '../src/shared/ui/AgentDeal';

const agreement: AgentAgreement = {
  number: 'АД-2026/014', signedOn: '2026-09-01', legalName: 'ИП Соколова Ирина Андреевна', inn: '772800000014',
  taxRegime: 'USN_INCOME', taxRate: 0.06, vatExempt: true, rate: 0.005, maxAmount: 150000, payoutDay: 10,
};
afterEach(cleanup);

it('Клиент видит основание работы агента, но не условия его вознаграждения', () => {
  const { container } = render(<DealScheme you="client" agreement={agreement} />);
  expect(screen.getByText('Агентский договор № АД-2026/014')).toBeTruthy();
  expect(screen.getByText('Договора и оплаты между клиентом и агентом нет')).toBeTruthy();
  expect(container.textContent).not.toMatch(/0,5%|150\s000/);
  expect(screen.getByText('вы').parentElement?.textContent).toContain('Клиент');
});

it.each(['client', 'agent', 'bank'] as const)('Карточки связей оформлены одинаково в кабинете %s', (you) => {
  const { container } = render(<DealScheme you={you} />);
  const cards = container.querySelectorAll('.deal-links > li');
  expect(cards).toHaveLength(3);
  expect(new Set(Array.from(cards, card => card.className)).size).toBe(1);
});

it('Агент видит ставку и потолок из своего договора и налог, который платит сам', () => {
  const { container } = render(<><DealScheme you="agent" agreement={agreement} /><DealTaxes agreement={agreement} amount={12500} /></>);
  expect(container.textContent).toMatch(/0,5% выданной суммы, не больше 150\s000\s₽ на заявку/);
  expect(container.textContent).toMatch(/около 750\s₽/);
  expect(container.textContent).toContain('НДС нет');
});

it('Без договора с банком клиента предупреждают не передавать агенту данные', () => {
  render(<AgreementLine />);
  expect(screen.getByText(/Договор агента с банком не найден/)).toBeTruthy();
  cleanup();
  render(<AgreementLine agreement={agreement} />);
  expect(screen.getByText(/договор № АД-2026\/014 от 01\.09\.2026 · ИП Соколова Ирина Андреевна, ИНН 772800000014/)).toBeTruthy();
});
