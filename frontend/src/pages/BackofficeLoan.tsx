import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { loansApi, type Behaviour, type LoanDto } from '../api/loans';
import { LoanBadge, LoanProgress, LoanTables, usePolled } from '../components/LoanBits';
import { BEHAVIOUR_LABEL, companyName, formatDay, formatMoney } from '../domain/loans';
import { formatPercent, formatRub, monthsWord } from '../domain/money';

export function BackofficeLoan() {
  const { id = '' } = useParams();
  const { data, error, reload } = usePolled(id, () => loansApi.bankLoan(id));
  if (!data)
    return (
      <main className="page">
        <div className="card" role={error ? 'alert' : undefined}>
          <p style={{ marginTop: 0 }}>{error ?? 'Загружаем кредит…'}</p>
          <Link className="link" to="/backoffice/loans">
            Портфель
          </Link>
        </div>
      </main>
    );
  const { loan, availableActions } = data.details;
  return (
    <main className="page">
      <Link className="link small" to="/backoffice/loans">
        ← Портфель
      </Link>
      <div className="page-head" style={{ marginTop: 8 }}>
        <div className="row">
          <Typography.Title tag="h1" view="medium">
            {loan.number} · {companyName(data.companyInn)}
          </Typography.Title>
          <LoanBadge status={loan.status} />
        </div>
        <p>
          {loan.productName}, {formatRub(loan.approvedAmount)} на {loan.termMonths} {monthsWord(loan.termMonths)} под {formatPercent(loan.rate)}, с {formatDay(loan.openedOn)}.{' '}
          <Link className="link" to={`/backoffice/${loan.applicationId}`}>
            Заявка
          </Link>
        </p>
      </div>
      <div className="grid-2 loan-top">
        <section className={`card ${loan.daysPastDue > 0 ? 'loan-late' : ''}`}>
          <h3>{loan.nextStep.title}</h3>
          <dl className="loan-list">
            <div>
              <dt>{loan.revolving ? 'Лимит' : 'Остаток долга'}</dt>
              <dd>{formatMoney(loan.revolving ? loan.approvedAmount : loan.principalOutstanding)}</dd>
            </div>
            <div>
              <dt>К оплате сейчас</dt>
              <dd>{formatMoney(loan.dueNow)}</dd>
            </div>
            <div>
              <dt>Просрочено по графику</dt>
              <dd>{formatMoney(loan.overdueAmount)}</dd>
            </div>
            <div>
              <dt>Пени</dt>
              <dd>{formatMoney(loan.penaltyDue)}</dd>
            </div>
            <div>
              <dt>Сверка с операциями</dt>
              <dd className={data.discrepancies.length ? 'loan-bad' : 'loan-ok'}>{data.discrepancies.length ? data.discrepancies.join('; ') : 'сходится'}</dd>
            </div>
          </dl>
          <LoanProgress loan={loan} />
        </section>
        {availableActions.includes('ADVANCE') && <TimeTravel key={loan.id} loan={loan} reload={reload} />}
      </div>
      <LoanTables details={data.details} />
    </main>
  );
}

const STEPS: Array<{ label: string; step: { days?: number; months?: number } }> = [
  { label: '+10 дней', step: { days: 10 } },
  { label: '+1 месяц', step: { months: 1 } },
  { label: '+3 месяца', step: { months: 3 } },
];

/** Демо: двигаем дату этого кредита. Считает фоновый обработчик — ждём, пока кредит дойдёт до даты */
function TimeTravel({ loan, reload }: { loan: LoanDto; reload: () => Promise<void> }) {
  const [behaviour, setBehaviour] = useState<Behaviour>('PAY');
  const [until, setUntil] = useState<string | null>(null);
  const [slow, setSlow] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const waiting = until !== null && loan.status !== 'CLOSED' && loan.businessDate < until;

  useEffect(() => {
    if (!waiting) return;
    const timer = window.setInterval(() => void reload(), 700);
    const giveUp = window.setTimeout(() => setSlow(true), 15_000);
    return () => {
      window.clearInterval(timer);
      window.clearTimeout(giveUp);
    };
  }, [waiting, reload]);

  const go = async (step: { days?: number; months?: number }) => {
    if (waiting) return;
    setError(null);
    setSlow(false);
    try {
      setUntil((await loansApi.advance(loan.id, step, behaviour)).until);
    } catch (e) {
      setError((e as Error).message);
    }
  };

  return (
    <section className="card loan-demo">
      <div className="row between">
        <h3>Имитация времени</h3>
        <span className="loan-demo-tag">демо</span>
      </div>
      <p className="small muted">Сдвигает дату только этого кредита, сейчас {formatDay(loan.businessDate)}. Часы стенда не меняются.</p>
      <fieldset className="loan-behaviour">
        <legend className="label">Клиент</legend>
        {(Object.keys(BEHAVIOUR_LABEL) as Behaviour[]).map((b) => (
          <label key={b} className={behaviour === b ? 'on' : ''}>
            <input type="radio" name="behaviour" checked={behaviour === b} onChange={() => setBehaviour(b)} />
            {BEHAVIOUR_LABEL[b]}
          </label>
        ))}
      </fieldset>
      <div className="row">
        {STEPS.map((s) => (
          <Button key={s.label} view="secondary" size={48} disabled={waiting} onClick={() => void go(s.step)}>
            {s.label}
          </Button>
        ))}
      </div>
      <p className="small" role="status">
        {waiting ? (slow ? 'Обработчик ещё не дошёл до даты. Проверьте, что worker запущен.' : `Обрабатываем дни до ${formatDay(until)}…`) : until ? `Кредит обработан по ${formatDay(loan.businessDate)}.` : ''}
      </p>
      {error && (
        <p className="loan-bad" role="alert">
          {error}
        </p>
      )}
    </section>
  );
}
