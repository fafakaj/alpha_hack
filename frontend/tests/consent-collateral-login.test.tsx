// @vitest-environment jsdom
import { useState } from 'react';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { BankLogin } from '../src/shared/ui/BankLogin';
import { CollateralFields, completePledge, pledgeFromParams, pledgeParams, type PledgeDraft } from '../src/shared/ui/CollateralFields';
import { Consent } from '../src/shared/ui/Consent';
import { CONSENTS } from '../src/shared/domain/consents';

beforeEach(() => vi.stubGlobal('matchMedia', () => ({ matches: false, addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {} })));
afterEach(() => { cleanup(); vi.unstubAllGlobals(); });

it('J5. Банковский вход объясняет пустое поле и разрешает повтор после неверного пароля', async () => {
  const enter = vi.fn().mockRejectedValueOnce(new Error('Проверьте пароль')).mockResolvedValueOnce(undefined);
  const { container } = render(<BankLogin onLogin={enter} />);
  const login = container.querySelector<HTMLInputElement>('[autocomplete=username]')!;
  const password = container.querySelector<HTMLInputElement>('[autocomplete=current-password]')!;
  fireEvent.change(login, { target: { value: '   ' } });
  fireEvent.change(password, { target: { value: 'first' } });
  expect(screen.getByRole('button', { name: 'Войти' }).getAttribute('aria-disabled')).toBe('true');
  fireEvent.submit(container.querySelector('form')!);
  expect(enter).not.toHaveBeenCalled();
  fireEvent.change(login, { target: { value: '  manager  ' } });
  fireEvent.click(screen.getByText('Показать пароль'));
  expect(password.type).toBe('text');
  fireEvent.click(screen.getByText('Скрыть пароль'));
  expect(password.type).toBe('password');
  fireEvent.click(screen.getByRole('button', { name: 'Войти' }));
  expect(await screen.findByText('Проверьте пароль')).toBeTruthy();
  fireEvent.change(password, { target: { value: 'second' } });
  const submit = screen.getByRole('button', { name: 'Войти' });
  await waitFor(() => expect(submit.hasAttribute('disabled')).toBe(false));
  fireEvent.click(submit);
  await waitFor(() => expect(enter.mock.calls).toEqual([['manager', 'first'], ['manager', 'second']]));
  expect(screen.queryByText('Проверьте пароль')).toBeNull();
});

it('J16. Вид залога и оценка сохраняются при переходе из калькулятора в заявку', () => {
  function PledgeForm() {
    const [draft, change] = useState<PledgeDraft>({ value: 200000 });
    return <><CollateralFields value={draft} onChange={change} /><output>{pledgeParams(completePledge(draft))}</output></>;
  }
  render(<PledgeForm />);
  expect(screen.getByRole('status').textContent).toBe('');
  fireEvent.click(screen.getByRole('radio', { name: /Оборудование/i }));
  const query = screen.getByRole('status').textContent!;
  expect(pledgeFromParams(new URLSearchParams(query))).toEqual({ type: 'EQUIPMENT', value: 200000 });
  for (const invalid of ['-1', '0', 'Infinity', 'NaN', '']) {
    const draft = pledgeFromParams(new URLSearchParams({ ctype: 'REAL_ESTATE', cvalue: invalid }));
    expect(completePledge(draft!)).toBeUndefined();
  }
  expect(pledgeFromParams(new URLSearchParams('ctype=UNKNOWN&cvalue=100'))).toBeUndefined();
});

// verifies: J1-R7
it('J1. Просмотр условий мягкого запроса не даёт согласия до явного выбора', async () => {
  const change = vi.fn();
  render(<Consent id="softBureau" checked={false} onChange={change} />);
  fireEvent.click(screen.getByRole('button', { name: 'Текст согласия' }));
  expect(await screen.findByText(CONSENTS.softBureau.paragraphs[0])).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Закрыть' }));
  expect(change).not.toHaveBeenCalled();
  fireEvent.click(screen.getByRole('button', { name: 'Текст согласия' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Согласен' }));
  expect(change.mock.calls).toEqual([[true]]);
});
