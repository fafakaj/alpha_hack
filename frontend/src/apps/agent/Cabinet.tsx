import { innReason } from '../../shared/domain/reasons';
import { useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { formatDate, formatMoment, formatPercent, formatRub } from '../../shared/domain/money';
import { StatusBadge } from '../../shared/ui/StatusBadge';
import { appUrl, call, clientLabel, clientName, rights, type Application, type Mandate, type MandateStatus, type Right } from './api';
import type { Portfolio } from './main';
import { ClientProfileCard } from './ClientProfileCard';
import { AgentAssistant } from './AgentAssistant';
import { ProposalForm } from './Proposal';
import { ActionLog } from './ActionLog';
import { Mascot } from '../../shared/ui/Mascot';
import type { AssignedOffer } from './api';
import { EmptyState } from '../../shared/ui/Loading';

function BankOffers({offers, clients}: {offers: AssignedOffer[]; clients: Mandate[]}) {
  if (!offers.length) return null;
  return <section className="card">
    <h2>Предложите клиенту</h2>
    <ul className="agent-list">{offers.map(o=><li key={o.id}>
      <div><strong>{o.productName} · {formatRub(o.amount)}</strong>
        <small>{clientLabel(clients, o.companyInn)} · {o.termMonths} мес. · {formatPercent(o.rate)} годовых · до {formatDate(o.validUntil)}</small>
        <p>{o.why}</p>
      </div>
      <Link to={`/agent/clients/${o.companyInn}/new?offer=${encodeURIComponent(o.id)}`}>Подготовить заявку по предложению</Link>
    </li>)}</ul>
  </section>;
}

const turn = { AGENT: 'Ваш ход', CLIENT: 'Ход клиента', BANK: 'Ход банка', NOBODY: 'Завершено' };
const access: Record<MandateStatus, string> = {
  PENDING: 'Ожидает подтверждения клиента',
  ACTIVE: 'Действует',
  REVOKED: 'Отозван',
  EXPIRED: 'Истёк',
};
/** Сколько заявка ждёт агента: минуты — только пока их мало */
export function waiting(minutes: number): string {
  if (minutes < 60) return `ждёт ${minutes} мин.`;
  if (minutes < 1440) return `ждёт ${Math.floor(minutes / 60)} ч.`;
  return `ждёт ${Math.floor(minutes / 1440)} дн.`;
}
const closed = ['REJECTED', 'CANCELLED', 'DISBURSED'];
type Props = { data: Portfolio; refresh(): void };

function Applications({ items, clients }: { items: Application[]; clients: Mandate[] }) {
  return items.length ? (
    <ul className="agent-list">
      {items.map((a) => (
        <li key={a.id}>
          <div>
            <Link to={appUrl(a)}>
              {a.number} · {a.productName}
            </Link>
            <small>
              {clientLabel(clients, a.companyInn)} · {formatRub(a.amount)}
            </small>
          </div>
          <div>
            <StatusBadge status={a.status} />
            <small>{turn[a.nextStep.turn]}</small>
          </div>
        </li>
      ))}
    </ul>
  ) : (
    <p className="muted">Заявок с такими условиями пока нет.</p>
  );
}
export function Home({ data }: { data: Portfolio }) {
  const [q, setQ] = useState('');
  const [who, setWho] = useState('');
  const apps = data.applications;
  const visible = apps.filter(
    (a) =>
      (!who || who === a.nextStep.turn) &&
      `${a.number} ${clientLabel(data.clients, a.companyInn)} ${data.clients.find(c => c.companyInn === a.companyInn && c.status === 'ACTIVE' && c.rights.includes('VIEW_APPLICATIONS'))?.companyName ?? ''} ${a.productName}`.toLowerCase().includes(q.trim().toLowerCase()),
  );
  const firstName = data.me.name.split(' ')[0];
  const hour = new Date().getHours();
  const hello = hour < 6 ? 'Доброй ночи' : hour < 12 ? 'Доброе утро' : hour < 18 ? 'Добрый день' : 'Добрый вечер';
  return (
    <>
      <section className="agent-hero agent-holo">
        <div>
          <p className="agent-eyebrow">{data.me.organization}</p>
          <h1>Задачи и заявки</h1>
          <p className="agent-hero-text">
            {hello}, {firstName}!{' '}
            {data.tasks.length
              ? `Ваших действий ждут заявки: ${data.tasks.length}. Начните с тех, что ждут дольше.`
              : 'Сейчас всё на стороне клиентов и банка — новые задачи появятся здесь.'}
          </p>
        </div>
        <Mascot pose={data.tasks.length ? 'wait' : 'hello'} height={150} className="agent-hero-cat" />
      </section>
      <div className="agent-kpis">
        {[
          ['В работе', apps.filter((a) => !closed.includes(a.status)).length],
          ['Подтверждено клиентом', apps.filter((a) => a.submittedAt).length],
          ['Выдано', apps.filter((a) => a.status === 'DISBURSED').length],
          ['Начислено', formatRub(data.commissions.reduce((s, c) => s + c.amount, 0))],
        ].map(([k, v]) => (
          <div key={k}>
            <small>{k}</small>
            <strong>{v}</strong>
          </div>
        ))}
      </div>
      <section className="card">
        <h2>Требуют действия</h2>
        {data.tasks.length ? (
          <ul className="agent-list">
            {data.tasks.map((t) => (
              <li key={t.application.id}>
                <div>
                  <Link to={appUrl(t.application)}>{t.step.title}</Link>
                  <small>
                    {t.application.number} · {clientName(data.clients, t.application.companyInn)} · {waiting(t.waitingMinutes)}
                  </small>
                </div>
                <span>{t.step.hint}</span>
              </li>
            ))}
          </ul>
        ) : (
          <EmptyState compact><p>Сейчас задач нет.</p></EmptyState>
        )}
      </section>
      <BankOffers offers={data.offers} clients={data.clients} />
      <section className="card">
        <h2>Все заявки</h2>
        <div className="agent-row">
          <label>
            Номер, клиент, ИНН или продукт
            <input type="search" value={q} onChange={(e) => setQ(e.target.value)} />
          </label>
          <label>
            Чей ход
            <select value={who} onChange={(e) => setWho(e.target.value)}>
              <option value="">Все</option>
              {Object.entries(turn).map(([k, v]) => (
                <option key={k} value={k}>
                  {v}
                </option>
              ))}
            </select>
          </label>
        </div>
        <Applications items={visible} clients={data.clients} />
      </section>
    </>
  );
}
function RequestRenewal({ mandate, refresh }: { mandate: Mandate; refresh: () => void }) {
  const [pending, setPending] = useState(false);
  const [error, setError] = useState('');
  if (mandate.renewal) return <small>Продление до {formatDate(mandate.renewal.proposedUntil)} ждёт ответа клиента.</small>;
  return (
    <form onSubmit={async (event) => {
      event.preventDefault();
      const days = Number(new FormData(event.currentTarget).get('days'));
      setPending(true);
      setError('');
      try {
        await call(`/mandates/${mandate.id}/renewals`, 'POST', { days });
        refresh();
      } catch (err) {
        setError((err as Error).message);
      } finally {
        setPending(false);
      }
    }}>
      <label>Продлить на сколько дней <input name="days" type="number" min={1} max={365} defaultValue={90} required /></label>
      <button disabled={pending}>Запросить продление</button>
      {error && <p role="alert">{error}</p>}
    </form>
  );
}

export function Clients({ data, refresh }: Props) {
  const { inn } = useParams();
  const [msg, setMsg] = useState('');
  const [innError, setInnError] = useState('');
  const [busy, setBusy] = useState(false);
  const accounts = inn ? data.clients.filter((c) => c.companyInn === inn) : data.clients;
  return (
    <>
      <h1>{inn ? clientName(data.clients, inn) : 'Клиенты'}</h1>
      {inn && <BankOffers offers={data.offers.filter(o=>o.companyInn===inn)} clients={data.clients}/>}
      {inn && <Link to="/agent/clients">Все клиенты</Link>}
      {inn && accounts.some((c) => c.status === 'ACTIVE' && c.rights.includes('VIEW_APPLICATIONS')) && (
        <ClientProfileCard key={inn} inn={inn} />
      )}
      <section className="card">
        <h2>Доступы</h2>
        {accounts.length ? (
          <ul className="agent-list">
            {accounts.map((c) => (
              <li key={c.id}>
                <div>
                  <Link to={`/agent/clients/${c.companyInn}`}>{clientLabel(data.clients, c.companyInn)}</Link>
                  <small>
                    {access[c.status]} · до {formatDate(c.validUntil)}
                  </small>
                  {(c.status === 'REVOKED' || c.status === 'EXPIRED') && <a href={`/agent/clients/${c.companyInn}#mandate-request`}>Запросить доступ снова</a>}
                  {c.status === 'PENDING' && import.meta.env.VITE_DEMO === 'true' && <a href={'/app/start?inn=' + c.companyInn}>Открыть кабинет клиента в демо</a>}
                  <small>{c.rights.map((r) => rights[r]).join(', ')}</small>
                </div>
                {c.status === 'ACTIVE' && <RequestRenewal mandate={c} refresh={refresh} />}
                {c.status === 'ACTIVE' && c.rights.includes('PREPARE_APPLICATIONS') && (
                  <Link to={`/agent/clients/${c.companyInn}/new`}>Новая заявка</Link>
                )}
              </li>
            ))}
          </ul>
        ) : (
          <EmptyState compact><p>Доступов пока нет.</p></EmptyState>
        )}
      </section>
      {inn && (
        <section className="card">
          <h2>Заявки клиента</h2>
          <Applications items={data.applications.filter((a) => a.companyInn === inn)} clients={data.clients} />
        </section>
      )}
      {inn && accounts.some((c) => c.status === 'ACTIVE' && c.rights.includes('PREPARE_APPLICATIONS')) && (
        <AgentAssistant key={inn}><ProposalForm inn={inn} refresh={refresh} /><ActionLog inn={inn} refresh={refresh} /></AgentAssistant>
      )}
      <form
        id="mandate-request"
        className="card"
        onSubmit={async (e) => {
          e.preventDefault();
          if (busy) return;
          const f = new FormData(e.currentTarget);
          const enteredInn = String(f.get('inn') ?? '').replace(/\s/g, '');
          const problem = innReason(enteredInn);
          const selected = ['VIEW_APPLICATIONS', ...f.getAll('right').filter(r => r !== 'VIEW_APPLICATIONS')];
          if (problem) {
            setMsg('');
            setInnError(problem);
            e.currentTarget.querySelector<HTMLInputElement>('[name="inn"]')?.focus();
            return;
          }
          setBusy(true);
          setMsg('');
          try {
            const result = await call<{status: MandateStatus}>('/mandates', 'POST', {
              inn: enteredInn,
              termDays: Number(f.get('days')),
              rights: selected,
            });
            setMsg(result.status === 'ACTIVE' ? 'Доступ уже действует. Права указаны в списке.' : 'Ожидает подтверждения клиента. Клиент найдёт запрос в разделе «Агенты».');
            refresh();
          } catch (err) {
            setMsg((err as Error).message);
          } finally {
            setBusy(false);
          }
        }}
      >
        <h2>Запросить доступ</h2>
        <div className="agent-row">
          <label>
            ИНН клиента
            <input
              key={inn}
              defaultValue={inn}
              name="inn"
              required
              onInput={e => { e.currentTarget.value = e.currentTarget.value.replace(/\s/g, ''); setInnError(''); }}
              aria-invalid={innError ? true : undefined}
              aria-describedby={innError ? 'agent-inn-error' : undefined}
              inputMode="numeric"
              maxLength={24}
            />
            {innError && <small id="agent-inn-error" role="alert">{innError}</small>}
          </label>
          <label>
            Срок, дней
            <input name="days" type="number" min="1" max="365" defaultValue="90" required />
          </label>
        </div>
        <fieldset>
          <legend>Запрашиваемые права</legend>
          {(Object.keys(rights) as Right[]).map((r) => (
            <label className="agent-check" key={r}>
              <input name="right" type="checkbox" value={r} disabled={r === 'VIEW_APPLICATIONS'} defaultChecked />
              {rights[r]}
            </label>
          ))}
        </fieldset>
        <button className="primary" disabled={busy}>Отправить запрос</button>
        {msg && <p role="status">{msg}</p>}
      </form>
    </>
  );
}
export function Commissions({ data }: { data: Portfolio }) {
  const accrued = new Map<string, number>();
  for (const commission of data.commissions) {
    accrued.set(commission.applicationId, (accrued.get(commission.applicationId) ?? 0) + commission.amount);
  }
  const pending = data.applications.flatMap((application) => {
    const offer = application.decision?.offer;
    if (!offer) return [];
    const partial = application.status === 'DISBURSED' && (offer.tranches?.length ?? 0) > 1;
    if (!partial && closed.includes(application.status)) return [];
    const rest = Math.min(150000, Math.round(offer.amount * 0.005 * 100) / 100) - (accrued.get(application.id) ?? 0);
    return rest > 0 ? [{ application, rest, partial }] : [];
  });
  return (
    <>
      <h1>Вознаграждение</h1>
      <p>Модель: банк начисляет 0,5% выданной суммы, до 150 000 ₽ на заявку.</p>
      <section className="card">
        <h2>Начислено · {formatRub(data.commissions.reduce((s, c) => s + c.amount, 0))}</h2>
        {data.commissions.length ? (
          <ul className="agent-list">
            {data.commissions.map((c) => {
              const a = data.applications.find((x) => x.id === c.applicationId);
              return (
                <li key={c.id}>
                  <div>
                    {a ? <Link to={appUrl(a)}>{a.number}</Link> : 'Выдача кредита'}
                    <small>
                      {formatDate(c.accruedAt)} · {a?.tranches?.length || c.trancheNo > 1 ? `транш ${c.trancheNo} · ` : ''}выдано {formatRub(c.baseAmount)}
                    </small>
                  </div>
                  <b>{formatRub(c.amount)}</b>
                </li>
              );
            })}
          </ul>
        ) : (
          <EmptyState compact><p>Начислений пока нет.</p></EmptyState>
        )}
      </section>
      <section className="card">
        <h2>Ожидаемое вознаграждение</h2>
        {pending.length ? (
          <ul className="agent-list">
            {pending.map(({ application, rest, partial }) => (
              <li key={application.id}>
                <div>
                  <Link to={appUrl(application)}>{application.number}</Link>
                  <small>{partial ? 'Если банк выдаст все оставшиеся транши' : 'При выдаче кредита'}</small>
                </div>
                <b>{formatRub(rest)}</b>
              </li>
            ))}
          </ul>
        ) : (
          <p>Ожидаемых начислений нет.</p>
        )}
      </section>
    </>
  );
}
export function Notifications({ data, refresh }: Props) {
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  async function read(id?: string) {
    setBusy(true);
    setError('');
    try {
      await call(id ? `/notifications/${id}/read` : '/notifications/read', 'POST');
      refresh();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <>
      <h1>Уведомления</h1>
      <section className="card">
        {data.notifications.unread > 0 && (
          <button disabled={busy} onClick={() => void read()}>
            Прочитать все
          </button>
        )}
        {error && <p role="alert">{error}</p>}
        {data.notifications.items.length ? (
          <ul className="agent-list">
            {data.notifications.items.map((n) => {
              const a = data.applications.find((v) => v.id === n.applicationId);
              const c = data.clients.find((v) => v.id === n.mandateId);
              return (
                <li key={n.id}>
                  <div>
                    <strong>{n.title}</strong>
                    <small>
                      {formatMoment(n.createdAt)} · {n.read ? 'Прочитано' : 'Новое'}
                    </small>
                    <p>{n.text}</p>
                    {a ? (
                      <Link to={appUrl(a)}>К заявке</Link>
                    ) : c ? (
                      <Link to={`/agent/clients/${c.companyInn}`}>К доступу</Link>
                    ) : null}
                  </div>
                  {!n.read && (
                    <button className="subtle" disabled={busy} onClick={() => void read(n.id)}>
                      Прочитано
                    </button>
                  )}
                </li>
              );
            })}
          </ul>
        ) : (
          <EmptyState compact><p>Новых уведомлений пока нет.</p></EmptyState>
        )}
      </section>
    </>
  );
}
