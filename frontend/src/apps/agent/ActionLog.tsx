import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { formatDate } from '../../shared/domain/money';
import { appPath, appUrl, call, type Application } from './api';
import { EmptyState, SkeletonRows } from '../../shared/ui/Loading';

type Tool = 'CREATE_DRAFT' | 'RETRY_CHECKS' | 'REQUEST_DOCUMENT';
const statusLabel = {
  PROPOSED: 'Ожидает подтверждения',
  CONFIRMED: 'Подтверждено',
  REJECTED: 'Отклонено',
  ROLLED_BACK: 'Отменено',
};
const title: Record<Tool, string> = {
  CREATE_DRAFT: 'Создать черновик',
  RETRY_CHECKS: 'Повторить проверки',
  REQUEST_DOCUMENT: 'Напомнить клиенту о документе',
};
interface Action {
  id: string;
  tool: Tool;
  status: keyof typeof statusLabel;
  level: number;
  purpose?: string;
  explanation: string;
  applicationId?: string;
  proposedAt: string;
  confirmedAt?: string;
  undoneAt?: string;
  confirmedBy?: string;
  result?: string;
  modelVersion?: string;
}
export function ActionLog({
  inn,
  app,
  onApplication,
  refresh,
}: {
  inn: string;
  app?: Application;
  onApplication?(a: Application): void;
  refresh(): void;
}) {
  const [records, setRecords] = useState<Action[]>();
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [epoch, setEpoch] = useState(0);
  const path = `/clients/${encodeURIComponent(inn)}/proposals`;
  useEffect(() => {
    let live = true;
    setError('');
    call<Action[]>(path)
      .then((all) => {
        if (live) setRecords(all);
      })
      .catch((err) => {
        if (live) setError(err.message);
      });
    return () => {
      live = false;
    };
  }, [path, epoch]);
  async function propose(tool: Tool) {
    if (!app) return;
    setBusy(true);
    setError('');
    try {
      await call<Action>(`${appPath(inn, app.id)}/proposals`, 'POST', { tool });
      setEpoch((n) => n + 1);
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  async function decide(row: Action, verb: 'confirm' | 'undo' | 'reject') {
    setBusy(true);
    setError('');
    try {
      const url = `${path}/${encodeURIComponent(row.id)}/${verb}`;
      if (verb === 'reject') {
        await call<Action>(url, 'POST');
      } else {
        const result = await call<Application>(url, 'POST');
        if (result.id === app?.id) onApplication?.(result);
      }
      setEpoch((n) => n + 1);
      refresh();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  const shown = (records ?? []).filter((r) => !app || r.applicationId === app.id);
  return (
    <section className="card">
      <h2>Действия ассистента</h2>
      {app?.status === 'DRAFT' && (
        <button className="subtle" disabled={busy} onClick={() => void propose('RETRY_CHECKS')}>
          Предложить повтор проверок
        </button>
      )}
      {app?.status === 'NEED_INFO' && (
        <button className="subtle" disabled={busy} onClick={() => void propose('REQUEST_DOCUMENT')}>
          Подготовить напоминание о документе
        </button>
      )}
      {error && (
        <p role="alert">
          {error} <button onClick={() => setEpoch((n) => n + 1)}>Повторить</button>
        </p>
      )}
      {!records && !error && <SkeletonRows rows={3} label="Загружаем журнал…" />}
      {records && !shown.length && <EmptyState compact><p>Предложений пока нет.</p></EmptyState>}
      {shown.length > 0 && (
        <ul className="agent-list">
          {shown.map((r) => (
            <li key={r.id}>
              <div>
                <strong>{title[r.tool] || r.tool}</strong>
                <small>
                  {formatDate(r.proposedAt)} · уровень {r.level} ·{' '}
                  {statusLabel[r.status]}
                </small>
                <p>{r.explanation}</p>
                {r.confirmedBy && <small>Подтвердил: {r.confirmedBy}</small>}
                {r.result && <small>{r.result}</small>}
                {r.modelVersion && <small>Версия: {r.modelVersion}</small>}
                {!app && r.applicationId && <Link to={appUrl({ id: r.applicationId, companyInn: inn })}>Открыть заявку</Link>}
              </div>
              {r.status === 'PROPOSED' && (
                <div className="row">
                  <button className="primary" disabled={busy} onClick={() => void decide(r, 'confirm')}>
                    Подтвердить действие
                  </button>
                  <button className="subtle" disabled={busy} onClick={() => void decide(r, 'reject')}>
                    Отклонить действие
                  </button>
                </div>
              )}
              {app?.status === 'DRAFT' && r.tool === 'CREATE_DRAFT' && r.status === 'CONFIRMED' && (
                <button
                  className="subtle"
                  disabled={busy}
                  onClick={() => {
                    if (window.confirm('Отменить действие ассистента и удалить черновик?')) void decide(r, 'undo');
                  }}
                >
                  Отменить создание
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
