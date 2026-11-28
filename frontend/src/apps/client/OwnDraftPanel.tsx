import { checksText, gates } from '../../shared/domain/draftChecks';
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { request } from '../../shared/api/client';
import { GatedNativeButton } from '../../shared/access/Gated';
import { formatRub } from '../../shared/domain/money';
import type { LoanApplication } from '../../shared/domain/types';
import { useStore } from '../../shared/state/store';
import { DocumentUpload } from '../../shared/ui/DocumentUpload';
import { useInbox } from '../../shared/ui/Notifications';

interface Checks {
  revision: number;
  token: string;
  items: Array<{gate: string; status: string; message: string}>;
}
const consentFields = [
  ['creditBureau', 'Согласие на запрос кредитной истории'],
  ['personalData', 'Согласие на обработку персональных данных'],
  ['taxData', 'Согласие на получение сведений ФНС'],
];

/** Цвет и значок проверки: зелёная — пройдена, жёлтая — предупреждение, красная — нужно исправить, серая — в работе */
function tone(status: string): 'ok' | 'warn' | 'bad' | 'run' {
  if (status === 'PASSED') return 'ok';
  if (status === 'BLOCKED') return 'bad';
  if (status === 'WARNING' || status === 'FAILED') return 'warn';
  return 'run';
}
const toneMark = { ok: '✓', warn: '!', bad: '×', run: '' };

export function OwnDraftPanel({ app }: { app: LoanApplication }) {
  const { refresh, uploadDocument } = useStore();
  const base = `/companies/${app.companyInn}/applications/${app.id}`;
  const checks = useInbox<Checks>(base + '/draft/checks', 2000);
  const [ack, setAck] = useState('');
  const [signed, setSigned] = useState<Record<string, boolean>>({});
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const items = checks.data?.items ?? [];
  const pending = checks.data?.revision !== app.draftRevision || !items.length ||
    items.some(x => ['QUEUED','RUNNING','SUPERSEDED'].includes(x.status));
  const warning = items.some(x => ['WARNING','FAILED'].includes(x.status));
  const blocked = items.some(x => x.status === 'BLOCKED');
  const passed = items.filter(x => x.status === 'PASSED').length;
  async function action(fn: () => Promise<unknown>) {
    if (busy) return;
    setBusy(true);
    setError('');
    try { await fn(); await refresh(); }
    catch (e) { setError((e as Error).message); }
    finally { checks.refresh(); setBusy(false); }
  }
  // Почему отправить нельзя — текстом у кнопки, а не серой кнопкой без объяснений
  const reason = checks.error ? 'Не удалось получить результаты проверок — нажмите «Повторить проверки»'
    : pending ? 'Дождитесь окончания проверок'
    : blocked ? 'Исправьте то, что отмечено красным в проверках'
    : warning && ack !== checks.data?.token ? 'Отметьте, что ознакомились с предупреждениями'
    : !consentFields.every(([k]) => signed[k]) ? 'Отметьте все согласия, чтобы отправить заявку в банк'
    : null;
  return <section className="card own-draft">
    <header className="own-draft-head">
      <h3>Ваш черновик<span className="sr-only"> · </span><span className="own-draft-rev">редакция {app.draftRevision}</span></h3>
      <p>Заявка ещё не в банке. Проверьте условия, приложите документы и отправьте, когда всё будет готово.</p>
    </header>

    <div className="own-draft-terms">
      <dl className="agent-review-terms">
        <div><dt>Сумма</dt><dd>{formatRub(app.amount)}</dd></div>
        <div><dt>Срок</dt><dd>{app.termMonths} мес.</dd></div>
        <div><dt>Цель</dt><dd>{app.purpose}</dd></div>
      </dl>
      <Link className="btn-soft own-draft-edit" to={`/app/apply/${app.productId}?draft=${app.id}`}>
        <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="M4 20h4L19 9l-4-4L4 16v4ZM13.5 6.5l4 4" />
        </svg>
        Изменить условия
      </Link>
    </div>

    <section className="own-draft-block">
      <h4>Документы</h4>
      <DocumentUpload onUpload={file => uploadDocument(app.id, file)} />
      {app.documents.length > 0 && <ul className="own-draft-docs" aria-label="Сохранённые документы">
        {app.documents.map((name, i) => <li key={i}>
          <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <path d="M7 3h7l4 4v14H7zM14 3v4h4" />
          </svg>
          <span title={name}>{name}</span>
        </li>)}
      </ul>}
    </section>

    <section className="own-draft-block">
      <div className="own-draft-row">
        <h4>Проверки{items.length > 0 && !pending && <span className="own-draft-count">{passed} из {items.length}</span>}</h4>
        <button type="button" className="btn-soft own-draft-retry" disabled={busy} onClick={() => void action(() => request('POST', base + '/draft/checks/retry'))}>
          <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <path d="M20 11a8 8 0 1 0-2.3 5.7M20 4v7h-7" />
          </svg>
          Повторить проверки
        </button>
      </div>
      {pending && !checks.error && <p role="status" className="own-draft-pending">Проверяем текущую редакцию…</p>}
      {items.length > 0 && <ul className="own-draft-checks">
        {items.map(x => {
          const t = tone(x.status);
          return <li key={x.gate} className={t}>
            <span className="own-draft-mark" aria-hidden="true">{toneMark[t]}</span>
            <div>
              <b>{gates[x.gate] ?? x.gate}</b>
              {x.message && <p>{x.message}</p>}
            </div>
            <span className="own-draft-status">{checksText[x.status] ?? x.status}</span>
          </li>;
        })}
      </ul>}
      {warning && checks.data && <label className="own-draft-ack">
        <input type="checkbox" checked={ack === checks.data.token}
          onChange={e => setAck(e.target.checked ? checks.data!.token : '')} />
        Я ознакомился с предупреждениями
      </label>}
    </section>

    <fieldset className="agent-review-consents" disabled={busy}>
      <legend>Согласия для отправки</legend>
      {consentFields.map(([k,label]) => <label key={k}><input type="checkbox" checked={!!signed[k]}
        onChange={e => setSigned({...signed, [k]:e.target.checked})} />{label}</label>)}
    </fieldset>

    <GatedNativeButton type="button" className="btn-main own-draft-send" disabled={busy} reason={reason}
      onClick={() => void action(() => request('POST', base + '/confirm', {revision: app.draftRevision, consents: signed,
        acknowledgeWarnings: warning && ack === checks.data?.token, checkToken: checks.data?.token}))}>
      {busy ? 'Отправляем…' : 'Отправить в банк'}
    </GatedNativeButton>
    {(error || checks.error) && <p role="alert" className="own-draft-error">{error || checks.error}</p>}
  </section>;
}
