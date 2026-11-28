// @vitest-environment jsdom
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { api, type FeedViewDto } from '../src/shared/api/client';
import { useFeed } from '../src/shared/domain/feed';

const view: FeedViewDto = {
  items: [{ id: 'growth', title: 'Рост', kind: 'OFFER', body: 'На оборудование', why: ['Рост выручки'], weight: 3 }],
  signals: ['REVENUE_GROWTH'], notice: 'Данные на сегодня',
};
beforeEach(() => sessionStorage.clear());
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it('Интересное сохраняет порядок карточек и учитывает показы только видимых типов', async () => {
  const kinds = ['NEWS', 'STATUS', 'RADAR', 'OFFER', 'PROGRAM', 'INSIGHT'] as const;
  const items = kinds.map(kind => ({ ...view.items[0], id: kind, kind }));
  vi.spyOn(api, 'feed').mockResolvedValue({ ...view, items });
  const events = vi.spyOn(api, 'feedEvents').mockResolvedValue();
  const panel = renderHook(() => useFeed('111', 'v1'));
  const visible = ['NEWS', 'RADAR', 'OFFER', 'PROGRAM', 'INSIGHT'];
  await waitFor(() => expect(panel.result.current.items?.map(item => item.id)).toEqual(visible));
  expect(events).toHaveBeenCalledWith('111', visible.map(cardId => ({ cardId, kind: 'IMPRESSION' })));
});

it('J1. Повторный показ в той же вкладке учитывается один раз для каждой компании', async () => {
  const read = vi.spyOn(api, 'feed').mockResolvedValue(view);
  const events = vi.spyOn(api, 'feedEvents').mockResolvedValue();
  const open = (inn: string) => renderHook(() => useFeed(inn, 'v1'));
  for (const inn of ['111', '111', '222']) {
    const panel = open(inn);
    await waitFor(() => expect(panel.result.current.signals).toEqual(view.signals));
    const item = panel.result.current.items![0];
    expect(item.kind).toBe('offer');
    expect(panel.result.current.notice).toBe(view.notice);
    act(() => { panel.result.current.click(item); panel.result.current.dismiss(item); });
    expect(panel.result.current.items).toEqual([]);
    expect(events).toHaveBeenCalledWith(inn, [{ cardId: 'growth', kind: 'CLICK' }]);
    expect(events).toHaveBeenCalledWith(inn, [{ cardId: 'growth', kind: 'DISMISS' }]);
    panel.unmount();
  }
  expect(read).toHaveBeenCalledTimes(3);
  expect(events.mock.calls.filter(([, list]) => list[0].kind === 'IMPRESSION').map(([inn]) => inn)).toEqual(['111', '222']);
});

it('J5. Поздний ответ предыдущей компании не подменяет ленту после смены кабинета', async () => {
  let finish!: (v: FeedViewDto) => void;
  vi.spyOn(api, 'feed').mockReturnValueOnce(new Promise(resolve => { finish = resolve; }))
    .mockRejectedValueOnce(new Error('offline')).mockResolvedValueOnce({ signals: [], items: [] });
  const events = vi.spyOn(api, 'feedEvents').mockResolvedValue();
  const panel = renderHook(({ inn, version }) => useFeed(inn, version), { initialProps: { inn: '111', version: '1' } });
  panel.rerender({ inn: '222', version: '1' });
  await waitFor(() => expect(panel.result.current.error).toBe(true));
  await act(async () => finish(view));
  expect(panel.result.current.items).toBeNull();
  panel.rerender({ inn: '222', version: '2' });
  await waitFor(() => expect(panel.result.current.items).toEqual([]));
  expect(panel.result.current.error).toBe(false);
  expect(events).not.toHaveBeenCalled();
});
