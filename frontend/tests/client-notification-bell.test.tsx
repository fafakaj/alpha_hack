// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { NotificationBell } from '../src/apps/client/NotificationBell';
import { request } from '../src/shared/api/client';

vi.mock('../src/shared/api/client', () => ({ request: vi.fn() }));
afterEach(() => { cleanup(); vi.resetAllMocks(); });

it('Колокольчик показывает последние 20 уведомлений компании и отмечает их при открытии', async () => {
  const items = Array.from({ length: 25 }, (_, i) => ({
    id: String(25 - i), title: `Событие ${25 - i}`, text: 'Описание', createdAt: '2026-11-25',
    read: false, applicationId: 'app-1',
  }));
  const base = '/companies/123/notifications';
  vi.mocked(request)
    .mockResolvedValueOnce({ unread: 25, items })
    .mockResolvedValueOnce(undefined)
    .mockResolvedValue({ unread: 0, items: items.map(item => ({ ...item, read: true })) });
  render(<MemoryRouter><NotificationBell inn="123" /></MemoryRouter>);
  const bell = await screen.findByRole('button', { name: 'Уведомления, непрочитанных: 20' });
  expect(request).toHaveBeenCalledTimes(1);
  expect(request).toHaveBeenCalledWith('GET', base);
  fireEvent.click(bell);
  expect(screen.getAllByRole('listitem')).toHaveLength(20);
  expect(screen.getAllByRole('listitem')[0].textContent).toContain('Событие 25');
  expect(screen.getAllByRole('listitem')[19].textContent).toContain('Событие 6');
  expect(screen.queryByText('Событие 5')).toBeNull();
  expect(screen.getAllByRole('link')[0].getAttribute('href')).toBe('/app/applications/app-1');
  await waitFor(() => expect(bell.getAttribute('aria-label')).toBe('Уведомления'));
  expect(request).toHaveBeenCalledWith('POST', base + '/read');
  fireEvent.keyDown(bell, { key: 'Escape' });
  expect(bell.getAttribute('aria-expanded')).toBe('false');
  expect(document.activeElement).toBe(bell);
  fireEvent.click(bell);
  fireEvent.pointerDown(document.body);
  expect(bell.getAttribute('aria-expanded')).toBe('false');
});
