// @vitest-environment jsdom
import { act, cleanup, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { api, ApiError } from '../src/shared/api/client';
import { useSimulation } from '../src/shared/state/useSimulation';
import type { Decision } from '../src/shared/domain/types';

const decision: Decision = {
  outcome: 'APPROVED', reliability: 'хорошая', dscr: 2, maxAmountByDscr: 2_000_000,
  reasons: [], stopFactors: [], limit: 1_000_000, alternatives: [], advice: [],
  policyVersion: 'test', modelVersion: 'test', decidedBy: 'auto',
};
const initial = { inn: 'first', amount: 100_000 };
function screen(props = initial) {
  return useSimulation(props.inn, { productId: 'express', amount: props.amount, termMonths: 24, collateral: false, umbrella: false });
}
const recalculate = () => act(() => vi.advanceTimersByTimeAsync(250));

beforeEach(() => vi.useFakeTimers());
afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.useRealTimers(); });

it('J16-R5. При смене компании прошлое кредитное решение сразу исчезает', async () => {
  vi.spyOn(api, 'simulate').mockResolvedValue(decision);
  const { result, rerender } = renderHook(screen, { initialProps: initial });
  await recalculate();
  expect(result.current.decision).toBe(decision);
  rerender({ ...initial, inn: 'second' });
  expect(result.current.decision).toBeUndefined();
  expect(result.current.fresh).toBe(false);
});

it('J16-R2. Пересчёт своей суммы помечает прошлое решение как устаревшее', async () => {
  vi.spyOn(api, 'simulate').mockResolvedValue(decision);
  const { result, rerender } = renderHook(screen, { initialProps: initial });
  await recalculate();
  rerender({ ...initial, amount: 200_000 });
  expect(result.current.decision).toBe(decision);
  expect(result.current.fresh).toBe(false);
  await recalculate();
  expect(result.current.fresh).toBe(true);
});

it('J15-R3. После сбоя связи калькулятор отдельно показывает причину отказа', async () => {
  vi.spyOn(api, 'simulate').mockRejectedValueOnce(new ApiError('Нет связи', 0))
    .mockRejectedValueOnce(new ApiError('Сумма выше лимита', 422));
  const { result, rerender } = renderHook(screen, { initialProps: initial });
  await recalculate();
  expect(result.current.offline).toBe(true);
  rerender({ ...initial, amount: 200_000 });
  await recalculate();
  expect(result.current.rejected).toBe('Сумма выше лимита.');
  expect(result.current.offline).toBe(false);
});

it('J16-R2. Запоздалый ответ не заменяет расчёт новой суммы', async () => {
  const late = Promise.withResolvers<Decision>();
  vi.spyOn(api, 'simulate').mockReturnValueOnce(late.promise).mockResolvedValueOnce({ ...decision, limit: 200_000 });
  const { result, rerender } = renderHook(screen, { initialProps: initial });
  await recalculate();
  rerender({ ...initial, amount: 200_000 });
  await recalculate();
  await act(async () => { late.resolve(decision); });
  expect(result.current.decision?.limit).toBe(200_000);
});
