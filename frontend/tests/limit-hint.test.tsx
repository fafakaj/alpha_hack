// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, expect, it, vi } from 'vitest';
import { LIMIT_HINT_MS, LimitedInput, limitBreach } from '../src/shared/ui/LimitHint';

afterEach(() => { cleanup(); vi.useRealTimers(); });

it('Граница: максимум — сразу на вводе, минимум — когда ввод закончен', () => {
  expect(limitBreach('6 000 000', 50_000, 5_000_000, 'input')).toEqual({ side: 'max', value: 5_000_000 });
  expect(limitBreach('1', 50_000, 5_000_000, 'input')).toBeNull();
  expect(limitBreach('1', 50_000, 5_000_000, 'commit')).toEqual({ side: 'min', value: 50_000 });
  expect(limitBreach('', 1, 10, 'commit')).toBeNull();
  expect(limitBreach('12,5', 0, 12, 'input')).toEqual({ side: 'max', value: 12 });
});

function Days() {
  const [days, setDays] = useState('90');
  return <label>Срок<LimitedInput type="number" min={1} max={365} format={(n) => `${n} дн.`} value={days} onValue={setDays} /></label>;
}

it('Поле сбрасывает значение к границе и 5 секунд показывает её рядом', () => {
  vi.useFakeTimers();
  render(<Days />);
  const input = screen.getByLabelText('Срок') as HTMLInputElement;
  fireEvent.change(input, { target: { value: '500' } });
  expect(input.value).toBe('365');
  expect(screen.getByRole('status').textContent).toBe('Больше нельзя: максимум — 365 дн.');
  act(() => { vi.advanceTimersByTime(LIMIT_HINT_MS); });
  expect(screen.getByRole('status').textContent).toBe('');
  fireEvent.change(input, { target: { value: '0' } });
  expect(input.value).toBe('0');
  fireEvent.blur(input);
  expect(input.value).toBe('1');
  expect(screen.getByRole('status').textContent).toBe('Меньше нельзя: минимум — 1 дн.');
});
