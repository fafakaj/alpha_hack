import { Notifications, useInbox } from '../../shared/ui/Notifications';
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { ApiError, request } from '../../shared/api/client';
import { formatDate, formatRub } from '../../shared/domain/money';
import type { LoanApplication } from '../../shared/domain/types';
import { usePersona } from '../../shared/state/usePersona';
import { useStore } from '../../shared/state/store';
import { AgentPlanSummary } from '../../shared/ui/AgentPlanSummary';
import { EmptyState, SkeletonRows } from '../../shared/ui/Loading';

interface Mandate {
  id: string;
  agentName: string;
  agentOrganization: string;
  status: string;
  rights: string[];
  termDays: number;
  validUntil: string;
  renewal?: { id: string; proposedUntil: string };
}
const statuses: Record<string, string> = {
  ACTIVE: 'Действует',
  PENDING: 'Ждёт вашего подтверждения',
  REVOKED: 'Отозван',
  EXPIRED: 'Истёк',
};
const rights: Record<string, string> = {
  VIEW_APPLICATIONS: 'видеть свои заявки',
  PREPARE_APPLICATIONS: 'готовить заявки',
  UPLOAD_DOCUMENTS: 'загружать документы',
};

export function ClientAgents() {
  const { persona } = usePersona();
  const { applications } = useStore();
  const base = '/companies/' + persona.company.inn;
  const mandates = useInbox<Mandate[]>(base + '/mandates');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const awaiting = applications.filter((a) => a.companyInn === persona.company.inn && a.status === 'AWAITING_CLIENT');
  async function respond(id: string, action: string, decision?: { approve: boolean }) {
    setBusy(true);
    setError('');
    try {
      await request('POST', base + '/mandates/' + id + '/' + action, decision);
      mandates.refresh();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <main className="page stack">
      <h1>Агенты</h1>
      <section className="card stack">
        <h2>Заявки на подтверждение</h2>
        {awaiting.length ? (
          awaiting.map((a) => (
            <Link key={a.id} to={'/app/applications/' + a.id}>
              {a.number} · {formatRub(a.amount)} · {a.agent?.name}
            </Link>
          ))
        ) : (
          <EmptyState compact><p>Заявок на подтверждение пока нет.</p></EmptyState>
        )}
      </section>
      <section className="card stack">
        <h2>Доступ к вашей компании</h2>
        <p>Агент получает вознаграждение от банка. Вы сами даёте согласия и подписываете оферту.</p>
        {(error || mandates.error) && (
          <p role="alert">
            {error || mandates.error} <button onClick={mandates.refresh}>Обновить</button>
          </p>
        )}
        {!mandates.data && !mandates.error && <SkeletonRows rows={2} label="Загружаем доступы…" />}
        {mandates.data?.length === 0 && <EmptyState compact><p>Запросов доступа пока нет.</p></EmptyState>}
        {mandates.data?.map((m) => (
          <article key={m.id} className="stack">
            <h3>
              {m.agentName} · {m.agentOrganization}
            </h3>
            <p>
              {statuses[m.status]} ·{' '}
              {m.status === 'PENDING' ? 'срок после подтверждения: ' + m.termDays + ' дн.' : 'до ' + formatDate(m.validUntil)}
            </p>
            <p>Права агента: {m.rights.map((r) => rights[r] ?? r).join(', ')}.</p>
            {m.renewal && (
              <div className="stack">
                <p>Агент просит продлить доступ до {formatDate(m.renewal.proposedUntil)} с теми же правами.</p>
                <div className="row">
                  <button disabled={busy} onClick={() => void respond(m.id, 'renewals/' + m.renewal!.id, { approve: true })}>
                    Подтвердить продление
                  </button>
                  <button disabled={busy} onClick={() => void respond(m.id, 'renewals/' + m.renewal!.id, { approve: false })}>
                    Отклонить продление
                  </button>
                </div>
              </div>
            )}
            <div className="row">
              {m.status === 'PENDING' && (
                <button disabled={busy} onClick={() => void respond(m.id, 'confirm')}>
                  Подтвердить доступ
                </button>
              )}
              {['ACTIVE', 'PENDING'].includes(m.status) && (
                <button disabled={busy} onClick={() => void respond(m.id, 'revoke')}>
                  {m.status === 'ACTIVE' ? 'Отозвать доступ' : 'Отклонить запрос'}
                </button>
              )}
            </div>
          </article>
        ))}
      </section>
      <Notifications base={base} />
    </main>
  );
}

const consents = [
  ['creditBureau', 'Согласен на запрос кредитной истории в БКИ'],
  ['personalData', 'Согласен на обработку персональных данных'],
  ['taxData', 'Согласен на получение сведений ФНС'],
] as const;

export function DraftConfirmation({ application: a }: { application: LoanApplication }) {
  const { refresh } = useStore();
  const checks = useInbox<{ summary: string }>('/companies/' + a.companyInn + '/applications/' + a.id + '/draft-checks');
  const [signed, setSigned] = useState<Record<string, boolean>>({});
  const [comment, setComment] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  async function act(action: 'confirm' | 'return' | 'cancel') {
    if (!a.agent) return;
    setBusy(true);
    setError('');
    try {
      const revision = a.agent.revision;
      await request(
        'POST',
        '/companies/' + a.companyInn + '/applications/' + a.id + '/' + action,
        action === 'confirm' ? { revision, consents: signed } : action === 'return' ? { revision, comment } : undefined,
      );
      await refresh();
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        setSigned({});
        await refresh();
      }
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <section className="card stack">
      <h2>Проверьте заявку перед отправкой</h2>
      <p>
        {a.agent?.name} · {a.agent?.organization}. Агент получает вознаграждение от банка.
      </p>
      <p>
        Редакция {a.agent?.revision}. Сумма {formatRub(a.amount)}, срок {a.termMonths} мес. Цель: {a.purpose}.
      </p>
      {checks.data && <p>{checks.data.summary}</p>}
      <AgentPlanSummary plan={a.tranches} advice={a.trancheAdvice}/>
      {a.events
        .filter((e) => e.role === 'AGENT' && e.note?.startsWith(`Изменения: редакция ${a.agent?.revision},`))
        .map((e, i) => (
          <p key={i}>{e.note}</p>
        ))}
      <fieldset>
        <legend>Ваши согласия</legend>
        {consents.map(([key, label]) => (
          <label key={key} style={{ display: 'block' }}>
            <input type="checkbox" checked={!!signed[key]} onChange={(e) => setSigned({ ...signed, [key]: e.target.checked })} />{' '}
            {label}
          </label>
        ))}
      </fieldset>
      <button disabled={busy || !consents.every(([key]) => signed[key])} onClick={() => void act('confirm')}>
        {a.tranches?.length ? 'Подтвердить план и отправить в банк' : 'Подтвердить и отправить в банк'}
      </button>
      <label>
        Что исправить агенту
        <textarea value={comment} onChange={(e) => setComment(e.target.value)} maxLength={300} />
      </label>
      <div className="row">
        <button disabled={busy || !comment.trim()} onClick={() => void act('return')}>
          Вернуть агенту
        </button>
        <button disabled={busy} onClick={() => void act('cancel')}>
          Отклонить заявку
        </button>
      </div>
      {error && <p role="alert">{error}</p>}
    </section>
  );
}
