// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { Applications } from '../src/apps/client/Applications';
import { Home } from '../src/apps/client/Home';
import { PERSONAS } from '../src/shared/domain/personas';

const applications = ['MANUAL_REVIEW', 'DISBURSED', 'CANCELLED', 'REJECTED'].map((status, i) => ({
  id: String(i), number: `А-${i}`, status, companyInn: PERSONAS[0].company.inn,
  createdAt: 1000 + i, amount: 500000, productId: 'express', purpose: 'Закупка',
}));
vi.mock('../src/shared/state/store', () => ({ WELCOME_KEY: 'welcome', useStore: () => ({ applications }) }));
vi.mock('../src/shared/state/usePersona', () => ({
  usePersona: () => ({ persona: PERSONAS[0], businessAgeMonths: 60 }),
  useBankCashflow: () => ({ forecast: null, balanceToday: null }),
}));
vi.mock('../src/shared/domain/products', () => ({ productById: () => ({ name: 'Экспресс-кредит' }) }));
vi.mock('../src/shared/domain/feed', () => ({ useFeed: (_inn: string, _version: string, expanded: boolean) => ({
  items: expanded ? [{ id: 'industry-news', kind: 'news', title: 'Новости производства', body: 'Обзор отрасли', why: [] }] : null,
  signals: [],
}) }));
vi.mock('../src/apps/client/Offers', () => ({ HomeOffer: () => null }));

afterEach(cleanup);

it('Интересное открыто при входе, сворачивается и раскрывается по нажатию', async () => {
  render(<MemoryRouter><Home /></MemoryRouter>);
  const toggle = screen.getByRole('button', { name: 'Интересное', expanded: true });
  const section = document.getElementById(toggle.getAttribute('aria-controls')!)!;
  expect(section.contains(await screen.findByText('Новости производства'))).toBe(true);
  fireEvent.click(toggle);
  await waitFor(() => expect(screen.queryByText('Новости производства')).toBeNull());
  expect(section.hidden).toBe(true);
  fireEvent.click(toggle);
  expect(section.contains(await screen.findByText('Новости производства'))).toBe(true);
  expect(section.hidden).toBe(false);
});

it('Завершённые заявки доступны по ссылкам в свёрнутом архиве', () => {
  render(<MemoryRouter><Applications /></MemoryRouter>);
  const toggle = screen.getByText('Архив завершённых заявок (3)');
  const archive = toggle.closest('details')!;
  expect(archive.open).toBe(false);
  expect(screen.getByRole('link', { name: 'А-0' }).closest('details')).toBeNull();
  fireEvent.click(toggle);
  expect(archive.open).toBe(true);
  for (const app of applications.slice(1)) {
    const link = screen.getByRole('link', { name: app.number });
    expect(link.closest('details')).toBe(archive);
    expect(link.getAttribute('href')).toBe(`/app/applications/${app.id}`);
  }
});

it('Карточка заявок на главной содержит ссылку только на активную заявку', () => {
  render(<MemoryRouter><Home /></MemoryRouter>);
  const links = screen.getByRole('complementary').querySelectorAll('a[href^="/app/applications/"]');
  expect(Array.from(links, link => link.getAttribute('href'))).toEqual(['/app/applications/0']);
});
