// @vitest-environment jsdom
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, expect, it, vi } from 'vitest';
import { EmptyState, InlineLoader, ProgressBar, SkeletonRows, StepProgress } from '../src/shared/ui/Loading';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});
vi.stubGlobal('matchMedia', () => ({ matches: false }));

it('Короткое ожидание: текст объявляется статусом, кот и полоса скрыты от скринридера', () => {
  const { container } = render(<InlineLoader title="Загружаем график…" />);
  expect(screen.getByRole('status').textContent).toBe('Загружаем график…');
  expect(container.querySelector('.il-cat')?.getAttribute('aria-hidden')).toBe('true');
  expect(container.querySelector('.pbar')?.getAttribute('aria-hidden')).toBe('true');
});

it('Полоса с подписью — progressbar с долей, без подписи — украшение', () => {
  render(<ProgressBar value={0.42} label="Проверки" />);
  const bar = screen.getByRole('progressbar', { name: 'Проверки' });
  expect(bar.getAttribute('aria-valuenow')).toBe('42');
  cleanup();
  const { container } = render(<ProgressBar />);
  expect(screen.queryByRole('progressbar')).toBeNull();
  expect(container.querySelector('.pbar.indeterminate')).not.toBeNull();
});

it('Этапы: готовые отмечены, текущий назван в статусе; тихий режим не дублирует объявление', () => {
  const steps = ['ЕГРЮЛ', 'Обороты', 'Документы'];
  const { container } = render(<StepProgress title="Идут проверки" steps={steps} states={['ok', 'run', 'wait']} />);
  expect(screen.getByRole('status').textContent).toBe('Идут проверки: Обороты');
  expect([...container.querySelectorAll('.sp-steps li')].map((li) => li.className)).toEqual(['ok', 'run', 'wait']);
  cleanup();
  render(<StepProgress quiet title="Ход ответа" steps={steps} active={1} />);
  expect(screen.queryByRole('status')).toBeNull();
});

it('Каркас строк и пустое состояние сохраняют текст для скринридера', () => {
  render(<SkeletonRows rows={2} label="Загружаем журнал…" />);
  expect(screen.getByRole('status').textContent).toBe('Загружаем журнал…');
  cleanup();
  render(
    <EmptyState compact>
      <p>Уведомлений пока нет.</p>
    </EmptyState>,
  );
  expect(screen.getByText('Уведомлений пока нет.')).toBeTruthy();
});
