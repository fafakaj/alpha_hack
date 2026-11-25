import { useState } from 'react';
import { call, type Application, type ContactAgreement } from './api';

function moscowInput(instant?: string) {
  return instant ? new Date(Date.parse(instant) + 3 * 3600000).toISOString().slice(0, 16) : '';
}

export function ContactForm({ app, path, saved }: { app: Application; path: string; saved(app: Application): void }) {
  const plan = app.activeContact;
  const [owner, setOwner] = useState<ContactAgreement['owner']>(plan?.owner ?? 'BANK');
  const [channel, setChannel] = useState(plan?.channel ?? '');
  const [evidence, setEvidence] = useState(plan?.evidence ?? '');
  const [promised, setPromised] = useState(moscowInput(plan?.promisedAt));
  const [check, setCheck] = useState(moscowInput(plan?.checkAt));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  async function submit(close: boolean) {
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      const agreement = close ? null : { owner, channel, evidence, promisedAt: promised ? promised + ':00+03:00' : null, checkAt: check ? check + ':00+03:00' : null };
      saved(await call<Application>(path + '/contact', 'PUT', { expectedUpdate: app.updatedAt, agreement }));
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  return (
    <details>
      <summary>Договорённость по заявке {app.number}</summary>
      <form className="stack" onSubmit={(e) => { e.preventDefault(); void submit(false); }}>
        <label>Кто должен ответить <select value={owner} onChange={(e) => setOwner(e.target.value as ContactAgreement['owner'])}>
          <option value="BANK">Банк</option><option value="CLIENT">Клиент</option><option value="AGENT">Агент</option>
        </select></label>
        <label>Где проверить ответ <input required maxLength={80} value={channel} onChange={(e) => setChannel(e.target.value)} /></label>
        <label>О чём договорились и с кем <textarea required maxLength={300} value={evidence} onChange={(e) => setEvidence(e.target.value)} /></label>
        <label>Обещанный срок, МСК (если известен) <input type="datetime-local" value={promised} onChange={(e) => setPromised(e.target.value)} /></label>
        <label>Внутренняя проверка, МСК (по желанию) <input type="datetime-local" value={check} onChange={(e) => setCheck(e.target.value)} /></label>
        <button disabled={busy || !channel.trim() || !evidence.trim()}>Сохранить договорённость</button>
        {plan && <button type="button" disabled={busy} onClick={() => void submit(true)}>Завершить ожидание</button>}
        {error && <p role="alert">{error}</p>}
      </form>
    </details>
  );
}
