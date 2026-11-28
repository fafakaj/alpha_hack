import { useCallback, useEffect, useState } from 'react';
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
export function Notifications({ base }: { base: string }) {
  const inbox = useInbox<{ unread: number; items: Notice[] }>(base + '/notifications');
  const [error, setError] = useState('');
  const bank = base === '/backoffice';
  async function read(id?: string) {
    try {
      await request('POST', base + '/notifications/' + (id ? id + '/' : '') + 'read');
      setError('');
      inbox.refresh();
    } catch (e) {
      setError((e as Error).message);
    }
  }
  const unread = inbox.data?.unread ?? 0;
  return (
    <section className="card notif-card">
      <header className="notif-head">
        <h2 aria-label={'Уведомления' + (inbox.data ? ' · ' + unread + ' новых' : '')}>
          Уведомления
          {inbox.data && <span className={`notif-count ${unread ? '' : 'zero'}`}>{unread} новых</span>}
        </h2>
        {unread ? (
          <button type="button" className="notif-btn" onClick={() => void read()}>
            <CheckIcon double />
            Прочитать все
          </button>
        ) : null}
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
            <li key={n.id} className={`notif ${n.read ? 'read' : 'unread'}`}>
              <span className={`notif-icon ${kindOf(n.title)}`} aria-hidden="true">
                <KindIcon kind={kindOf(n.title)} />
              </span>
              <div className="notif-body">
                <div className="notif-top">
                  <b>{n.title}</b>
                  {!n.read && <span className="sr-only">, новое</span>}
                  <time dateTime={n.createdAt}>{formatDate(n.createdAt)}</time>
                </div>
                <p>{n.text}</p>
                {(n.applicationId || !n.read) && (
                  <div className="notif-actions">
                    {n.applicationId && (
                      <Link className="notif-link" to={(bank ? '/backoffice/' : '/app/applications/') + n.applicationId}>
                        Открыть заявку
                      </Link>
                    )}
                    {!n.read && (
                      <button type="button" className="notif-read" onClick={() => void read(n.id)}>
                        <CheckIcon />
                        Отметить прочитанным
                      </button>
                    )}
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
function CheckIcon({ double = false }: { double?: boolean }) {
  return (
    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d={double ? 'm2 12 5 5L18 6m-6 11 1 1L23 7' : 'm5 12 5 5L20 7'} />
    </svg>
  );
}
