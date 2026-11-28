// @vitest-environment jsdom
import { act, cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { AnimatedNumber, CountUp, Reveal } from '../src/shared/ui/Motion';
import { LiveTracker } from '../src/shared/ui/LiveTracker';
import { stageOf } from '../src/shared/domain/status';
import type { LoanApplication } from '../src/shared/domain/types';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); vi.useRealTimers(); });
const reduce = (matches: boolean) => vi.stubGlobal('matchMedia', () => ({ matches }));

it('J15-R3. Сумма доходит до точного значения даже при остановке кадров в фоновой вкладке', () => {
  vi.useFakeTimers();
  reduce(false);
  let visible!: (entries: { isIntersecting: boolean }[]) => void;
  const disconnect = vi.fn();
  vi.stubGlobal('IntersectionObserver', class {
    constructor(callback: typeof visible) { visible = callback; }
    observe() {}
    disconnect = disconnect;
  });
  const schedule = vi.fn<(_: FrameRequestCallback) => number>().mockReturnValue(5);
  const cancel = vi.fn();
  vi.stubGlobal('requestAnimationFrame', schedule);
  vi.stubGlobal('cancelAnimationFrame', cancel);
  const view = render(<CountUp to={250} suffix=" ₽" />);
  act(() => visible([{ isIntersecting: false }]));
  expect(schedule).not.toHaveBeenCalled();
  act(() => visible([{ isIntersecting: true }]));
  act(() => schedule.mock.calls[0][0](performance.now() + 50));
  expect(schedule).toHaveBeenCalledTimes(2);
  act(() => vi.advanceTimersByTime(1600));
  expect(screen.getByText('250 ₽')).toBeTruthy();
  view.unmount();
  expect(disconnect).toHaveBeenCalled();
  expect(cancel).toHaveBeenCalledWith(5);
});

it('J15-R5. При сниженной анимации счётчик сразу показывает обновлённую сумму', () => {
  reduce(true);
  const view = render(<Reveal><CountUp to={12} suffix=" ₽" /></Reveal>);
  expect(screen.getByText('12 ₽')).toBeTruthy();
  view.rerender(<Reveal><CountUp to={24} suffix=" ₽" /></Reveal>);
  expect(screen.getByText('24 ₽')).toBeTruthy();
});

it('J15-R3. Изменение суммы заканчивается на последнем значении', () => {
  vi.useFakeTimers();
  reduce(false);
  const format = (n: number) => n.toFixed(0) + ' ₽';
  const view = render(<AnimatedNumber value={100} format={format} />);
  view.rerender(<AnimatedNumber value={200} format={format} />);
  act(() => vi.advanceTimersByTime(400));
  view.rerender(<AnimatedNumber value={350} format={format} />);
  act(() => vi.advanceTimersByTime(1500));
  expect(screen.getByText('350 ₽')).toBeTruthy();
});

const app: LoanApplication = {
  id: 'app-1', number: 'А-1', companyInn: 'first', personaId: 'coffee', productId: 'overdraft', amount: 500_000,
  termMonths: 12, purpose: 'Кассовый разрыв', collateral: false, umbrella: false, status: 'ENRICHMENT',
  createdAt: 0, updatedAt: 0, documents: [], events: [], checks: [{ source: 'Реестр', result: 'Компания действует', ok: true }],
  enrichmentRetries: 1, source: 'manual',
};
it('J15-R3. Трекер показывает повтор БКИ и реальную причину задержки', () => {
  reduce(true);
  vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} });
  const view = render(<LiveTracker app={app} shown={stageOf(app)} bkiDown />);
  expect(screen.getByText(/повторяем запрос \(попытка 2\)/)).toBeTruthy();
  expect(screen.getByText('Компания действует')).toBeTruthy();
  const stalled = { ...app, delay: { since: 1, reason: 'BKI', message: 'Банк повторит проверку' } };
  view.rerender(<LiveTracker app={stalled} shown={stageOf(stalled)} bkiDown />);
  expect(screen.getByText('Банк повторит проверку')).toBeTruthy();
});
it('J15-R5. При выдаче виден конечный статус, анимацию можно отключить', () => {
  reduce(true);
  vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} });
  const view = render(<LiveTracker app={app} shown={stageOf(app)} bkiDown={false} />);
  const issued = { ...app, status: 'DISBURSED' as const };
  view.rerender(<LiveTracker app={issued} shown={stageOf(issued)} bkiDown={false} />);
  expect(view.container.querySelector('[aria-live="polite"]')?.textContent).toBe('Деньги на счёте');
  expect(view.container.querySelector('.mascot-jump')).toBeNull();
});

it('Празднование выдачи убирается после плавного исчезновения и не запускается от обновления данных', () => {
  vi.useFakeTimers();
  reduce(false);
  vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} });
  const view = render(<LiveTracker app={app} shown={stageOf(app)} bkiDown={false} />);
  const issued = { ...app, status: 'DISBURSED' as const };
  view.rerender(<LiveTracker app={issued} shown={stageOf(issued)} bkiDown={false} />);
  const overlay = view.container.querySelector('.mascot-jump')!;
  expect(overlay.querySelector('img')?.getAttribute('src')).toBe('/mascot/alfakot-confetti.webp');
  act(() => vi.advanceTimersByTime(5000));
  expect(view.container.querySelector('.mascot-jump')).toBeTruthy();
  act(() => vi.advanceTimersByTime(600));
  expect(view.container.querySelector('.mascot-jump')).toBeNull();
  view.rerender(<LiveTracker app={{ ...issued, updatedAt: 2 }} shown={stageOf(issued)} bkiDown={false} />);
  expect(view.container.querySelector('.mascot-jump')).toBeNull();
});
