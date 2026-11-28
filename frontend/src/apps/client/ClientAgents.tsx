import { useInbox } from '../../shared/ui/Notifications';
import { LimitedInput } from '../../shared/ui/LimitHint';
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { ApiError, request } from '../../shared/api/client';
import { formatDate, formatRub } from '../../shared/domain/money';
import type { LoanApplication } from '../../shared/domain/types';
import { usePersona } from '../../shared/state/usePersona';
import { useStore } from '../../shared/state/store';
import { GatedNativeButton } from '../../shared/access/Gated';
import { AgentPlanSummary } from '../../shared/ui/AgentPlanSummary';
import { EmptyState, SkeletonRows } from '../../shared/ui/Loading';
import { productById } from '../../shared/domain/products';
import { AgreementLine, DealScheme, type AgentAgreement } from '../../shared/ui/AgentDeal';

interface Mandate {
  id: string;
  agentName: string;
  agentOrganization: string;
  status: string;
  rights: string[];
  termDays: number;
  validUntil: string;
  closedAt?: string;
  renewal?: { id: string; proposedUntil: string };
  agreement?: AgentAgreement;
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

/**
 * Карточка доступа агента: права — переключаемые плашки, срок — поле рядом.
 * Ждущий запрос клиент подтверждает с выбранными правами и сроком, действующий — меняет без отзыва.
 */
function MandateEditor({ mandate: m, base, busy: outerBusy, saved, revoke }: {
  mandate: Mandate; base: string; busy: boolean; saved(): void; revoke(): void;
}) {
  const pending = m.status === 'PENDING';
  const [chosen, setChosen] = useState(m.rights);
  const [days, setDays] = useState(pending ? String(m.termDays) : '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const shown = Object.entries(rights).filter(([r]) => !pending || m.rights.includes(r));
  const changed = days.trim() !== '' || chosen.length !== m.rights.length || chosen.some((r) => !m.rights.includes(r));
  const maxDays = pending ? m.termDays : 365;
  const daysNumber = Number(days);
  const daysProblem = days.trim() === ''
    ? (pending ? 'Укажите срок доступа' : null)
    : !Number.isInteger(daysNumber) || daysNumber < 1 || daysNumber > maxDays ? `Срок — от 1 до ${maxDays} дней` : null;
  const reason = busy || outerBusy ? 'Дождитесь завершения операции' : daysProblem ?? (!pending && !changed ? 'Измените права или срок' : null);
  const id = 'mandate-' + m.id;
  return (
    <form
      className="mandate-form"
      onSubmit={async (e) => {
        e.preventDefault();
        if (reason) return;
        setBusy(true);
        setError('');
        try {
          await request(pending ? 'POST' : 'PUT', base + '/mandates/' + m.id + (pending ? '/confirm' : ''), {
            rights: chosen, termDays: days ? daysNumber : null,
          });
          setDays('');
          saved();
        } catch (err) { setError((err as Error).message); } finally { setBusy(false); }
      }}
    >
      <dl className="mandate-facts">
        <div>
          <dt>{pending ? 'Срок после подтверждения' : 'Действует до'}</dt>
          <dd>{pending ? m.termDays + ' дн.' : formatDate(m.validUntil)}</dd>
        </div>
        <div>
          <dt id={id + '-rights'}>Права агента</dt>
          <dd className="mandate-rights" role="group" aria-labelledby={id + '-rights'}>
            {shown.map(([r, label]) => (
              <label key={r} className="mandate-right">
                <input
                  type="checkbox"
                  checked={chosen.includes(r)}
                  disabled={r === 'VIEW_APPLICATIONS' || busy}
                  onChange={(e) => setChosen(e.target.checked ? [...chosen, r] : chosen.filter((right) => right !== r))}
                />
                {label}
              </label>
            ))}
          </dd>
        </div>
      </dl>
      <div className="mandate-days">
        <label htmlFor={id + '-days'}>{pending ? 'Срок доступа, дней' : 'Новый срок от сегодня, дней'}</label>
        <LimitedInput id={id + '-days'} type="number" inputMode="numeric" min={1} max={maxDays} value={days} disabled={busy}
          format={(n) => `${n} дн.`} aria-describedby={id + '-days-hint'} onValue={setDays} />
        <small id={id + '-days-hint'}>{pending ? `Не больше ${m.termDays} дн. — столько попросил агент` : 'Оставьте пустым, чтобы дата не менялась'}</small>
      </div>
      <p className="small muted mandate-note">
        {pending
          ? 'Снимите права, которые не хотите давать. Просмотр своих заявок нужен агенту всегда.'
          : 'Если отключить подготовку заявок, черновики агента сохранятся — он продолжит, когда вы снова разрешите.'}
      </p>
      <div className="mandate-actions">
        <GatedNativeButton type="submit" className="btn-main" reason={reason}>
          {pending ? 'Подтвердить доступ' : 'Сохранить права'}
        </GatedNativeButton>
        <button type="button" className={pending ? 'btn-soft' : 'btn-danger'} disabled={busy || outerBusy} onClick={revoke}>
          {pending ? 'Отклонить запрос' : 'Отозвать доступ'}
        </button>
      </div>
      {error && <p role="alert" className="notif-error">{error}</p>}
    </form>
  );
}

export function ClientAgents() {
  const { persona } = usePersona();
  const { applications } = useStore();
  const base = '/companies/' + persona.company.inn;
  const mandates = useInbox<Mandate[]>(base + '/mandates');
  const records = [...new Map(mandates.data?.map(m => [m.id, m])).values()];
  const current = records.filter(m => m.status === 'ACTIVE' || m.status === 'PENDING');
  const history = records.filter(m => m.status === 'REVOKED' || m.status === 'EXPIRED');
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
    <main className="page stack agents-page">
      <h1>Агенты</h1>
      <p className="agents-lead">
        Банк платит агенту 0,5% выданной суммы. Можно без посредника: <Link to="/app/ai-agent">ИИ-ассистент банка</Link> соберёт заявку сам, а эти 0,5% мы вернём вам после выдачи.
      </p>
      <section className="card agents-card">
        <header className="agents-head">
          <h2>Заявки на подтверждение</h2>
          {awaiting.length > 0 && <span className="notif-count">{awaiting.length}</span>}
        </header>
        <p className="agents-lead">Агент подготовил заявку. В банк она уйдёт только после вашей проверки и согласий.</p>
        {awaiting.length ? (
          <ul className="agents-apps">
            {awaiting.map((a) => (
              <li key={a.id}>
                <Link to={'/app/applications/' + a.id} className="agents-app">
                  <span className="notif-icon application" aria-hidden="true">
                    <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
                      <path d="M7 3h7l4 4v14H7zM14 3v4h4M10 12h5m-5 4h5" />
                    </svg>
                  </span>
                  <span className="agents-app-main">
                    <b>{productById(a.productId).name} · {a.number}</b>
                    <small>{a.agent ? 'Подготовил ' + a.agent.name + (a.agent.organization ? ', ' + a.agent.organization : '') : 'Подготовил агент'}</small>
                  </span>
                  <span className="agents-app-sum">{formatRub(a.amount)}</span>
                  <span className="agents-app-go">Проверить</span>
                </Link>
              </li>
            ))}
          </ul>
        ) : (
          <EmptyState compact><p>Заявок на подтверждение пока нет.</p></EmptyState>
        )}
      </section>
      <section className="card agents-card">
        <header className="agents-head">
          <h2>Доступ к вашей компании</h2>
        </header>
        <p className="agents-lead">Агент работает по договору с банком и получает вознаграждение от банка, вы агенту не платите. Согласия и оферту подписываете сами.</p>
        <details className="deal-details">
          <summary>Кто с кем и о чём договорился</summary>
          <DealScheme you="client" />
        </details>
        {(error || mandates.error) && (
          <p role="alert" className="notif-error">
            {error || mandates.error}{' '}
            <button type="button" className="notif-btn" onClick={mandates.refresh}>Обновить</button>
          </p>
        )}
        {!mandates.data && !mandates.error && <SkeletonRows rows={2} label="Загружаем доступы…" />}
        {mandates.data?.length === 0 && <EmptyState compact><p>Запросов доступа пока нет.</p></EmptyState>}
        {current.map((m) => (
          <article key={m.id} className="mandate">
            <div className="mandate-who">
              <span className="mandate-avatar" aria-hidden="true">{initials(m.agentName)}</span>
              <div>
                <h3>{m.agentName}</h3>
                <span className="mandate-org">{m.agentOrganization}</span>
                <AgreementLine agreement={m.agreement} />
              </div>
              <span className={`mandate-status ${m.status.toLowerCase()}`}>{statuses[m.status] ?? m.status}</span>
            </div>
            {m.renewal && (
              <div className="mandate-renewal">
                <p>Агент просит продлить доступ до {formatDate(m.renewal.proposedUntil)}. После продления он сможет {m.rights.map(r => rights[r]).join(', ')}.</p>
                <div className="mandate-actions">
                  <button type="button" className="btn-main" disabled={busy} onClick={() => void respond(m.id, 'renewals/' + m.renewal!.id, { approve: true })}>
                    Подтвердить продление
                  </button>
                  <button type="button" className="btn-soft" disabled={busy} onClick={() => void respond(m.id, 'renewals/' + m.renewal!.id, { approve: false })}>
                    Отклонить продление
                  </button>
                </div>
              </div>
            )}
            <MandateEditor
              key={[m.id, m.status, m.rights.join(), m.validUntil].join('|')}
              mandate={m}
              base={base}
              busy={busy}
              saved={mandates.refresh}
              revoke={() => void respond(m.id, 'revoke')}
            />
          </article>
        ))}
        {history.length > 0 && (
          <details className="deal-details">
            <summary>Отозванные и истёкшие согласия ({history.length})</summary>
            <ul className="mandate-history">
              {history.map(m => (
                <li key={m.id}>
                  <strong>{m.agentName}</strong> · {m.agentOrganization}
                  <div>{statuses[m.status]} · {new Date(m.status === 'REVOKED' && m.closedAt ? m.closedAt : m.validUntil).toLocaleDateString('ru-RU')}</div>
                  <div className="small muted">{m.rights.map(r => rights[r] ?? r).join(', ')}</div>
                  <AgreementLine agreement={m.agreement} />
                </li>
              ))}
            </ul>
          </details>
        )}
      </section>
    </main>
  );
}


/** Инициалы агента для аватара: «Ирина Соколова» → ИС */
function initials(name: string) {
  return name.split(/\s+/).filter(Boolean).slice(0, 2).map((w) => w[0]).join('').toUpperCase();
}

const consents = [
  ['creditBureau', 'Согласен на запрос кредитной истории в БКИ'],
  ['personalData', 'Согласен на обработку персональных данных'],
  ['taxData', 'Согласен на получение сведений ФНС'],
] as const;

export function DraftConfirmation({ application: a }: { application: LoanApplication }) {
  const { refresh } = useStore();
  const checks = useInbox<{ finished: boolean; checked: string[]; hasWarnings: boolean }>('/companies/' + a.companyInn + '/applications/' + a.id + '/checks');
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
    <section className="card stack agent-review">
      <h2>Проверьте заявку перед отправкой</h2>
      <p className="agent-review-who">
        {a.agent?.name} · {a.agent?.organization}. Агент получает вознаграждение от банка.
      </p>
      <dl className="agent-review-terms">
        <div><dt>Сумма</dt><dd>{formatRub(a.amount)}</dd></div>
        <div><dt>Срок</dt><dd>{a.termMonths} мес.</dd></div>
        <div><dt>Цель</dt><dd>{a.purpose}</dd></div>
        <div><dt>Редакция</dt><dd>{a.agent?.revision}</dd></div>
      </dl>
      {checks.data && (
        <p className="agent-review-checks">
          {checks.data.finished ? 'Проверены' : 'Проверяем'}: {checks.data.checked.join(', ')}
          {checks.data.hasWarnings ? ' — есть предупреждения' : ''}
        </p>
      )}
      <AgentPlanSummary plan={a.tranches} advice={a.trancheAdvice}/>
      {a.events
        .filter((e) => e.role === 'AGENT' && e.note?.startsWith(`Изменения: редакция ${a.agent?.revision},`))
        .map((e, i) => (
          <p key={i}>{e.note}</p>
        ))}
      <fieldset className="agent-review-consents">
        <legend>Ваши согласия</legend>
        {consents.map(([key, label]) => (
          <label key={key}>
            <input type="checkbox" checked={!!signed[key]} onChange={(e) => setSigned({ ...signed, [key]: e.target.checked })} />
            {label}
          </label>
        ))}
      </fieldset>
      <GatedNativeButton
        type="button"
        className="btn-main"
        disabled={busy}
        reason={consents.every(([key]) => signed[key]) ? null : 'Отметьте все согласия, чтобы отправить заявку в банк'}
        onClick={() => void act('confirm')}
      >
        {a.tranches?.length ? 'Подтвердить план и отправить в банк' : 'Подтвердить и отправить в банк'}
      </GatedNativeButton>
      <label className="agent-review-comment">
        Что исправить агенту
        <textarea value={comment} onChange={(e) => setComment(e.target.value)} maxLength={400} placeholder="Например: срок 36 месяцев вместо 24" />
      </label>
      <div className="row agent-review-actions">
        <GatedNativeButton
          type="button"
          className="btn-soft"
          disabled={busy}
          reason={comment.trim() ? null : 'Напишите, что исправить, и агент получит заявку обратно'}
          onClick={() => void act('return')}
        >
          Вернуть агенту
        </GatedNativeButton>
        <button type="button" className="btn-danger" disabled={busy} onClick={() => void act('cancel')}>
          Отклонить заявку
        </button>
      </div>
      {error && <p role="alert">{error}</p>}
    </section>
  );
}
