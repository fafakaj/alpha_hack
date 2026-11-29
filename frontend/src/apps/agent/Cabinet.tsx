import { innReason } from '../../shared/domain/reasons';
import { LimitedInput } from '../../shared/ui/LimitHint';
import { useAutoRead } from '../../shared/ui/Notifications';
import { useState } from 'react';
import { Link, useParams, useSearchParams } from 'react-router-dom';
import { GROUP_TITLE, NO_FILTERS, worklist, type Filters, type Sort, type Turn } from './worklist';
import { formatDate, formatMoment, formatPercent, formatRub } from '../../shared/domain/money';
import { formatMoney } from '../../shared/domain/loans';
import { StatusBadge } from '../../shared/ui/StatusBadge';
import { appUrl, call, clientLabel, clientName, rights, type Application, type Mandate, type MandateStatus, type Right } from './api';
import type { Portfolio } from './main';
import { ClientProfileCard } from './ClientProfileCard';
import { AgentAssistant } from './AgentAssistant';
import { ProposalForm } from './Proposal';
import { ActionLog } from './ActionLog';
import { AgentHeroMascot } from './AgentHeroMascot';
import type { AssignedOffer } from './api';
import { EmptyState } from '../../shared/ui/Loading';
import { DealScheme, DealTaxes, fullDate, percent } from '../../shared/ui/AgentDeal';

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
export { waitingText as waiting } from './waiting';
import { waitingText as waiting } from './waiting';
const closed = ['REJECTED', 'CANCELLED', 'DISBURSED'];
type Props = { data: Portfolio; refresh(): void };

function Applications({ items, clients, waits }: { items: Application[]; clients: Mandate[]; waits?: Map<string, { waitingMinutes: number; step: { title: string } }> }) {
  return items.length ? (
    <ul className="agent-list">
      {items.map((a) => (
        <li key={a.id} className={waits?.has(a.id) ? 'agent-urgent' : undefined}>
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
            <small>
              {waits?.has(a.id) ? `${waits.get(a.id)!.step.title} · ${waiting(waits.get(a.id)!.waitingMinutes)}` : turn[a.nextStep.turn]}
            </small>
          </div>
        </li>
      ))}
    </ul>
  ) : (
    <p className="muted">Заявок с такими условиями пока нет.</p>
  );
}
const turnFilter: { value: Turn | ''; label: string }[] = [
  { value: '', label: 'Все' },
  { value: 'AGENT', label: 'Ждут вас' },
  { value: 'CLIENT', label: 'У клиента' },
  { value: 'BANK', label: 'В банке' },
  { value: 'NOBODY', label: 'Завершены' },
];
const sorts: Record<Sort, string> = { urgent: 'По срочности', new: 'Сначала новые', amount: 'Сначала крупные' };

/** Все заявки агента: сверху ждущие его, ниже в работе, внизу завершённые; фильтры живут в адресе страницы */
function AllApplications({ data }: { data: Portfolio }) {
  const [params, setParams] = useSearchParams();
  const filters: Filters = {
    q: params.get('q') ?? '',
    turn: (params.get('turn') ?? '') as Filters['turn'],
    client: params.get('client') ?? '',
    product: params.get('product') ?? '',
    sort: (sorts[params.get('sort') as Sort] ? params.get('sort') : 'urgent') as Sort,
  };
  const set = (patch: Partial<Filters>) => {
    const next = { ...filters, ...patch };
    const out = new URLSearchParams();
    (Object.keys(next) as (keyof Filters)[]).forEach((k) => {
      if (next[k] && next[k] !== NO_FILTERS[k]) out.set(k, next[k]);
    });
    setParams(out, { replace: true });
  };
  const apps = data.applications;
  const search = (a: Application) =>
    `${a.number} ${a.companyInn} ${clientLabel(data.clients, a.companyInn)} ${a.productName} ${a.purpose}`;
  const groups = worklist(apps, data.tasks, filters, search);
  const shown = groups.reduce((n, g) => n + g.items.length, 0);
  const filtered = filters.q || filters.turn || filters.client || filters.product;
  const clients = [...new Set(apps.map((a) => a.companyInn))].map((inn) => ({ inn, label: clientLabel(data.clients, inn) }));
  const products = [...new Map(apps.map((a) => [a.product, a.productName])).entries()];
  const waits = new Map(data.tasks.map((t) => [t.application.id, t]));
  return (
    <section className="card">
      <div className="agent-head agent-apps-head">
        <h2>Все заявки</h2>
        <small aria-live="polite">{filtered ? `Показано ${shown} из ${apps.length}` : `Всего ${apps.length}`}</small>
      </div>
      <div className="agent-chips" role="group" aria-label="Чей ход">
        {turnFilter.map((t) => {
          const count = t.value ? apps.filter((a) => a.nextStep.turn === t.value).length : apps.length;
          return (
            <button key={t.value} type="button" aria-pressed={filters.turn === t.value} onClick={() => set({ turn: t.value })}>
              {t.label} <span>{count}</span>
            </button>
          );
        })}
      </div>
      <div className="agent-filters">
        <label>
          Поиск
          <input type="search" value={filters.q} placeholder="Номер, клиент, ИНН, продукт или цель" onChange={(e) => set({ q: e.target.value })} />
        </label>
        <label>
          Клиент
          <select value={filters.client} onChange={(e) => set({ client: e.target.value })}>
            <option value="">Все клиенты</option>
            {clients.map((c) => (
              <option key={c.inn} value={c.inn}>{c.label}</option>
            ))}
          </select>
        </label>
        <label>
          Продукт
          <select value={filters.product} onChange={(e) => set({ product: e.target.value })}>
            <option value="">Все продукты</option>
            {products.map(([code, name]) => (
              <option key={code} value={code}>{name}</option>
            ))}
          </select>
        </label>
        <label>
          Сортировка
          <select value={filters.sort} onChange={(e) => set({ sort: e.target.value as Sort })}>
            {Object.entries(sorts).map(([k, v]) => (
              <option key={k} value={k}>{v}</option>
            ))}
          </select>
        </label>
      </div>
      {filtered && (
        <button type="button" className="subtle agent-reset" onClick={() => setParams(new URLSearchParams(), { replace: true })}>
          Сбросить фильтры
        </button>
      )}
      {groups.length ? (
        groups.map((g) => (
          <div key={g.group} className={`agent-group ${g.group}`}>
            <h3>
              {GROUP_TITLE[g.group]} <span>{g.items.length}</span>
            </h3>
            <Applications items={g.items} clients={data.clients} waits={waits} />
          </div>
        ))
      ) : (
        <EmptyState compact><p>{apps.length ? 'Под фильтры не подходит ни одна заявка.' : 'Заявок пока нет.'}</p></EmptyState>
      )}
    </section>
  );
}

export function Home({ data }: { data: Portfolio }) {
  const apps = data.applications;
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
        <AgentHeroMascot />
      </section>
      <div className="agent-kpis">
        {[
          ['В работе', apps.filter((a) => !closed.includes(a.status)).length],
          ['Подтверждено клиентом', apps.filter((a) => a.submittedAt).length],
          ['Выдано', apps.filter((a) => a.status === 'DISBURSED').length],
          ['Начислено', formatMoney(data.commissions.reduce((s, c) => s + c.amount, 0))],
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
      <AllApplications data={data} />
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
      <label>Продлить на сколько дней <DaysInput /></label>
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
            <DaysInput />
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
  const deal = data.agreement;
  const rate = deal?.rate ?? 0.005;
  const cap = deal?.maxAmount ?? 150000;
  const total = data.commissions.reduce((s, c) => s + c.amount, 0);
  // Ближайший акт: начисленное за текущий месяц банк перечислит до дня выплаты следующего
  const today = new Date().toISOString().slice(0, 10);
  const nextDue = data.commissions.map((c) => c.payoutDue).filter((d): d is string => !!d && d >= today).sort()[0];
  const nextAct = data.commissions.filter((c) => c.payoutDue === nextDue).reduce((s, c) => s + c.amount, 0);
  const accrued = new Map<string, number>();
  for (const commission of data.commissions) {
    accrued.set(commission.applicationId, (accrued.get(commission.applicationId) ?? 0) + commission.amount);
  }
  const pending = data.applications.flatMap((application) => {
    const offer = application.decision?.offer;
    if (!offer || application.product === 'OVERDRAFT') return [];
    const partial = application.status === 'DISBURSED' && (offer.tranches?.length ?? 0) > 1;
    if (!partial && closed.includes(application.status)) return [];
    const rest = Math.min(cap, Math.round(offer.amount * rate * 100) / 100) - (accrued.get(application.id) ?? 0);
    return rest > 0 ? [{ application, rest, partial }] : [];
  });
  return (
    <>
      <h1>Вознаграждение</h1>
      <section className="card agent-deal" aria-labelledby="agent-deal-title">
        <h2 id="agent-deal-title">Договор с банком</h2>
        {deal ? (
          <dl className="deal-facts">
            <div><dt>Агентский договор</dt><dd>№ {deal.number}<small>от {fullDate(deal.signedOn)}</small></dd></div>
            <div><dt>Сторона договора</dt><dd>{deal.legalName}<small>ИНН {deal.inn}{deal.ogrnip ? ` · ОГРНИП ${deal.ogrnip}` : ''}</small></dd></div>
            <div><dt>Вознаграждение</dt><dd>{percent(rate)} выданной суммы<small>По овердрафту — с каждой суммы, взятой из лимита. Всего до {formatRub(cap)} на заявку.</small></dd></div>
            <div><dt>Выплата</dt><dd>по акту за месяц<small>до {deal.payoutDay ?? 10}-го числа следующего месяца</small></dd></div>
          </dl>
        ) : (
          <p role="status">Договор с банком не найден — обратитесь к куратору партнёрской программы. Без договора банк не выплатит вознаграждение.</p>
        )}
        <DealTaxes agreement={deal} amount={total} />
        <details className="deal-details">
          <summary>Кто с кем и о чём договорился</summary>
          <DealScheme you="agent" agreement={deal} />
        </details>
      </section>
      <section className="card">
        <h2>Начислено · {formatMoney(total)}</h2>
        {nextDue && nextAct > 0 && <p className="small muted">В ближайшем акте {formatMoney(nextAct)} — банк перечислит до {fullDate(nextDue)}.</p>}
        {data.commissions.length ? (
          <ul className="agent-list">
            {data.commissions.map((c) => {
              const a = data.applications.find((x) => x.id === c.applicationId);
              return (
                <li key={c.id}>
                  <div>
                    {a ? <Link to={appUrl(a)}>{a.number}</Link> : 'Выдача кредита'}
                    <small>
                      {formatDate(c.accruedAt)} · {a?.product === 'OVERDRAFT' ? 'взято из лимита' : a?.tranches?.length ? `транш ${c.trancheNo} · выдано` : 'выдано'} {formatMoney(c.baseAmount)}
                      {c.payoutDue ? ` · выплата до ${fullDate(c.payoutDue)}` : ''}
                    </small>
                  </div>
                  <b>{formatMoney(c.amount)}</b>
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
  // Открыл раздел — уведомления прочитаны; новые остаются подсвеченными, пока агент на странице
  const fresh = useAutoRead(data.notifications.items.filter((n) => !n.read).map((n) => n.id), async () => {
    try {
      await call('/notifications/read', 'POST');
      setError('');
      refresh();
    } catch (e) {
      setError((e as Error).message);
    }
  });
  return (
    <>
      <h1>Уведомления</h1>
      <section className="card">
        {error && <p role="alert">{error}</p>}
        {data.notifications.items.length ? (
          <ul className="agent-list">
            {data.notifications.items.map((n) => {
              const a = data.applications.find((v) => v.id === n.applicationId);
              const c = data.clients.find((v) => v.id === n.mandateId);
              const isNew = !n.read || fresh.has(n.id);
              return (
                <li key={n.id} className={isNew ? 'notif-new' : undefined}>
                  <div>
                    <strong>{n.title}</strong>
                    <small>
                      {formatMoment(n.createdAt)} · {isNew ? 'Новое' : 'Прочитано'}
                    </small>
                    <p>{n.text}</p>
                    {a ? (
                      <Link to={appUrl(a)}>К заявке</Link>
                    ) : c ? (
                      <Link to={`/agent/clients/${c.companyInn}`}>К доступу · {clientName(data.clients, c.companyInn)}</Link>
                    ) : null}
                  </div>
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

/** Срок доступа в днях: 1–365, за границей — граница и подсказка рядом */
function DaysInput() {
  const [days, setDays] = useState('90');
  return <LimitedInput name="days" type="number" min={1} max={365} format={(n) => `${n} дн.`} value={days} onValue={setDays} required />;
}
