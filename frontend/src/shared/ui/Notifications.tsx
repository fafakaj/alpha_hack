import { useCallback, useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { request } from '../api/client';
import { formatDate } from '../domain/money';
import { EmptyState, SkeletonRows } from './Loading';

export function useInbox<T>(path: string, interval = 30000) {
  const [version, setVersion] = useState(0);
  const [state, setState] = useState<{ path: string; data?: T; error?: string }>();
  const refresh = useCallback(() => setVersion((v) => v + 1), []);
  useEffect(() => {
    let current = true;
    request<T>('GET', path)
      .then((data) => {
        if (current) setState({ path, data });
      })
      .catch((e: Error) => {
        if (current) setState({ path, error: e.message });
      });
    const timer = window.setTimeout(refresh, interval);
    return () => {
      current = false;
      window.clearTimeout(timer);
    };
  }, [path, version, refresh, interval]);
  return { ...((state?.path === path && state) || {}), refresh };
}

interface Notice {
  id: string;
  title: string;
  text: string;
  read: boolean;
  applicationId?: string;
  createdAt: string;
}
/** «1 новое», «3 новых» */
export function newWord(n: number) {
  return n % 10 === 1 && n % 100 !== 11 ? 'новое' : 'новых';
}

/**
 * Открыли блок — уведомления прочитаны: банк получает отметку сразу, без кнопок.
 * Пришедшие при открытом блоке тоже читаются сразу. Что было новым, остаётся подсвеченным до ухода со страницы.
 */
export function useAutoRead(unreadIds: string[] | undefined, markAll: () => Promise<unknown>) {
  const [fresh, setFresh] = useState<ReadonlySet<string>>(() => new Set());
  const sent = useRef(new Set<string>());
  const key = unreadIds?.join('|') ?? '';
  useEffect(() => {
    if (!unreadIds?.length) return;
    const unseen = unreadIds.filter((id) => !sent.current.has(id));
    if (!unseen.length) return;
    unseen.forEach((id) => sent.current.add(id));
    setFresh((old) => new Set([...old, ...unreadIds]));
    void markAll();
    // Зависим от набора непрочитанных, а не от новой функции на каждом рендере
  }, [key]);
  return fresh;
}

export function useNotificationInbox(base: string, limit?: number) {
  const inbox = useInbox<{ unread: number; items: Notice[] }>(base + '/notifications');
  if (!inbox.data || limit === undefined) return inbox;
  const items = inbox.data.items.slice(0, limit);
  return { ...inbox, data: { items, unread: items.filter((item) => !item.read).length } };
}

export function Notifications({ base }: { base: string }) {
  const inbox = useNotificationInbox(base);
  return <NotificationList base={base} inbox={inbox} />;
}

export function NotificationList({ base, inbox }: { base: string; inbox: ReturnType<typeof useNotificationInbox> }) {
  const [error, setError] = useState('');
  const bank = base === '/backoffice';
  const unreadIds = inbox.data?.items.filter((n) => !n.read).map((n) => n.id);
  const fresh = useAutoRead(unreadIds, async () => {
    try {
      await request('POST', base + '/notifications/read');
      setError('');
      inbox.refresh();
    } catch (e) {
      setError((e as Error).message);
    }
  });
  const isNew = (n: Notice) => !n.read || fresh.has(n.id);
  const count = inbox.data?.items.filter(isNew).length ?? 0;
  return (
    <section className="card notif-card">
      <header className="notif-head">
        <h2 aria-label={'Уведомления' + (inbox.data ? ' · ' + count + ' ' + newWord(count) : '')}>
          Уведомления
          {inbox.data && <span className={`notif-count ${count ? '' : 'zero'}`}>{count} {newWord(count)}</span>}
        </h2>
      </header>
      {(inbox.error || error) && (
        <p role="alert" className="notif-error">
          {inbox.error || error}{' '}
          <button type="button" className="notif-btn" onClick={inbox.refresh}>Обновить</button>
        </p>
      )}
      {!inbox.data && !inbox.error && <SkeletonRows rows={3} label="Загружаем уведомления…" />}
      {inbox.data?.items.length === 0 && <EmptyState compact><p>Уведомлений пока нет.</p></EmptyState>}
      {!!inbox.data?.items.length && (
        <ul className="notif-list">
          {inbox.data.items.map((n) => (
            <li key={n.id} className={`notif ${isNew(n) ? 'unread' : 'read'}`}>
              <span className={`notif-icon ${kindOf(n.title)}`} aria-hidden="true">
                <KindIcon kind={kindOf(n.title)} />
              </span>
              <div className="notif-body">
                <div className="notif-top">
                  <b>{n.title}</b>
                  {isNew(n) && <span className="sr-only">, новое</span>}
                  <time dateTime={n.createdAt}>{formatDate(n.createdAt)}</time>
                </div>
                <p>{n.text}</p>
                {n.applicationId && (
                  <div className="notif-actions">
                    <Link className="notif-link" to={(bank ? '/backoffice/' : '/app/applications/') + n.applicationId}>
                      Открыть заявку
                    </Link>
                  </div>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

type Kind = 'agent' | 'signal' | 'payment' | 'application' | 'other';
/** Тема уведомления по заголовку: от неё зависят иконка и её цвет */
function kindOf(title: string): Kind {
  const t = title.toLowerCase();
  if (t.includes('агент')) return 'agent';
  if (t.includes('сигнал') || t.includes('риск')) return 'signal';
  if (t.includes('платёж') || t.includes('платеж')) return 'payment';
  if (t.includes('заявк') || t.includes('решени') || t.includes('кредит')) return 'application';
  return 'other';
}

const iconPaths: Record<Kind, string> = {
  agent: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8Zm-7 8a7 7 0 0 1 14 0',
  signal: 'M12 3 2.5 20h19L12 3Zm0 6v5m0 3v.01',
  payment: 'M4 6h16v13H4zM4 10h16M8 3v4m8-4v4',
  application: 'M7 3h7l4 4v14H7zM14 3v4h4M10 12h5m-5 4h5',
  other: 'M6 16V11a6 6 0 1 1 12 0v5l2 2H4l2-2Zm4 4h4',
};
function KindIcon({ kind }: { kind: Kind }) {
  return (
    <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
      <path d={iconPaths[kind]} />
    </svg>
  );
}
