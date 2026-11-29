// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { ProductsGate } from '../src/shared/ui/LayoutParts';
import { Notifications } from '../src/shared/ui/Notifications';
import { AgentPlanSummary } from '../src/shared/ui/AgentPlanSummary';
import { Alternatives, DecisionPassport, paymentCushion, RiskStats } from '../src/shared/ui/DecisionPassport';
import { allProducts, productById } from '../src/shared/domain/products';
import type { Decision } from '../src/shared/domain/types';

afterEach(() => { cleanup(); vi.unstubAllGlobals(); sessionStorage.clear(); });

it('J15-R3. Каталог можно загрузить повторно после разрыва связи', async () => {
  const http = vi.fn().mockRejectedValueOnce(new Error('offline')).mockResolvedValueOnce(Response.json([
    { code: 'GROWTH', name: 'Развитие', collateral: 'OPTIONAL' },
  ]));
  vi.stubGlobal('fetch', http);
  render(<ProductsGate><h1>Кредитные продукты</h1></ProductsGate>);
  expect(screen.getByRole('status').textContent).toContain('Загружаем продукты банка');
  await screen.findByRole('alert');
  fireEvent.click(screen.getByRole('button', { name: 'Повторить' }));
  await screen.findByRole('heading', { name: 'Кредитные продукты' });
  expect(productById('growth')).toMatchObject({ name: 'Развитие', collateral: 'optional' });
  expect(allProducts()).toHaveLength(1);
});

it('J15-R3. Открыл уведомления — они прочитаны без кнопок, новое остаётся подсвеченным', async () => {
  const entry = { id: 'notice-1', title: 'Платёж', text: 'Через 3 дня', read: false, applicationId: 'app-1', createdAt: '2026-11-25' };
  const http = vi.fn().mockResolvedValueOnce(Response.json({ unread: 1, items: [entry] })).mockResolvedValueOnce(new Response(null, { status: 204 }))
    .mockResolvedValueOnce(Response.json({ unread: 0, items: [{ ...entry, read: true }] }));
  vi.stubGlobal('fetch', http);
  render(<MemoryRouter><Notifications base="/backoffice" /></MemoryRouter>);
  await screen.findByText('Через 3 дня');
  expect(screen.getByRole('link', { name: 'Открыть заявку' }).getAttribute('href')).toBe('/backoffice/app-1');
  await vi.waitFor(() => expect(http).toHaveBeenCalledTimes(3));
  expect(http.mock.calls[1][0]).toBe('/api/v1/backoffice/notifications/read');
  await screen.findByRole('heading', { name: 'Уведомления · 1 новое' });
  expect(screen.getByText('Через 3 дня').closest('li')?.className).toContain('unread');
  expect(screen.queryByRole('button', { name: 'Прочитать все' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Отметить прочитанным' })).toBeNull();
});

it('J15-R3. После ошибки список уведомлений загружается заново', async () => {
  vi.stubGlobal('fetch', vi.fn().mockRejectedValueOnce(new Error('offline')).mockResolvedValueOnce(Response.json({ unread: 0, items: [] })));
  render(<MemoryRouter><Notifications base="/backoffice" /></MemoryRouter>);
  await screen.findByRole('alert');
  fireEvent.click(screen.getByRole('button', { name: 'Обновить' }));
  await screen.findByText('Уведомлений пока нет.');
});

const offer = { amount: 200_000, termMonths: 12, rate: 0.2, monthlyPayment: 19000, overpayment: 28000 };
const decision: Decision = {
  outcome: 'COUNTER_OFFER', decidedBy: 'auto', reliability: 'хорошая', dscr: 1.2, maxAmountByDscr: 300_000,
  reasons: [{ code: 'turnover', text: 'Стабильный оборот', impact: 'positive', points: 20 }], stopFactors: [],
  limit: 300_000, offer, alternatives: [{ title: 'Уменьшить сумму', offer, umbrella: false, dscr: 1.45 }],
  advice: ['Рассмотрите меньшую сумму'], policyVersion: '1', modelVersion: '1',
};

it.each([
  { dscr: 0.9, code: 'DSCR_LOW', sign: '−' },
  { dscr: 1.03, code: 'DSCR_THIN', sign: '−' },
  { dscr: 1.25, code: 'DSCR_THIN', sign: '−' }, // округлённое значение чуть ниже порога
  { dscr: 1.25, code: 'DSCR_OK', sign: '+' },
  { dscr: 1.27, code: 'DSCR_OK', sign: '+' },
])('Покрытие $dscr ($code): знак в калькуляторе соответствует порогу', ({ dscr, code, sign }) => {
  const reason = { code, text: 'Покрытие платежей', points: 15, impact: 'positive' as const };
  const result: Decision = { ...decision, outcome: 'REJECTED', dscr, reasons: [reason] };
  render(<><DecisionPassport decision={result} compact /><RiskStats decision={result} /></>);
  const row = screen.getByText(/Покрытие платежей/).closest('li')!;
  expect(row.querySelector('.sign')?.textContent).toBe(sign);
  const below = sign === '−';
  expect(row.textContent?.includes('Ниже минимума банка (×1,25)')).toBe(below);
  expect(screen.getByText('Запас на платежи').nextElementSibling?.classList.contains('warn')).toBe(below);
  expect(paymentCushion(result).includes('хватает с запасом')).toBe(!below);
});

it('Показывает ограничение с нулём баллов среди пяти причин и сохраняет баллы в отчёте аналитика', () => {
  const reasons = Array.from({ length: 5 }, (_, i) => ({ code: `OTHER_${i}`, text: `Фактор ${i}`, points: 20, impact: 'positive' as const }));
  const coverage = { code: 'DSCR_THIN', text: 'Покрытие платежей', points: 0, impact: 'neutral' as const };
  const result = { ...decision, reasons: [...reasons, coverage] };
  const { rerender } = render(<DecisionPassport decision={result} compact />);
  const row = screen.getByText(/Покрытие платежей/).closest('li')!;
  expect(row.closest('ul')?.children).toHaveLength(5);
  expect(row.querySelector('.sign')?.textContent).toBe('−');
  rerender(<DecisionPassport decision={{ ...result, reasons: [{ ...coverage, points: 15, impact: 'positive' }] }} showTech />);
  expect(screen.getByText('+15').closest('li')?.querySelector('.sign')?.textContent).toBe('+');
});

it('J15-R3. Клиент выбирает показанные условия и видит объяснение оценки', () => {
  const pick = vi.fn();
  render(<><DecisionPassport decision={decision} compact /><RiskStats decision={decision} /><Alternatives decision={decision} onPick={pick} /></>);
  expect(screen.getByText('Что повлияло на оценку запрошенной суммы')).toBeTruthy();
  expect(screen.getByText('Стабильный оборот')).toBeTruthy();
  expect(screen.getByText('Запас на платежи по запросу')).toBeTruthy();
  expect(screen.queryByText('+20')).toBeNull();
  fireEvent.click(screen.getByRole('button', { name: 'Выбрать' }));
  expect(pick).toHaveBeenCalledWith(decision.alternatives[0]);
});

it('J2-R17. Клиент видит этап выдачи и причину выбора другого плана агентом', () => {
  render(<AgentPlanSummary plan={[{ no: 1, amount: 200000, month: 0, purpose: 'Склад', document: 'Договор' }]}
    advice={{ advice: 'SINGLE', benefit: 5800, choice: 'DECLINED', reason: 'Поставка по этапам' }} />);
  expect(screen.getByRole('listitem').textContent).toContain('при подписании');
  expect(screen.getByText(/Совет отклонён/).textContent).toContain('Поставка по этапам');
});
