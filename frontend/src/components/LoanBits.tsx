import { Status } from '@alfalab/core-components/status';
import { useCallback, useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { loansApi, type LoanDetailsDto, type LoanDto, type LoanStatus, type PaymentState } from '../api/loans';
import { LOAN_STATUS, OPERATION_LABEL, PAYMENT_STATE, foldPenalties, formatDay, formatMoney } from '../domain/loans';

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
  current.current = key;
  const reload = useCallback(async () => {
    const asked = current.current;
    try {
      const data = await loader.current();
      if (current.current === asked) setState({ key: asked, data });
    } catch (e) {
      // Уже показанные данные не прячем из-за одного сбоя связи
      if (current.current === asked) setState((old) => ({ key: asked, data: old?.key === asked ? old.data : undefined, error: (e as Error).message }));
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
  const set = useCallback((data: T) => setState({ key: current.current, data }), []);
  return { data: state?.key === key ? state.data : undefined, error: state?.key === key ? state.error : undefined, reload, set };
}

export function LoanProgress({ loan }: { loan: LoanDto }) {
  const share = loan.paymentsTotal ? loan.paymentsPaid / loan.paymentsTotal : 0;
  return (
    <div className="loan-progress">
      <div className="loan-bar" role="img" aria-label={`Внесено платежей: ${loan.paymentsPaid} из ${loan.paymentsTotal}`}>
        <span style={{ width: `${share * 100}%` }} />
      </div>
      <span className="small muted">
        Внесено платежей: {loan.paymentsPaid} из {loan.paymentsTotal}
      </span>
    </div>
  );
}

/** График и журнал операций — одни и те же у клиента и банка */
export function LoanTables({ details }: { details: LoanDetailsDto }) {
  const { loan, schedule, operations } = details;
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
        <h3>Операции</h3>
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
                  <td>{o.days > 1 ? `Пени за ${o.days} дн.` : OPERATION_LABEL[o.kind]}</td>
                  <td className="num">{formatMoney(o.amount)}</td>
                  <td className="small">{o.kind === 'PAYMENT' || o.kind === 'ADVANCE_APPLIED' || o.kind === 'ACCRUAL' ? split(o) : '—'}</td>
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

/** Выданная заявка продолжается кредитом: ближайший платёж и вход в карточку */
export function LoanOfApplication({ applicationId, inn }: { applicationId: string; inn: string }) {
  const { data, error } = usePolled(`${inn}/${applicationId}`, () => loansApi.list(inn));
  const loan = data?.find((l) => l.applicationId === applicationId);
  if (error && !data) return <p className="small muted">График сейчас не загрузился: {error}</p>;
  if (!data) return <p className="muted">Загружаем график…</p>;
  if (!loan) return <p className="muted">Кредит по этой заявке ещё не создан.</p>;
  return (
    <>
      <div className="row">
        <b>Кредит {loan.number}</b>
        <LoanBadge status={loan.status} />
      </div>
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
