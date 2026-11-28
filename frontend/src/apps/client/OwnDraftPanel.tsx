import { checksText, gates } from '../../shared/domain/draftChecks';
import { useState } from 'react';
import { Link } from 'react-router-dom';
import { request } from '../../shared/api/client';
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
  async function action(fn: () => Promise<unknown>) {
    if (busy) return;
    setBusy(true);
    setError('');
    try { await fn(); await refresh(); }
    catch (e) { setError((e as Error).message); }
    finally { checks.refresh(); setBusy(false); }
  }
  return <section className="card stack">
    <h3>Ваш черновик · редакция {app.draftRevision}</h3>
    <Link to={`/app/apply/${app.productId}?draft=${app.id}`}>Изменить условия</Link>
    <DocumentUpload onUpload={file => uploadDocument(app.id, file)} />
    {app.documents.length > 0 && <><h4>Сохранённые документы</h4>
      <ul>{app.documents.map((name, i) => <li key={i}>{name}</li>)}</ul></>}
    <h4>Проверки</h4>
    {pending && !checks.error && <p role="status">Проверяем текущую редакцию…</p>}
    <ul>{items.map(x => <li key={x.gate}>{gates[x.gate] ?? x.gate} · {checksText[x.status] ?? x.status} · {x.message}</li>)}</ul>
    <button disabled={busy} onClick={() => void action(() => request('POST', base + '/draft/checks/retry'))}>Повторить проверки</button>
    {warning && checks.data && <label><input type="checkbox" checked={ack === checks.data.token}
      onChange={e => setAck(e.target.checked ? checks.data!.token : '')} />Я ознакомился с предупреждениями</label>}
    <fieldset disabled={busy}><legend>Согласия для отправки</legend>
      {consentFields.map(([k,label]) => <label key={k}><input type="checkbox" checked={!!signed[k]}
        onChange={e => setSigned({...signed, [k]:e.target.checked})} />{label}</label>)}
    </fieldset>
    <button disabled={busy || pending || blocked || !!checks.error || !consentFields.every(([k]) => signed[k]) || (warning && ack !== checks.data?.token)}
      onClick={() => void action(() => request('POST', base + '/confirm', {revision: app.draftRevision, consents: signed,
        acknowledgeWarnings: warning && ack === checks.data?.token, checkToken: checks.data?.token}))}>Отправить в банк</button>
    {(error || checks.error) && <p role="alert">{error || checks.error}</p>}
  </section>;
}
