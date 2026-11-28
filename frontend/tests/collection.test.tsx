// @vitest-environment jsdom
import { Blob as NodeBlob } from 'node:buffer';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, expect, it, vi } from 'vitest';
import { CommandForm, DossierDetails, DossierList, useDossierRead, type Dossier } from '../src/shared/ui/CollectionDossier';

afterEach(cleanup);

const row: Dossier = {
    id: 'd', companyInn: '5260913900', version: 3, status: 'queued', ruleVersion: 'У-01',
    requestedAmount: 4000000, price: 4200000, contributionAmount: 200000, difference: 200000,
    termMonths: 36, changes: [], openItems: [], inbox: [],
    documents: [{ sourceId: 'f1', name: 'Счёт.pdf', role: 'invoice', status: 'Принято' }],
    evidence: [{ field: 'price', value: '4 200 000 ₽', sourceId: 'f1', page: 1, quote: 'Итого 4 200 000 рублей' }],
  };

it('сохраняет ключ повтора потерянного ответа до изменения формы', async () => {
  const post = vi.fn<(data: FormData, key: string) => Promise<void>>()
    .mockRejectedValue(new Error('Связь прервалась'));
  render(<CommandForm submit={post} refresh={() => {}} label="Передать">
    <label>Сообщение<input name="text" /></label>
  </CommandForm>);
  const send = () => fireEvent.click(screen.getByText('Передать'));
  send();
  await screen.findByRole('alert');
  send();
  await waitFor(() => expect(post).toHaveBeenCalledTimes(2));
  expect(post.mock.calls[1][1]).toBe(post.mock.calls[0][1]);
  fireEvent.change(screen.getByLabelText('Сообщение'), { target: { value: 'Обновлённый срок' } });
  send();
  await waitFor(() => expect(post).toHaveBeenCalledTimes(3));
  expect(post.mock.calls[2][1]).not.toBe(post.mock.calls[0][1]);
});

it('показывает доплату, страницу счёта и открывает оригинал по текущему праву', async () => {
  const download = vi.fn<(id: string) => Promise<Blob>>()
    .mockRejectedValueOnce(new Error('Доступ отозван')).mockResolvedValueOnce(new Blob(['PDF']));
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
  const toUrl = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:test');
  render(<DossierDetails row={row} download={download} />);
  expect(screen.getByText('Собственные средства со слов клиента')).toBeTruthy();
  expect(screen.getByText('36 месяцев')).toBeTruthy();
  expect(screen.getByText('Счёт.pdf · стр. 1')).toBeTruthy();
  expect(screen.getByText('Итого 4 200 000 рублей')).toBeTruthy();
  fireEvent.click(screen.getByRole('button', { name: 'Счёт.pdf' }));
  await screen.findByText('Доступ отозван');
  fireEvent.click(screen.getByRole('button', { name: 'Счёт.pdf' }));
  await waitFor(() => expect(click).toHaveBeenCalledOnce());
  expect(download).toHaveBeenCalledWith('f1');
  expect(screen.queryByRole('alert')).toBeNull();
  click.mockRestore();
  toUrl.mockRestore();
});

it('открывает страницу PDF и проверяет право при каждом переходе', async () => {
  const tab = { opener: {}, closed: false, close: vi.fn(), location: { replace: vi.fn() } };
  const open = vi.spyOn(window, 'open').mockReturnValue(tab as unknown as Window);
  const toUrl = vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:test-page');
  const download = vi.fn().mockResolvedValueOnce(new NodeBlob(['%PDF-1.7']))
    .mockResolvedValueOnce(new NodeBlob(['plain text'])).mockRejectedValueOnce(new Error('Доступ отозван'));
  const view = render(<DossierDetails row={row} download={download} />);
  fireEvent.click(screen.getByText('Открыть оригинал · стр. 1'));
  await waitFor(() => expect(tab.location.replace).toHaveBeenCalledWith('blob:test-page#page=1'));
  expect(tab.opener).toBeNull();
  fireEvent.click(screen.getByText('Открыть оригинал · стр. 1'));
  await screen.findByText('Скачайте этот файл через список документов.');
  fireEvent.click(screen.getByText('Открыть оригинал · стр. 1'));
  await screen.findByText('Доступ отозван');
  expect(tab.close).toHaveBeenCalledTimes(2);
  open.mockReturnValueOnce(null);
  fireEvent.click(screen.getByText('Открыть оригинал · стр. 1'));
  await screen.findByText('Разрешите открыть вкладку с оригиналом.');
  view.unmount();
  open.mockRestore();
  toUrl.mockRestore();
});

it('показывает цитату в подлинной строке выписки только при точном совпадении', async () => {
  const statement: Dossier = { ...row, documents: [{ sourceId: 'f', name: 'Выписка.csv', role: 'statement', status: 'complete' }],
    evidence: [{ field: 'balance', value: '250', page: 2, quote: '250', sourceId: 'f', start: 8,
      bank: { column: 2, section: 'Шапка', record: 0, field: 'Остаток' } }] };
  const download = vi.fn().mockResolvedValueOnce(new NodeBlob(['Дата;сумма\r\nОстаток;250']))
    .mockResolvedValueOnce(new NodeBlob(['Дата;сумма\r\nОстаток;350']));
  render(<DossierDetails row={statement} download={download} />);
  fireEvent.click(screen.getByText('Открыть строку 2 оригинала'));
  const fragment = await screen.findByText('250', { selector: 'mark' });
  expect(fragment.parentElement?.textContent).toEqual('Остаток;250');
  fireEvent.click(screen.getByText('Закрыть строку'));
  expect(screen.queryByText('250', { selector: 'mark' })).toBeNull();
  fireEvent.click(screen.getByText('Открыть строку 2 оригинала'));
  await screen.findByText('Цитата не совпала со строкой оригинала.');
  expect(download).toHaveBeenCalledTimes(2);
});

it('отменяет скачивание после смены компании', async () => {
  let finish!: (blob: Blob) => void;
  const download = () => new Promise<Blob>(resolve => { finish = resolve; });
  const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
  const view = render(<DossierDetails row={row} download={download} />);
  fireEvent.click(screen.getByRole('button', { name: 'Счёт.pdf' }));
  view.rerender(<DossierDetails row={{ ...row, id: 'other', companyInn: '7704301663' }} download={download} />);
  await act(async () => finish(new Blob(['PDF'])));
  expect(click).not.toHaveBeenCalled();
  click.mockRestore();
});

it('перечитывает досье при конфликте версий и принимает следующую команду', async () => {
  const refresh = vi.fn();
  const command = vi.fn().mockRejectedValueOnce(Object.assign(new Error('Обновите редакцию'), { status: 409 }))
    .mockResolvedValueOnce(undefined);
  render(<CommandForm label="Подтвердить" refresh={refresh} submit={command} />);
  fireEvent.click(screen.getByText('Подтвердить'));
  await screen.findByText('Обновите редакцию');
  expect(refresh).toHaveBeenCalledTimes(1);
  fireEvent.click(screen.getByText('Подтвердить'));
  await waitFor(() => expect(refresh).toHaveBeenCalledTimes(2));
  expect(screen.queryByRole('alert')).toBeNull();
});

it('очищает карточку при смене компании и при потере доступа', async () => {
  const read = vi.fn<(path: string) => Promise<string>>()
    .mockResolvedValueOnce('Досье старой компании')
    .mockResolvedValueOnce('Досье новой компании')
    .mockRejectedValueOnce(new Error('Доступ отозван'));
  function View({ path }: { path: string }) {
    const state = useDossierRead(path, read);
    return <p>{state.error ?? state.data ?? 'Загрузка'}</p>;
  }
  const view = render(<View path="/a" />);
  await screen.findByText('Досье старой компании');
  view.rerender(<View path="/b" />);
  expect(screen.queryByText('Досье старой компании')).toBeNull();
  await screen.findByText('Досье новой компании');
  act(() => { window.dispatchEvent(new Event('focus')); });
  await screen.findByText('Доступ отозван');
  expect(screen.queryByText('Досье новой компании')).toBeNull();
});

it('открывает только досье из очереди и показывает её пустое состояние', () => {
  const row = { id: '12345678', companyInn: '5260913900', status: 'queued', version: 4 } as Dossier;
  const list = (rows: Dossier[]) => <MemoryRouter><DossierList rows={rows} base="/agent/collections" empty="Очередь пуста" /></MemoryRouter>;
  const view = render(list([row]));
  expect(screen.getByRole('link').getAttribute('href')).toBe('/agent/collections/12345678');
  view.rerender(list([]));
  expect(screen.getByText('Очередь пуста')).toBeTruthy();
});
