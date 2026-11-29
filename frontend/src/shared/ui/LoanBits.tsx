import { Status } from '@alfalab/core-components/status';
import { useCallback, useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { loansApi, type LoanDetailsDto, type LoanDto, type LoanOperationDto, type LoanStatus, type PaymentState, type SignalDto } from '../api/loans';
import { LOAN_STATUS, OPERATION_LABEL, PAYMENT_STATE, SIGNAL_LABEL, foldPenalties, formatDay, formatMoney, saveBlob } from '../domain/loans';
import { InlineLoader } from './Loading';

export function LoanBadge({ status }: { status: LoanStatus }) {
  return (
    <Status color={LOAN_STATUS[status].tone} view="soft">
      {LOAN_STATUS[status].label}
    </Status>
  );
}

function PaymentBadge({ state }: { state: PaymentState }) {
  return (
    <Status color={PAYMENT_STATE[state].tone} view="soft">
      {PAYMENT_STATE[state].label}
    </Status>
  );
}

/**
 * Данные, которые могут измениться без нас (платёж в кабинете, дни у обработчика): перечитываем раз в 4 секунды.
 * Ответ на прежний ключ (другая компания, другой кредит) не показываем.
 */
export function usePolled<T>(key: string, load: () => Promise<T>, everyMs = 4000) {
  const [state, setState] = useState<{ key: string; data?: T; error?: string } | null>(null);
  const loader = useRef(load);
  loader.current = load;
  const current = useRef(key);
  const sequence = useRef(0);
  current.current = key;
  const reload = useCallback(async () => {
    const asked = current.current;
    const order = ++sequence.current;
    try {
      const data = await loader.current();
      if (current.current === asked && order === sequence.current) setState({ key: asked, data });
    } catch (e) {
      // Уже показанные данные не прячем из-за одного сбоя связи
      if (current.current === asked && order === sequence.current) setState((old) => ({ key: asked, data: old?.key === asked ? old.data : undefined, error: (e as Error).message }));
    }
  }, []);
  useEffect(() => {
    let timer: number;
    let alive = true;
    const tick = async () => {
      await reload();
      if (alive) timer = window.setTimeout(tick, everyMs);
    };
    void tick();
    return () => {
      alive = false;
      window.clearTimeout(timer);
    };
  }, [key, everyMs, reload]);
  const set = useCallback((data: T) => {
    if (current.current !== key) return;
    ++sequence.current;
    setState({ key, data });
  }, [key]);
  return { data: state?.key === key ? state.data : undefined, error: state?.key === key ? state.error : undefined, reload, set };
}

const percent = new Intl.NumberFormat('ru-RU', { style: 'percent', maximumFractionDigits: 1 });

export function LoanProgress({ loan, byPrincipal = false }: { loan: LoanDto; byPrincipal?: boolean }) {
  const schedule = `Погашено платежей по графику: ${loan.paymentsPaid} из ${loan.paymentsTotal}`;
  const showPrincipal = byPrincipal && loan.principalDisbursed > 0;
  if (!showPrincipal && !loan.paymentsTotal) return null;
  const share = showPrincipal
    ? Math.max(0, Math.min(1, 1 - loan.principalOutstanding / loan.principalDisbursed))
    : loan.paymentsPaid / loan.paymentsTotal;
  const label = showPrincipal ? 'Погашено основного долга' : schedule;
  const value = share > 0 && share < 0.001 ? 'менее 0,1 %'
    : share < 1 && share > 0.999 ? 'более 99,9 %' : percent.format(share);
  return (
    <div className="loan-progress">
      <div className="loan-bar" role="progressbar" aria-label={label} aria-valuenow={share * 100} aria-valuetext={value}>
        <span style={{ width: `${share * 100}%`, minWidth: share > 0 ? 1 : 0 }} />
      </div>
      {showPrincipal && <div className="small">{label}: <b>{value}</b></div>}
      {loan.paymentsTotal > 0 && <span className="small muted">{schedule}</span>}
    </div>
  );
}

/** График и журнал операций — одни и те же у клиента и банка */
export function LoanTables({ details, download, onReverse }: { details: LoanDetailsDto; download: (kind: 'schedule' | 'operations') => Promise<Blob>; onReverse?: (operation: LoanOperationDto) => void }) {
  const { loan, schedule, operations } = details;
  const [failed, setFailed] = useState<string | null>(null);
  const save = (kind: 'schedule' | 'operations') =>
    download(kind)
      .then((blob) => saveBlob(blob, `${loan.number}-${kind}.csv`))
      .then(() => setFailed(null))
      .catch((e: Error) => setFailed(e.message));
  // У овердрафта проценты начисляются каждый день: показываем свёрнуто, как пени
  const [all, setAll] = useState(false);
  // Сначала показываем то, что сейчас важно: от последнего оплаченного и дальше
  const firstOpen = schedule.findIndex((p) => p.state !== 'PAID');
  const start = Math.max(0, (firstOpen < 0 ? schedule.length : firstOpen) - 2);
  const shown = all ? schedule : schedule.slice(start, start + 8);
  const rows = foldPenalties(operations);
  return (
    <>
      <section className="card">
        <div className="row between">
          <h3>{loan.revolving ? 'Плата за лимит по месяцам' : 'График платежей'}</h3>
          <button type="button" className="link-btn" onClick={() => void save('schedule')}>
            Скачать CSV
          </button>
          {schedule.length > 8 && (
            <button type="button" className="link-btn" aria-expanded={all} onClick={() => setAll(!all)}>
              {all ? 'Свернуть' : `Показать все ${schedule.length}`}
            </button>
          )}
        </div>
        <div className="table-scroll" tabIndex={0} role="region" aria-label="График платежей">
          <table className="table">
            <thead>
              <tr>
                <th>№</th>
                <th>Дата</th>
                <th className="num">Платёж</th>
                {!loan.revolving && <th className="num">Основной долг</th>}
                {!loan.revolving && <th className="num">Проценты</th>}
                <th className="num">Внесено</th>
                <th>Состояние</th>
              </tr>
            </thead>
            <tbody>
              {shown.map((p) => (
                <tr key={p.no}>
                  <td>{p.no}</td>
                  <td>{formatDay(p.dueOn)}</td>
                  <td className="num">{formatMoney(p.total)}</td>
                  {!loan.revolving && <td className="num">{formatMoney(p.principal)}</td>}
                  {!loan.revolving && <td className="num">{formatMoney(p.interest)}</td>}
                  <td className="num">{p.paid ? formatMoney(p.paid) : '—'}</td>
                  <td>
                    <PaymentBadge state={p.state} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>
      <section className="card">
        <div className="row between">
          <h3>Операции</h3>
          <button type="button" className="link-btn" onClick={() => void save('operations')}>
            Скачать CSV
          </button>
        </div>
        {failed && (
          <p className="loan-bad" role="alert">
            {failed}
          </p>
        )}
        <div className="table-scroll" tabIndex={0} role="region" aria-label="Операции по кредиту">
          <table className="table">
            <thead>
              <tr>
                <th>Дата</th>
                <th>Операция</th>
                <th className="num">Сумма</th>
                <th>Куда зачтено</th>
                <th>Кто</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((o) => (
                <tr key={o.no}>
                  <td className="nowrap">{o.days > 1 ? `${formatDay(o.from)} – ${formatDay(o.businessDate)}` : formatDay(o.businessDate)}</td>
                  <td>
                    {o.days > 1 ? `${o.kind === 'PENALTY' ? 'Пени' : 'Проценты'} за ${o.days} дн.` : OPERATION_LABEL[o.kind]}
                    {o.note && <div className="small muted">{o.note}</div>}
                    {o.canReverse && onReverse && (
                      <button type="button" className="link-btn small" onClick={() => onReverse(o)}>
                        Сторнировать
                      </button>
                    )}
                  </td>
                  <td className="num">{formatMoney(o.amount)}</td>
                  <td className="small">{['PAYMENT', 'ADVANCE_APPLIED', 'ACCRUAL', 'EARLY_REPAYMENT', 'REVERSAL'].includes(o.kind) ? split(o) : '—'}</td>
                  <td className="small muted">{o.actor}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>
    </>
  );
}

function split(o: { kind: string; amount: number; principal: number; interest: number; fee: number; penalty: number }) {
  const advance = o.amount - o.principal - o.interest - o.fee - o.penalty;
  const parts: Array<[string, number]> = [
    ['долг', o.principal],
    ['проценты', o.interest],
    ['плата', o.fee],
    ['пени', o.penalty],
    ['аванс', o.kind === 'PAYMENT' ? Math.round(advance * 100) / 100 : 0],
  ];
  return parts
    .filter(([, v]) => v > 0)
    .map(([name, v]) => `${name} ${formatMoney(v)}`)
    .join(' · ');
}

/** Ранние сигналы: что будет и что сделать. Цвет дублируем словом */
export function SignalList({ signals }: { signals: SignalDto[] }) {
  if (signals.length === 0) return null;
  return (
    <ul className="loan-signals" aria-label="Сигналы по кредиту">
      {signals.map((s) => (
        <li key={s.code} className={s.level.toLowerCase()}>
          <b>
            {s.level === 'RED' ? 'Риск' : 'Внимание'}: {SIGNAL_LABEL[s.code] ?? s.code}
          </b>
          <span>{s.message}</span>
          <span className="muted">{s.advice}</span>
          <span className="small muted">с {formatDay(s.raisedOn)}</span>
        </li>
      ))}
    </ul>
  );
}

/** Выданная заявка продолжается кредитом: ближайший платёж и вход в карточку */
export function LoanOfApplication({ applicationId, inn }: { applicationId: string; inn: string }) {
  const { data, error } = usePolled(`${inn}/${applicationId}`, () => loansApi.list(inn));
  const loan = data?.find((l) => l.applicationId === applicationId);
  if (error && !data) return <p className="small muted">График сейчас не загрузился: {error}</p>;
  if (!data) return <InlineLoader title="Загружаем график…" cat={false} />;
  if (!loan) return <p className="muted">Кредит по этой заявке ещё не создан.</p>;
  return (
    <>
      <div className="row">
        <b>Кредит {loan.number}</b>
        <LoanBadge status={loan.status} />
      </div>
      {loan.revolving && loan.status !== 'CLOSED' && (
        <p>На занятые {formatMoney(loan.principalOutstanding)} проценты за день составляют {formatMoney(loan.overdraftInterestPerDay)}.</p>
      )}
      <p className="muted" style={{ margin: '8px 0' }}>
        {loan.nextStep.title}
        {loan.nextStep.amount ? ` — ${formatMoney(loan.nextStep.amount)}` : ''}
      </p>
      <Link className="link" to={`/app/loans/${loan.id}`}>
        График и платежи
      </Link>
    </>
  );
}
