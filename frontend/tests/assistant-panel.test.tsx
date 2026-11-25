// @vitest-environment jsdom
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { api, type AssistantReply } from '../src/shared/api/client';
import { AssistantPanel } from '../src/shared/ui/AssistantPanel';
import { StoreProvider } from '../src/shared/state/store';

const reply: AssistantReply = { mode: 'rules', text: 'Можно посмотреть предложения в кабинете.', steps: [{ tool: 'offers', label: 'Проверка предложений' }],
  actions: [{ kind: 'offers', label: 'Мои предложения', params: {} }] };
function Location() { return <output>{useLocation().pathname}</output>; }
function openPanel() {
  render(<MemoryRouter initialEntries={['/app/']}><StoreProvider><AssistantPanel /><Location /></StoreProvider></MemoryRouter>);
  fireEvent.click(screen.getByRole('button', { name: /Спросить Альфакота/ }));
}
beforeEach(() => {
  vi.spyOn(api, 'aiStatus').mockResolvedValue({ mode: 'rules', llmAvailable: false });
  Object.defineProperty(HTMLElement.prototype, 'scrollTo', { configurable: true, value: vi.fn() });
});
afterEach(() => { cleanup(); vi.restoreAllMocks(); Reflect.deleteProperty(HTMLElement.prototype, 'scrollTo'); });

it('J15-R3. Ассистент показывает предложение, переход выполняет клиент', async () => {
  const ask = vi.spyOn(api, 'ask').mockImplementation(async (_inn, _text, _history, stream) => {
    stream?.onReply(reply);
    return reply;
  });
  openPanel();
  expect(document.activeElement).toBe(screen.getByRole('textbox', { name: 'Вопрос Альфакоту' }));
  fireEvent.click(screen.getByRole('button', { name: 'Где моя заявка?' }));
  await screen.findByText(reply.text);
  expect(ask.mock.calls[0][1]).toBe('Где моя заявка?');
  expect(screen.getByText('/app/')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: /Мои предложения/ }));
  expect(screen.getByText('/app/offers')).toBeTruthy();
  expect(screen.getByRole('button', { name: /Спросить Альфакота/ }).getAttribute('aria-expanded')).toBe('false');
});

it('J15-R3. Ошибка ответа оставляет возможность отправить следующий вопрос', async () => {
  const ask = vi.spyOn(api, 'ask').mockRejectedValueOnce(new Error('Нет связи')).mockImplementationOnce(async (_inn, _text, _history, stream) => {
    stream?.onReply(reply); return reply;
  });
  openPanel();
  const input = screen.getByRole('textbox', { name: 'Вопрос Альфакоту' });
  fireEvent.change(input, { target: { value: 'Первый вопрос' } });
  fireEvent.click(screen.getByRole('button', { name: 'Отправить' }));
  await screen.findByText('Не получилось ответить: Нет связи');
  fireEvent.change(input, { target: { value: 'Повторить' } });
  fireEvent.click(screen.getByRole('button', { name: 'Отправить' }));
  await screen.findByText(reply.text);
  expect(ask.mock.calls[1][2][0]).toEqual({ role: 'user', content: 'Первый вопрос' });
  fireEvent.keyDown(input, { key: 'Escape' });
  await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: /Спросить Альфакота/ })));
});
