// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { ClientAgents } from '../src/apps/client/ClientAgents';
import { request } from '../src/shared/api/client';
import { PERSONAS } from '../src/shared/domain/personas';

vi.mock('../src/shared/api/client', async (original) => ({
  ...await original<typeof import('../src/shared/api/client')>(), request: vi.fn(),
}));
vi.mock('../src/shared/state/store', () => ({ useStore: () => ({ applications: [] }) }));
vi.mock('../src/shared/state/usePersona', () => ({ usePersona: () => ({ persona: PERSONAS[0] }) }));
afterEach(() => { cleanup(); vi.clearAllMocks(); });

it('Показывает один актуальный доступ и переносит его в историю после отзыва', async () => {
  const active = { id: 'current', agentName: 'Павел Дёмин', agentOrganization: 'Финанс-Партнёр',
    status: 'ACTIVE', rights: ['VIEW_APPLICATIONS'], termDays: 90, validUntil: '2027-05-27' };
  const revoked = { ...active, id: 'old', status: 'REVOKED', closedAt: '2026-11-20' };
  const pending = { ...active, id: 'request', agentName: 'Ирина Соколова', status: 'PENDING' };
  const expired = { ...active, id: 'expired', status: 'EXPIRED', validUntil: '2025-12-01' };
  let records = [revoked, active, pending, active, expired, revoked];
  vi.mocked(request).mockImplementation(async (method, path) => {
    if (method === 'POST' && path.endsWith('/current/revoke')) {
      records = [revoked, { ...active, status: 'REVOKED', closedAt: '2026-11-28' }, pending, expired];
    }
    return path.endsWith('/mandates') ? records : { unread: 0, items: [] };
  });
  render(<MemoryRouter><ClientAgents /></MemoryRouter>);
  const toggle = await screen.findByText('Отозванные и истёкшие согласия (2)');
  const archive = toggle.closest('details')!;
  expect(archive.open).toBe(false);
  const card = screen.getByRole('heading', { name: active.agentName }).closest('article')!;
  const pendingCard = screen.getByRole('heading', { name: pending.agentName }).closest('article')!;
  expect(pendingCard.compareDocumentPosition(archive) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  fireEvent.click(toggle);
  expect(within(archive).getAllByRole('listitem')).toHaveLength(2);
  expect(within(archive).getByText('Отозван · 20.11.2026')).toBeTruthy();
  fireEvent.click(within(card).getByRole('button', { name: 'Отозвать доступ' }));
  await screen.findByText('Отозванные и истёкшие согласия (3)');
  expect(screen.queryByRole('heading', { name: active.agentName })).toBeNull();
  expect(screen.getByRole('button', { name: 'Подтвердить доступ' })).toBeTruthy();
});
