import { requestId } from '../api/requestId';
import { LimitedInput } from './LimitHint';
import { Button } from '@alfalab/core-components/button';
import { Status } from '@alfalab/core-components/status';
import { useEffect, useRef, useState } from 'react';
import { ApiError } from '../api/client';
import { loansApi, type EarlyMode, type EarlyQuote, type LoanDetailsDto, type RestructuringPreview, type TrancheCheck, type TrancheDto } from '../api/loans';
import { TRANCHE_STATUS, actionOf, formatDay, formatMoney, parseMoney } from '../domain/loans';
import { GatedButton } from '../access/Gated';
import { InlineLoader } from './Loading';
import { checkDocument, documentAccept, documentHint } from './DocumentUpload';

interface Props {
  inn: string;
  details: LoanDetailsDto;
  onDone: (d: LoanDetailsDto) => void;
}

/** Общая отправка: занятость, ошибка сервера рядом с кнопкой, ключ повтора живёт до ответа */
export function useLoanSubmit(onDone: (d: LoanDetailsDto) => void) {
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<{ ok: boolean; text: string } | null>(null);
  const key = useRef<{ intent: string; value: string }>();
  const pending = useRef(false);
  const send = async (call: (key: string) => Promise<LoanDetailsDto>, done: string, intent = done) => {
    if (pending.current) return false;
    pending.current = true;
    if (key.current?.intent !== intent) key.current = { intent, value: requestId() };
    setBusy(true);
    setNote(null);
    try {
      onDone(await call(key.current.value));
      key.current = undefined;
      setNote({ ok: true, text: done });
      return true;
    } catch (e) {
      setNote({ ok: false, text: (e as Error).message });
      return false;
    } finally {
      pending.current = false;
      setBusy(false);
    }
  };
  const view = note && (
    <p className={note.ok ? 'loan-ok' : 'loan-bad'} role={note.ok ? 'status' : 'alert'}>
      {note.text}
    </p>
  );
  return { busy, send, view };
}

/** Занять из лимита овердрафта */
export function DrawForm({ inn, details, onDone }: Props) {
  const action = actionOf(details.availableActions, 'DRAW');
  const [text, setText] = useState('');
  const { busy, send, view } = useLoanSubmit(onDone);
  if (!action) return null;
  const { loan } = details;
  const amount = parseMoney(text);
  const problem = action.reason ?? (amount === null || amount <= 0 ? 'Введите сумму' : amount > loan.availableLimit ? `В лимите осталось ${formatMoney(loan.availableLimit)}` : null);
  return (
    <section className="card loan-pay">
      <h3>Занять из лимита</h3>
      <div className="row loan-pay-row">
        <label className="loan-field">
          <span className="label">Сумма, ₽</span>
          <LimitedInput inputMode="decimal" value={text} disabled={busy} max={loan.availableLimit} format={formatMoney} onValue={(v) => setText(v.replace('.', ','))} />
        </label>
        <GatedButton view="accent" size={48} reason={problem} loading={busy} onClick={() => void send((key) => loansApi.draw(inn, loan.id, amount!, key), 'Деньги на счёте', JSON.stringify([inn, loan.id, 'draw', amount])).then(ok => { if (ok) setText(''); })}>
          Занять
        </GatedButton>
      </div>
      <p className="small muted">Проценты — за дни и только на занятое. Дольше 60 дней подряд в минусе — просрочка.</p>
      {view}
    </section>
  );
}

/** Досрочное погашение: сначала расчёт с экономией, потом подтверждение ровно этой суммы */
export function EarlyRepayment({ inn, details, onDone }: Props) {
  const action = actionOf(details.availableActions, 'EARLY_REPAY');
  const { loan } = details;
  const [open, setOpen] = useState(false);
  const [full, setFull] = useState(true);
  const [mode, setMode] = useState<EarlyMode>('SHORTER_TERM');
  const [text, setText] = useState('');
  const [quote, setQuote] = useState<EarlyQuote | null>(null);
  const [error, setError] = useState<string | null>(null);
  const { busy, send, view } = useLoanSubmit(onDone);
  const amount = full ? null : parseMoney(text);
  const ready = open && !!action?.allowed && (full || amount !== null);
  const [quoteAttempt, setQuoteAttempt] = useState(0);
  const stamp = `${loan.businessDate}|${loan.principalOutstanding}|${loan.advanceBalance}|${loan.penaltyDue}|${details.operations.length}`;
  useEffect(() => {
    setQuote(null);
    setError(null);
    if (!ready) return;
    let alive = true;
    const timer = window.setTimeout(() => {
      loansApi
        .quoteEarly(inn, loan.id, amount, mode)
        .then((q) => alive && setQuote(q))
        .catch((e: Error) => alive && setError(e.message));
    }, 250);
    return () => {
      alive = false;
      window.clearTimeout(timer);
    };
  }, [inn, loan.id, ready, amount, mode, stamp, quoteAttempt]);
  if (!action) return null;
  return (
    <section className="card loan-pay">
      <div className="row between">
        <h3>Погасить досрочно</h3>
        {!open && (
          <GatedButton view="secondary" size={48} reason={action.reason} onClick={() => setOpen(true)}>
            Рассчитать
          </GatedButton>
        )}
      </div>
      {open && (
        <>
          <fieldset className="loan-behaviour">
            <legend className="label">Сколько</legend>
            <label className={full ? 'on' : ''}>
              <input type="radio" name="early-full" checked={full} onChange={() => setFull(true)} /> Полностью
            </label>
            <label className={full ? '' : 'on'}>
              <input type="radio" name="early-full" checked={!full} onChange={() => setFull(false)} /> Часть
            </label>
          </fieldset>
          {!full && (
            <>
              <label className="loan-field">
                <span className="label">Сумма, ₽</span>
                <LimitedInput inputMode="decimal" value={text} disabled={busy} max={loan.principalOutstanding} format={formatMoney} onValue={(v) => setText(v.replace('.', ','))} />
              </label>
              <fieldset className="loan-behaviour">
                <legend className="label">Что уменьшить</legend>
                <label className={mode === 'SHORTER_TERM' ? 'on' : ''}>
                  <input type="radio" name="early-mode" checked={mode === 'SHORTER_TERM'} onChange={() => setMode('SHORTER_TERM')} /> Срок
                </label>
                <label className={mode === 'SMALLER_PAYMENT' ? 'on' : ''}>
                  <input type="radio" name="early-mode" checked={mode === 'SMALLER_PAYMENT'} onChange={() => setMode('SMALLER_PAYMENT')} /> Платёж
                </label>
              </fieldset>
            </>
          )}
          {error && (
            <p className="loan-bad" role="alert">
              {error}
            </p>
          )}
          {quote && (
            <dl className="loan-list" aria-live="polite">
              <Row name={`Спишем на ${formatDay(quote.businessDate)}`} value={formatMoney(quote.total)} />
              <Row name="Основной долг" value={formatMoney(quote.principal)} />
              {quote.fee > 0 && <Row name="Плата" value={formatMoney(quote.fee)} />}
              <Row name="Из них проценты за дни" value={formatMoney(quote.interest)} />
              {quote.fromAdvance > 0 && <Row name="Из внесённого вперёд" value={formatMoney(quote.fromAdvance)} />}
              <Row name="Сэкономите" value={formatMoney(quote.saving)} />
              {!quote.full && <Row name="Платёж" value={`${formatMoney(quote.oldPayment)} → ${formatMoney(quote.newPayment)}`} />}
              <Row name="Последний платёж" value={quote.full ? 'сегодня, кредит закроется' : `${formatDay(quote.oldLastPayment)} → ${formatDay(quote.newLastPayment)}`} />
            </dl>
          )}
          <p className="small muted">Комиссии за досрочное погашение нет.</p>
          <GatedButton
            view="accent"
            size={48}
            loading={busy}
            reason={quote ? null : (error ?? 'Сначала посчитаем сумму')}
            onClick={() => quote && void send(async key => {
              try { return await loansApi.repayEarly(inn, loan.id, amount, mode, quote.total, key, quote.businessDate); }
              catch (e) {
                if (e instanceof ApiError && e.status === 409) { setQuote(null); setQuoteAttempt(n => n + 1); }
                throw e;
              }
            }, 'Погашение принято', JSON.stringify([inn, loan.id, amount, mode, quote.total, quote.businessDate]))}
          >
            {quote ? (quote.full && quote.total === 0 ? 'Закрыть кредит из внесённого вперёд' : `Погасить ${formatMoney(quote.total)}`) : 'Погасить'}
          </GatedButton>
        </>
      )}
      {view}
    </section>
  );
}

const REQUEST_STATUS: Record<string, string> = { REQUESTED: 'на рассмотрении', AWAITING_SECOND: 'ждёт второй подписи', APPROVED: 'одобрен', DECLINED: 'отказ', CANCELLED: 'отозван' };

/** Новый график: отсрочка основного долга и продление; у овердрафта — продление лимита */
export function RestructuringPanel({ inn, details, onDone, offerId }: Props & { offerId?: string }) {
  const action = actionOf(details.availableActions, 'RESTRUCTURE');
  const { loan, restructurings, maxExtendMonths } = details;
  const [open, setOpen] = useState(!!offerId);
  const [grace, setGrace] = useState(loan.revolving ? 0 : 3);
  const [extend, setExtend] = useState(loan.revolving ? 12 : 0);
  const [reason, setReason] = useState('');
  const [preview, setPreview] = useState<RestructuringPreview | null>(null);
  const [error, setError] = useState<string | null>(null);
  const { busy, send, view } = useLoanSubmit(onDone);
  const can = open && !!action?.allowed;
  useEffect(() => {
    setPreview(null);
    setError(null);
    if (!can) return;
    let alive = true;
    loansApi
      .previewRestructuring(inn, loan.id, grace, extend)
      .then((p) => alive && setPreview(p))
      .catch((e: Error) => alive && setError(e.message));
    return () => {
      alive = false;
    };
  }, [inn, loan.id, grace, extend, can, loan.businessDate]);
  if (!action) return null;
  return (
    <section id="renew-limit" className="card loan-pay">
      <div className="row between">
        <h3>{loan.revolving ? 'Продлить лимит' : 'Изменить график'}</h3>
        {!open && (
          <GatedButton view="secondary" size={48} reason={action.reason} onClick={() => setOpen(true)}>
            Посмотреть варианты
          </GatedButton>
        )}
      </div>
      {open && action.allowed && (
        <>
          {!loan.revolving && (
            <div className="row">
              <label className="loan-field">
                <span className="label">Отсрочка основного долга, мес.</span>
                <select value={grace} onChange={(e) => setGrace(Number(e.target.value))}>
                  {[0, 1, 2, 3, 4, 5, 6].map((m) => (
                    <option key={m}>{m}</option>
                  ))}
                </select>
              </label>
              <label className="loan-field">
                <span className="label">Продлить, мес. (до {maxExtendMonths})</span>
                <LimitedInput type="number" min={0} max={maxExtendMonths} format={(n) => `${n} мес.`} value={extend} onValue={(v) => setExtend(Math.max(0, Number(v)))} />
              </label>
            </div>
          )}
          {error && (
            <p className="loan-bad" role="alert">
              {error}
            </p>
          )}
          {preview && (
            <dl className="loan-list" aria-live="polite">
              {preview.gracePayment > 0 && <Row name="Платёж в отсрочку — только проценты" value={formatMoney(preview.gracePayment)} />}
              <Row name="Платёж" value={`${formatMoney(preview.oldPayment)} → ${formatMoney(preview.newPayment)}`} />
              <Row name="Последний платёж" value={`${formatDay(preview.oldLastPayment)} → ${formatDay(preview.newLastPayment)}`} />
            </dl>
          )}
          <label className="loan-field">
            <span className="label">Почему нужен новый график</span>
            <textarea rows={2} maxLength={300} value={reason} onChange={(e) => setReason(e.target.value)} />
          </label>
          <GatedButton
            view="accent"
            size={48}
            loading={busy}
            reason={error ?? (!reason.trim() ? 'Напишите причину — её увидит аналитик' : null)}
            onClick={() => void send(() => loansApi.requestRestructuring(inn, loan.id, grace, extend, reason, offerId), 'Запрос отправлен, решает аналитик').then(ok => { if (ok) setOpen(false); })}
          >
            Отправить запрос
          </GatedButton>
        </>
      )}
      {restructurings.length > 0 && (
        <ul className="loan-requests">
          {restructurings.map((r) => (
            <li key={r.id}>
              {loan.revolving ? `Продление на ${r.extendMonths} мес.` : `Отсрочка ${r.graceMonths} мес., продление ${r.extendMonths} мес.`} — <b>{REQUEST_STATUS[r.status]}</b>
              {r.comment && <span className="muted">: {r.comment}</span>}
              {(r.status === 'REQUESTED' || r.status === 'AWAITING_SECOND') && (
                <button type="button" className="link-btn" onClick={() => void send(() => loansApi.cancelRestructuring(inn, loan.id, r.id), 'Запрос отозван')}>
                  Отозвать
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
      {view}
    </section>
  );
}

export function TrancheBadge({ status }: { status: TrancheDto['status'] }) {
  return (
    <Status color={TRANCHE_STATUS[status].tone} view="soft">
      {TRANCHE_STATUS[status].label}
    </Status>
  );
}

export function CheckList({ checks }: { checks: TrancheCheck[] }) {
  return (
    <ul className="loan-checks">
      {checks.map((c) => (
        <li key={c.code} className={c.passed ? 'ok' : 'bad'}>
          <span aria-hidden="true">{c.passed ? '✓' : '✗'}</span> {c.passed ? '' : 'Нужно: '}
          {c.text}
        </li>
      ))}
    </ul>
  );
}

/** Транши клиента: план, что выполнено для следующего, документы, запрос */
export function TranchesPanel({ inn, details, onDone }: Props) {
  const { loan, tranches, drawdownEnd } = details;
  const next = tranches.find((t) => t.status === 'PLANNED' || t.status === 'NEED_INFO');
  const previous = next && [...tranches].reverse().find((t) => t.no < next.no && t.status === 'DISBURSED');
  const [verification, setVerification] = useState<{ key: string; checks?: TrancheCheck[]; error?: string } | null>(null);
  const { busy, send, view } = useLoanSubmit(onDone);
  const no = next?.no;
  const documents = tranches.reduce((sum, t) => sum + t.documents.length, 0);
  const key = JSON.stringify([inn, loan.id, no, documents, loan.businessDate, loan.dueNow]);
  const checks = verification?.key === key ? verification.checks : undefined;
  const error = verification?.key === key ? verification.error : undefined;
  useEffect(() => {
    if (!no) return;
    let alive = true;
    loansApi
      .trancheChecks(inn, loan.id, no)
      .then((c) => {
        if (!alive) return;
        setVerification({ key, checks: c });
      })
      .catch((e: Error) => alive && setVerification({ key, error: e.message }));
    return () => {
      alive = false;
    };
  }, [inn, loan.id, no, key]);
  if (tranches.length === 0) return null;
  const failed = checks?.find((c) => !c.passed);
  return (
    <section className="card loan-pay">
      <h3>Транши</h3>
      {details.planChange && !details.planChange.signedAt && <section>
        <h4>Банк предлагает изменить план</h4>
        <p>Действующий план приведён ниже. После подписи будут действовать следующие этапы.</p>
        <ol>{details.planChange.plan.map(t => <li key={t.no}>{formatMoney(t.amount)} · через {t.month} мес. после выдачи · {t.purpose} · {t.document}</li>)}</ol>
        <Button loading={busy} onClick={() => void send(() => loansApi.signPlan(inn, loan.id, details.planChange!.id), 'Новый план подписан')}>Подписать новый план</Button>
      </section>}
      <p className="small muted">
        Проценты — только с выданного, плата за невыбранное — 0,5% годовых. Выбрать деньги можно до {drawdownEnd && formatDay(drawdownEnd)}.
      </p>
      <div className="table-scroll" tabIndex={0} role="region" aria-label="Транши">
        <table className="table">
          <thead>
            <tr>
              <th>№</th>
              <th className="num">Сумма</th>
              <th>План</th>
              <th>Цель</th>
              <th>Состояние</th>
            </tr>
          </thead>
          <tbody>
            {tranches.map((t) => (
              <tr key={t.no}>
                <td>{t.no}</td>
                <td className="num">{formatMoney(t.amount)}</td>
                <td>{formatDay(t.disbursedOn ?? t.plannedOn)}</td>
                <td>
                  {t.purpose}
                  {t.comment && <div className="small muted">{t.comment}</div>}
                  {t.documents.map((d) => (
                    <div key={d.id} className="small muted">
                      {d.kind === 'BASIS' ? 'Основание' : 'Траты подтверждены'}: {d.fileName}
                    </div>
                  ))}
                </td>
                <td>
                  <TrancheBadge status={t.status} />
                  {(t.status === 'PLANNED' || t.status === 'NEED_INFO') && (
                    <button type="button" className="link-btn small" disabled={busy} onClick={() => void send(() => loansApi.cancelTranche(inn, loan.id, t.no), `Отказались от транша ${t.no}`)}>
                      Отказаться
                    </button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {next && (
        <>
          <h4>Транш {next.no}: {formatMoney(next.amount)}</h4>
          {checks ? <CheckList checks={checks} /> : error ? <p className="muted">{error}</p> : <InlineLoader title="Проверяем условия…" />}
          <div className="row">
            {previous && <FileButton label={`Траты транша ${previous.no}`} onFile={(f) => void send(() => checked(f, () => loansApi.uploadTrancheDocument(inn, loan.id, previous.no, 'USAGE_PROOF', f)), 'Документ загружен')} />}
            <FileButton label={`Основание: ${next.document || 'договор или счёт'}`} onFile={(f) => void send(() => checked(f, () => loansApi.uploadTrancheDocument(inn, loan.id, next.no, 'BASIS', f)), 'Документ загружен')} />
            <GatedButton view="accent" size={48} loading={busy} reason={failed ? failed.text : checks ? null : (error ?? 'Проверяем условия…')} onClick={() => void send(() => loansApi.requestTranche(inn, loan.id, next.no), 'Запрос у аналитика')}>
              Запросить транш {String(next.no)}
            </GatedButton>
          </div>
          <p className="small muted">Документы — {documentHint('scan')}</p>
        </>
      )}
      {view}
    </section>
  );
}

/** Документ к траншу проверяем до отправки: формат, размер и что содержимое совпадает с расширением */
async function checked<T>(file: File, upload: () => Promise<T>): Promise<T> {
  const problem = await checkDocument(file, 'scan');
  if (problem) throw new Error(problem);
  return upload();
}

function FileButton({ label, onFile }: { label: string; onFile: (file: File) => void }) {
  const input = useRef<HTMLInputElement>(null);
  return (
    <>
      <input
        ref={input}
        type="file"
        hidden
        accept={documentAccept('scan')}
        aria-label={label}
        onChange={(e) => {
          const file = e.target.files?.[0];
          if (file) onFile(file);
          e.target.value = '';
        }}
      />
      <Button view="secondary" size={48} onClick={() => input.current?.click()}>
        {label}
      </Button>
    </>
  );
}

function Row({ name, value }: { name: string; value: string }) {
  return (
    <div>
      <dt>{name}</dt>
      <dd>{value}</dd>
    </div>
  );
}
