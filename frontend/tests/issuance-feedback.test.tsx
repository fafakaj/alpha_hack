// @vitest-environment jsdom
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { Confetti } from '../src/shared/ui/Confetti';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

it('J3. Подтверждение выдачи читается при отключённом canvas или ограничении анимации', () => {
  const context = vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);
  const frame = vi.fn();
  vi.stubGlobal('requestAnimationFrame', frame);
  const summary = <section><h1>Кредит выдан</h1><Confetti /></section>;
  const first = render(summary);
  expect(screen.getByRole('heading').textContent).toBe('Кредит выдан');
  expect(context).toHaveBeenCalledTimes(1);
  first.unmount();
  vi.stubGlobal('matchMedia', () => ({ matches: true }));
  render(summary);
  expect(context).toHaveBeenCalledTimes(1);
  expect(frame).not.toHaveBeenCalled();
});

it('J3. Анимация завершается через три секунды и освобождает кадр при уходе', () => {
  const ctx = { clearRect: vi.fn(), scale: vi.fn(), save: vi.fn(), restore: vi.fn(), translate: vi.fn(),
    rotate: vi.fn(), beginPath: vi.fn(), arc: vi.fn(), fill: vi.fn(), fillRect: vi.fn() };
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(ctx as unknown as CanvasRenderingContext2D);
  vi.spyOn(performance, 'now').mockReturnValue(100);
  const schedule = vi.fn<(_: FrameRequestCallback) => number>().mockReturnValue(11);
  const stop = vi.fn();
  vi.stubGlobal('requestAnimationFrame', schedule);
  vi.stubGlobal('cancelAnimationFrame', stop);
  const view = render(<Confetti pieces={2} />);
  schedule.mock.calls[0][0](120);
  expect(ctx.restore).toHaveBeenCalledTimes(2);
  schedule.mock.calls[1][0](3200);
  expect(schedule).toHaveBeenCalledTimes(2);
  expect(ctx.clearRect).toHaveBeenCalledTimes(3);
  view.unmount();
  expect(stop).toHaveBeenCalledWith(11);
});
