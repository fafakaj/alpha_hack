// @vitest-environment jsdom
import { afterEach, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { GatedNativeButton } from '../src/shared/access/Gated';

afterEach(cleanup);

it('J15-R3: недоступное действие показывает причину и не отправляет форму', () => {
  const submit = vi.fn();
  render(<GatedNativeButton reason="Введите сумму" onClick={submit}>Рассчитать</GatedNativeButton>);
  const button = screen.getByRole('button', { name: 'Рассчитать' });
  expect(button.getAttribute('aria-disabled')).toBe('true');
  fireEvent.click(button);
  expect(submit).not.toHaveBeenCalled();
  expect(screen.getByRole('alert').textContent).toBe('Введите сумму');
});

it('J15-R3: после заполнения поля действие выполняется один раз', () => {
  const submit = vi.fn();
  const form = render(<GatedNativeButton reason="Введите сумму" onClick={submit}>Рассчитать</GatedNativeButton>);
  form.rerender(<GatedNativeButton reason={null} onClick={submit}>Рассчитать</GatedNativeButton>);
  fireEvent.click(screen.getByRole('button', { name: 'Рассчитать' }));
  expect(submit).toHaveBeenCalledTimes(1);
});
