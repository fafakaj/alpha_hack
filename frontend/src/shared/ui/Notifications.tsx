import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { request } from '../api/client';
import { formatDate } from '../domain/money';
import { EmptyState, SkeletonRows } from './Loading';

export function useInbox<T>(path: string) {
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
    const timer = window.setTimeout(refresh, 30000);
    return () => {
      current = false;
      window.clearTimeout(timer);
    };
  }, [path, version, refresh]);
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
  return (
    <section className="card stack">
      <h2>Уведомления{inbox.data && ' · ' + inbox.data.unread + ' новых'}</h2>
      {(inbox.error || error) && (
        <p role="alert">
          {inbox.error || error} <button onClick={inbox.refresh}>Обновить</button>
        </p>
      )}
      {!inbox.data && !inbox.error && <SkeletonRows rows={3} label="Загружаем уведомления…" />}
      {inbox.data?.unread ? <button onClick={() => void read()}>Прочитать все</button> : null}
      {inbox.data?.items.length === 0 && <EmptyState compact><p>Уведомлений пока нет.</p></EmptyState>}
      {inbox.data?.items.map((n) => (
        <article key={n.id}>
          <b>{n.title}</b> · {formatDate(n.createdAt)}
          <p>{n.text}</p>
          {n.applicationId && (
            <Link to={(bank ? '/backoffice/' : '/app/applications/') + n.applicationId}>Открыть заявку</Link>
          )}{' '}
          {!n.read && <button onClick={() => void read(n.id)}>Отметить прочитанным</button>}
        </article>
      ))}
    </section>
  );
}
