import { useCallback, useEffect, useRef, useState, type FormEvent, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { requestId } from '../api/requestId';
import { formatMoment, monthsWord } from '../domain/money';
import './collection.css';

const states = {
  collecting: 'Сбор документов', requirementsReview: 'Уточняем требования',
  awaitingConfirmation: 'Проверьте условия', queued: 'На проверке агента',
  returned: 'Агент задал вопрос', accepted: 'Комплект подтверждён агентом',
} as const;
export interface Dossier {
  id: string; companyInn: string; version: number; status: keyof typeof states; ruleVersion: string;
  requestedAmount: number | null; price: number | null; contributionAmount: number | null;
  difference: number | null; termMonths: number | null;
  promiseContractOn?: string | null;
  shared?: boolean;
  modelRoute?: string | null;
  openItems: string[]; changes: string[];
  inbox: { id: string; text: string; at: string }[];
  evidence: { field: string; value: string; sourceId: string; page: number | null; quote: string; start?: number | null;
    bank?: { column: number; section: string; record: number; field: string } | null;
    region?: { x: number; y: number; width: number; height: number; rasterWidth: number; rasterHeight: number } | null }[];
  documents: { sourceId: string; name: string; role: string; status: string; nextStep?: string | null;
    pages?: { page: number; method: string; issue: string | null }[] }[];
  registry?: { inn: string; name: string; ogrn: string; okved: string; source: string; at: string } | null;
  messages?: { id: string; text: string; at: string }[];
}
const money = new Intl.NumberFormat('ru-RU', { style: 'currency', currency: 'RUB', maximumFractionDigits: 2 });
const rubles = (value: number | null) => value == null ? 'Пока неизвестно' : money.format(value);
const labels: Record<string, string> = {
  buyer_kpp: 'КПП покупателя', seller_inn: 'ИНН поставщика', buyer_inn: 'ИНН покупателя', buyer_name: 'Покупатель', asset: 'Предмет сделки',
  quantity: 'Количество', vat_terms: 'Условия НДС',
  currency: 'Валюта', invoice_total_minor: 'Сумма счёта', contract_price_minor: 'Цена договора',
  requestedAmount: 'Сумма кредита', termMonths: 'Срок', contributionAmount: 'Собственные средства',
};
const documentStates: Record<string, string> = {
  complete: 'Проверен', partial: 'Нужна проверка', rejected: 'Требуется замена',
};

export function DossierList({ rows, base, empty }: { rows: Dossier[]; base: string; empty: string }) {
  if (!rows.length) return <p>{empty}</p>;
  return <ul className="agent-list">{rows.map(row => <li key={row.id}>
    <Link to={base + '/' + row.id}>ИНН {row.companyInn} · досье {row.id.slice(0, 8)}</Link>
    <span>{states[row.status]} · редакция {row.version}</span>
  </li>)}</ul>;
}

export function DossierDetails({ row, download }: { row: Dossier; download(id: string): Promise<Blob> }) {
  const [error, setError] = useState('');
  const [lineView, setLineView] = useState<{ id: string; version: number; line: number; before: string; quote: string; after: string } | null>(null);
  const activeView = useRef(0);
  async function openLine(fact: Dossier['evidence'][number]) {
    if (!fact.page || fact.start == null) return;
    const view = activeView.current;
    setLineView(null);
    setError('');
    try {
      const blob = await download(fact.sourceId);
      const bytes = await blob.arrayBuffer();
      if (activeView.current !== view) return;
      let text: string;
      try { text = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes); }
      catch { text = new TextDecoder('windows-1251').decode(bytes); }
      const line = text.split(/\r\n|\n|\r/)[fact.page - 1];
      if (line == null || !line.startsWith(fact.quote, fact.start)) throw new Error('Цитата не совпала со строкой оригинала.');
      setLineView({ id: row.id, version: row.version, line: fact.page, before: line.slice(0, fact.start),
        quote: fact.quote, after: line.slice(fact.start + fact.quote.length) });
    } catch (err) { if (activeView.current === view) setError((err as Error).message); }
  }
  useEffect(() => () => { activeView.current++; }, [row.id, row.version]);
  async function openPage(id: string, page: number) {
    const view = activeView.current;
    const tab = window.open('about:blank', '_blank');
    if (!tab) { setError('Разрешите открыть вкладку с оригиналом.'); return; }
    tab.opener = null;
    setError('');
    try {
      const blob = await download(id);
      const bytes = new Uint8Array(await blob.slice(0, 8).arrayBuffer());
      const type = String.fromCharCode(...bytes.slice(0, 5)) === '%PDF-' ? 'application/pdf'
        : bytes[0] === 255 && bytes[1] === 216 && bytes[2] === 255 ? 'image/jpeg'
        : [137, 80, 78, 71, 13, 10, 26, 10].every((n, i) => bytes[i] === n) ? 'image/png' : null;
      if (!type) throw new Error('Скачайте этот файл через список документов.');
      if (activeView.current !== view) { tab.close(); return; }
      if (tab.closed) return;
      const url = URL.createObjectURL(blob.slice(0, blob.size, type));
      tab.location.replace(type === 'application/pdf' ? url + '#page=' + page : url);
      window.setTimeout(() => URL.revokeObjectURL(url), 60000);
    } catch (err) { tab.close(); if (activeView.current === view) setError((err as Error).message); }
  }
  async function original(id: string, name: string) {
    const view = activeView.current;
    setError('');
    try {
      const blob = await download(id);
      if (activeView.current !== view) return;
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = name;
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (err) { if (activeView.current === view) setError((err as Error).message); }
  }
  return <>
    <section className="card">
      <h2>{states[row.status]}</h2>
      <p>ИНН {row.companyInn} · редакция {row.version} · {row.ruleVersion}</p>
      {row.modelRoute && <p>Разбор срока: {({ Rules: 'правила', LocalQwen: 'локальная Qwen', RouterAi: 'RouterAI' } as Record<string, string>)[row.modelRoute] ?? row.modelRoute}</p>}
      {row.promiseContractOn && !row.documents.some(d => ['contract', 'bundle'].includes(d.role) && d.status === 'complete') &&
        <p>Клиент обещал договор к {row.promiseContractOn}.</p>}
      {row.registry && <details><summary>{row.registry.name}</summary>
        <p>ОГРН {row.registry.ogrn} · ОКВЭД {row.registry.okved}</p>
        <p>{row.registry.source} · {formatMoment(row.registry.at)}</p>
      </details>}
      <dl className="collection-terms">
        <div><dt>Сумма кредита</dt><dd>{rubles(row.requestedAmount)}</dd></div>
        <div><dt>Цена покупки</dt><dd>{rubles(row.price)}</dd></div>
        <div><dt>Разница</dt><dd>{rubles(row.difference)}</dd></div>
        <div><dt>Собственные средства со слов клиента</dt><dd>{rubles(row.contributionAmount)}</dd></div>
        <div><dt>Срок</dt><dd>{row.termMonths == null ? 'Пока неизвестно' : row.termMonths + ' ' + monthsWord(row.termMonths)}</dd></div>
      </dl>
      {row.openItems.length > 0 && <><h3>Что осталось уточнить</h3><ul>{row.openItems.map(item => <li key={item}>{item}</li>)}</ul></>}
      {row.changes.length > 0 && <><h3>Изменения редакции</h3><ul>{row.changes.map(item => <li key={item}>{item}</li>)}</ul></>}
    </section>
    {row.messages && row.messages.length > 0 && <details className="card"><summary>Сообщения клиента</summary>
      {row.messages.map(message => <p key={message.id}><time dateTime={message.at}>{formatMoment(message.at)}</time> · {message.text}</p>)}
    </details>}
    {row.inbox.length > 0 && <section className="card"><h2>Вопросы помощника</h2>
      <ol>{row.inbox.map(msg => <li key={msg.id}><time dateTime={msg.at}>{formatMoment(msg.at)}</time> · {msg.text}</li>)}</ol>
    </section>}
    {(row.documents.length > 0 || row.evidence.length > 0) && <section className="card">
      <h2>Документы и основания</h2>
      {row.documents.map(doc => <p key={doc.sourceId}>
        <button type="button" className="link-btn" onClick={() => void original(doc.sourceId, doc.name)}>{doc.name}</button>
        {' · '}{documentStates[doc.status] ?? doc.status}
        {doc.nextStep && <>. {doc.nextStep}</>}
      </p>)}
      {row.evidence.map((fact, i) => {
        const doc = row.documents.find(d => d.sourceId === fact.sourceId);
        return <details key={fact.sourceId + ':' + i}>
        <summary>{labels[fact.field] ?? fact.field} · {fact.field.endsWith('_minor') ? money.format(Number(fact.value) / 100) : fact.value}</summary>
        <p>{doc?.name ?? 'Сообщение клиента'}{fact.page ? (doc?.role === 'statement' ? ' · строка ' : ' · стр. ') + fact.page : ''}</p>
        <blockquote>{fact.quote}</blockquote>
        {fact.start != null && <p>Смещение цитаты в тексте страницы или строки — {fact.start}.</p>}
        {fact.region && <p>Область на скане от левого верхнего угла — {fact.region.x}, {fact.region.y}.
          Размер — {fact.region.width} × {fact.region.height} пикселей из {fact.region.rasterWidth} × {fact.region.rasterHeight}.</p>}
        {doc?.role === 'statement' && fact.page && fact.start != null && <button type="button" className="link-btn"
          onClick={() => void openLine(fact)}>Открыть строку {fact.page} оригинала</button>}
        {fact.bank && <p>{fact.bank.section} · {fact.bank.field}{fact.bank.column > 0 && ' · столбец ' + fact.bank.column}
          {fact.bank.record > 0 && ' · запись ' + fact.bank.record}</p>}
        {doc && fact.page && doc.role !== 'statement' && <button type="button" className="link-btn"
          onClick={() => void openPage(doc.sourceId, fact.page!)}>Открыть оригинал · стр. {fact.page}</button>}
      </details>; })}
      {lineView?.id === row.id && lineView.version === row.version && <div>
        <p>Строка {lineView.line} оригинала</p>
        <pre>{lineView.before}<mark>{lineView.quote}</mark>{lineView.after}</pre>
        <button type="button" className="link-btn" onClick={() => setLineView(null)}>Закрыть строку</button>
      </div>}
      {error && <p role="alert">{error}</p>}
    </section>}
  </>;
}

/** Keep the key when a response is lost. A field change starts a new command. */
export function CommandForm({ children, label, submit, refresh }: {
  children?: ReactNode; label: string; submit(data: FormData, key: string): Promise<void>; refresh(): void;
}) {
  const key = useRef<string | null>(null);
  const active = useRef(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  async function send(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (active.current) return;
    const form = event.currentTarget;
    active.current = true;
    setBusy(true);
    setError('');
    try {
      await submit(new FormData(form), key.current ??= requestId());
      key.current = null;
      form.reset();
      refresh();
    } catch (err) {
      setError((err as Error).message);
      if ([401, 403, 404, 409].includes((err as { status?: number }).status ?? 0)) refresh();
    } finally { active.current = false; setBusy(false); }
  }
  return <form onSubmit={send} onChange={() => { key.current = null; }} className="collection-form">
    <fieldset disabled={busy}>{children}<button className="primary" type="submit">{label}</button></fieldset>
    {error && <p role="alert">{error}</p>}
  </form>;
}

/** Refresh the current view on focus. Drop protected data after access expires. */
export function useDossierRead<T>(path: string, read: (path: string) => Promise<T>) {
  const [state, setState] = useState<{ path: string; data?: T; error?: string }>();
  const [version, setVersion] = useState(0);
  const refresh = useCallback(() => setVersion(v => v + 1), []);
  useEffect(() => {
    let current = true;
    read(path).then(data => { if (current) setState({ path, data }); })
      .catch(err => { if (current) setState({ path, error: (err as Error).message }); });
    const timer = window.setTimeout(refresh, 30000);
    window.addEventListener('focus', refresh);
    return () => { current = false; window.clearTimeout(timer); window.removeEventListener('focus', refresh); };
  }, [path, read, refresh, version]);
  return { ...(state?.path === path ? state : undefined), refresh };
}
