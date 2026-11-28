// Персональная лента — с сервера (GET /companies/{inn}/feed): правила отбора на бэкенде, материалы — данные банка.
// Здесь только вид карточек и события для метрик пилота: показ, клик, скрытие, заявка из карточки.
import { useCallback, useEffect, useRef, useState } from 'react';
import { api, type FeedEventDto, type FeedItemDto } from '../api/client';

export type FeedKind = 'radar' | 'offer' | 'program' | 'news' | 'insight';

export interface FeedItem extends Omit<FeedItemDto, 'kind'> {
  kind: FeedKind;
}

export interface Feed {
  /** null — лента ещё не пришла или сервер недоступен */
  items: FeedItem[] | null;
  signals: string[];
  /** Почему нет карточки радара (например, кредитное бюро не отвечает) */
  notice: string | null;
  error: boolean;
  click(item: FeedItem): void;
  dismiss(item: FeedItem): void;
}

/** Показ считаем один раз за вкладку: повторная отрисовка ленты — не новый показ (сервер ещё и считает уникальные за день) */
const SHOWN_KEY = 'alfa-vovremya-feed-shown';

function loadShown(): Set<string> {
  try {
    return new Set(JSON.parse(sessionStorage.getItem(SHOWN_KEY) ?? '[]') as string[]);
  } catch {
    return new Set();
  }
}

function saveShown(shown: Set<string>) {
  try {
    sessionStorage.setItem(SHOWN_KEY, JSON.stringify([...shown]));
  } catch {
    // приватный режим — показы отправятся повторно, сервер их схлопнет
  }
}

/** События ленты не должны мешать клиенту: ошибка отправки — не повод для тоста */
export function sendFeedEvents(inn: string, events: FeedEventDto[]) {
  if (events.length) void api.feedEvents(inn, events).catch(() => undefined);
}

/** Лента компании. version — что изменилось в заявках: лента перечитывается, когда меняется процесс */
export function useFeed(inn: string, version: string, expanded = true): Feed {
  const [state, setState] = useState<{ inn: string; items: FeedItem[]; signals: string[]; notice: string | null } | null>(null);
  const [error, setError] = useState(false);
  const shown = useRef(loadShown());

  useEffect(() => {
    if (!expanded) return;
    let alive = true;
    api
      .feed(inn)
      .then((view) => {
        if (!alive) return;
        setError(false);
        const items = view.items
          .filter((item) => item.kind !== 'STATUS')
          .map((item) => ({ ...item, kind: item.kind.toLowerCase() as FeedKind }));
        setState({ inn, signals: view.signals, notice: view.notice ?? null, items });
        const fresh = items.filter((i) => !shown.current.has(`${inn}:${i.id}`));
        fresh.forEach((i) => shown.current.add(`${inn}:${i.id}`));
        saveShown(shown.current);
        sendFeedEvents(
          inn,
          fresh.map((i) => ({ cardId: i.id, kind: 'IMPRESSION' })),
        );
      })
      .catch(() => alive && setError(true));
    return () => {
      alive = false;
    };
  }, [inn, version, expanded]);

  const click = useCallback((item: FeedItem) => sendFeedEvents(inn, [{ cardId: item.id, kind: 'CLICK' }]), [inn]);
  const dismiss = useCallback(
    (item: FeedItem) => {
      sendFeedEvents(inn, [{ cardId: item.id, kind: 'DISMISS' }]);
      setState((s) => (s ? { ...s, items: s.items.filter((i) => i.id !== item.id) } : s));
    },
    [inn],
  );

  const fresh = state?.inn === inn;
  return { items: fresh ? state.items : null, signals: fresh ? state.signals : [], notice: fresh ? state.notice : null, error, click, dismiss };
}
