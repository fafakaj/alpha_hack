import { PlanDiff } from '../../../shared/ui/PlanChange';
import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { bankLoansApi, type BankLoanDto, type Behaviour, type LoanDto, type LoanOperationDto } from '../../../shared/api/loans';
import { GatedButton } from '../../../shared/access/Gated';
import { LoanBadge, LoanProgress, LoanTables, SignalList, usePolled } from '../../../shared/ui/LoanBits';
import { CheckList, TrancheBadge } from '../../../shared/ui/LoanServicing';
import { BEHAVIOUR_LABEL, OPERATION_LABEL, SIGNAL_LABEL, actionOf, companyName, saveBlob, formatDay, formatMoney } from '../../../shared/domain/loans';
import { formatPercent, formatRub, monthsWord } from '../../../shared/domain/money';

export function BackofficeLoan() {
  const { id = '' } = useParams();
  const { data, error, reload, set } = usePolled(id, () => bankLoansApi.bankLoan(id));
  const [reversing, setReversing] = useState<LoanOperationDto | null>(null);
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
          <SignalList signals={loan.signals} />
          <LoanProgress loan={loan} />
        </section>
        {actionOf(availableActions, 'ADVANCE')?.allowed && <TimeTravel key={loan.id} loan={loan} inn={data.companyInn} reload={reload} />}
      </div>
      <RestructuringDecision data={data} onDone={set} />
      <TrancheDecision data={data} onDone={set} />
      <PlanChangeDecision data={data} onDone={set} />
      {reversing && <Reversal loanId={loan.id} operation={reversing} onDone={set} close={() => setReversing(null)} />}
      <LoanTables details={data.details} download={(kind) => bankLoansApi.exportBank(loan.id, kind)} onReverse={actionOf(availableActions, 'REVERSE')?.allowed ? setReversing : undefined} />
      {data.signalHistory.length > 0 && (
        <section className="card">
          <h3>История сигналов</h3>
          <ul className="loan-requests">
            {data.signalHistory.map((x) => (
              <li key={x.code + x.raisedAt}>
                {formatDay(x.raisedOn)} · <b>{SIGNAL_LABEL[x.code] ?? x.code}</b> — {x.message} {x.resolvedAt ? <span className="muted">Закрыт.</span> : <b>Открыт.</b>}
              </li>
            ))}
          </ul>
        </section>
      )}
    </main>
  );
}

const STEPS: Array<{ label: string; step: { days?: number; months?: number } }> = [
  { label: '+10 дней', step: { days: 10 } },
  { label: '+1 месяц', step: { months: 1 } },
  { label: '+3 месяца', step: { months: 3 } },
];

/** Демо: двигаем дату этого кредита. Считает фоновый обработчик — ждём, пока кредит дойдёт до даты */
function TimeTravel({ loan, inn, reload }: { loan: LoanDto; inn: string; reload: () => Promise<void> }) {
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
      setUntil((await bankLoansApi.advance(loan.id, step, behaviour)).until);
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
      <div className="row" style={{ marginTop: 10 }}>
        <span className="label">Поступления клиента</span>
        {([
          { label: 'Упали на 60%', factor: 0.4 },
          { label: 'Нет поступлений', factor: 0 },
          { label: 'Нет поступлений, кредит потрачен', factor: 0, spent: loan.approvedAmount },
          { label: 'Как обычно', factor: 1 },
        ] as Array<{ label: string; factor: number; spent?: number }>).map((x) => (
          <Button
            key={x.label}
            view="secondary"
            size={40}
            onClick={() => {
              setError(null);
              bankLoansApi
                .setIncome(inn, x.factor, x.spent)
                .then(reload)
                .catch((e: Error) => setError(e.message));
            }}
          >
            {x.label}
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

/** Действие аналитика с комментарием: занятость и ответ сервера рядом */
function useDecision(onDone: (d: BankLoanDto) => void) {
  const [comment, setComment] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const run = async (call: () => Promise<BankLoanDto>) => {
    setBusy(true);
    setError(null);
    try {
      onDone(await call());
      setComment('');
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };
  const field = (
    <>
      <label className="loan-field">
        <span className="label">Комментарий клиенту (для отказа и запроса — обязательно)</span>
        <textarea rows={2} maxLength={300} value={comment} onChange={(e) => setComment(e.target.value)} />
      </label>
      {error && (
        <p className="loan-bad" role="alert">
          {error}
        </p>
      )}
    </>
  );
  return { comment, busy, run, field, needComment: comment.trim() ? null : 'Напишите клиенту, в чём дело' };
}

function RestructuringDecision({ data, onDone }: { data: BankLoanDto; onDone: (d: BankLoanDto) => void }) {
  const { comment, busy, run, field, needComment } = useDecision(onDone);
  const { loan, restructurings } = data.details;
  const open = restructurings.find((r) => r.status === 'REQUESTED' || r.status === 'AWAITING_SECOND');
  if (!open) return null;
  const p = open.preview;
  return (
    <section className="card loan-pay">
      <h3>{loan.revolving ? 'Запрос: продлить лимит' : 'Запрос: новый график'}</h3>
      <p>«{open.reason}»</p>
      <dl className="loan-list">
        <div>
          <dt>Что просит</dt>
          <dd>{loan.revolving ? `ещё ${open.extendMonths} мес.` : `отсрочка ${open.graceMonths} мес., продление ${open.extendMonths} мес.`}</dd>
        </div>
        {p && (
          <div>
            <dt>Платёж</dt>
            <dd>
              {formatMoney(p.oldPayment)} → {formatMoney(p.newPayment)}
            </dd>
          </div>
        )}
        <div>
          <dt>DSCR при новом графике</dt>
          <dd>{data.restructuringDscr === undefined ? 'источники не ответили' : `×${data.restructuringDscr.toLocaleString('ru-RU')}`}</dd>
        </div>
        {open.firstSignedBy && (
          <div>
            <dt>Первая подпись</dt>
            <dd>{open.firstSignedBy}</dd>
          </div>
        )}
      </dl>
      {field}
      <div className="row">
        <GatedButton view="accent" size={48} reason={null} loading={busy} onClick={() => void run(() => bankLoansApi.decideRestructuring(loan.id, open.id, true, comment))}>
          {open.status === 'AWAITING_SECOND' ? 'Подтвердить второй подписью' : 'Одобрить'}
        </GatedButton>
        <GatedButton view="secondary" size={48} reason={needComment} onClick={() => void run(() => bankLoansApi.decideRestructuring(loan.id, open.id, false, comment))}>
          Отказать
        </GatedButton>
      </div>
    </section>
  );
}

function TrancheDecision({ data, onDone }: { data: BankLoanDto; onDone: (d: BankLoanDto) => void }) {
  const { comment, busy, run, field, needComment } = useDecision(onDone);
  const { loan, tranches } = data.details;
  const [fileError, setFileError] = useState<string | null>(null);
  const asked = tranches.find((t) => t.status === 'REQUESTED');
  if (tranches.length === 0) return null;
  return (
    <section className="card loan-pay">
      <h3>Транши</h3>
      <ul className="loan-requests">
        {tranches.map((t) => (
          <li key={t.no}>
            {t.no}. {formatMoney(t.amount)} — {t.purpose} <TrancheBadge status={t.status} />
            {t.documents.map((d) => (
              <button
                key={d.id}
                type="button"
                className="link-btn small"
                onClick={() =>
                  void bankLoansApi
                    .trancheDocument(loan.id, d.id)
                    .then((b) => saveBlob(b, d.fileName))
                    .catch((e: Error) => setFileError(e.message))
                }
              >
                {d.kind === 'BASIS' ? 'Основание' : 'Траты'}: {d.fileName}
              </button>
            ))}
          </li>
        ))}
      </ul>
      {fileError && (
        <p className="loan-bad" role="alert">
          {fileError}
        </p>
      )}
      {asked && (
        <>
          <h4>
            Решение по траншу {asked.no}: {formatMoney(asked.amount)}
          </h4>
          {data.trancheChecks ? <CheckList checks={data.trancheChecks} /> : <p className="muted">Условия сейчас не проверить: источники не ответили.</p>}
          {asked.firstSignedBy && <p className="small muted">Первая подпись: {asked.firstSignedBy}</p>}
          {field}
          <div className="row">
            <GatedButton
              view="accent"
              size={48}
              loading={busy}
              reason={data.trancheChecks?.find((c) => !c.passed)?.text ?? null}
              onClick={() => void run(() => bankLoansApi.decideTranche(loan.id, asked.no, 'APPROVE', comment))}
            >
              Выдать
            </GatedButton>
            <GatedButton view="secondary" size={48} reason={needComment} onClick={() => void run(() => bankLoansApi.decideTranche(loan.id, asked.no, 'REQUEST_INFO', comment))}>
              Запросить документ
            </GatedButton>
            <GatedButton view="secondary" size={48} reason={needComment} onClick={() => void run(() => bankLoansApi.decideTranche(loan.id, asked.no, 'DECLINE', comment))}>
              Отклонить
            </GatedButton>
          </div>
        </>
      )}
    </section>
  );
}

/** Клиент просит другой план траншей: согласие аналитика само ничего не меняет, клиент подпишет план заново */
function PlanChangeDecision({ data, onDone }: { data: BankLoanDto; onDone: (d: BankLoanDto) => void }) {
  const { comment, busy, run, field, needComment } = useDecision(onDone);
  const { loan, tranches, planChanges, availableActions } = data.details;
  const asked = planChanges.find((c) => c.status === 'REQUESTED');
  const waiting = planChanges.find((c) => c.status === 'AWAITING_SIGNATURE');
  const action = actionOf(availableActions, 'DECIDE_PLAN_CHANGE');
  if (!action || (!asked && !waiting)) return null;
  return (
    <section className="card loan-pay">
      <h3>Изменение плана траншей</h3>
      {waiting && <p className="muted">Согласовано ({waiting.decidedBy}). Новый план начнёт действовать после подписи клиента.</p>}
      {asked && (
        <>
          <p>Причина клиента: {asked.reason}. Сумма договора не меняется.</p>
          <PlanDiff tranches={tranches} lines={asked.lines} />
          {field}
          <div className="row">
            <GatedButton view="accent" size={48} loading={busy} reason={action.reason ?? null} onClick={() => void run(() => bankLoansApi.decidePlanChange(loan.id, asked.id, true, comment))}>
              Согласовать
            </GatedButton>
            <GatedButton view="secondary" size={48} reason={needComment} onClick={() => void run(() => bankLoansApi.decidePlanChange(loan.id, asked.id, false, comment))}>
              Отклонить
            </GatedButton>
          </div>
        </>
      )}
    </section>
  );
}

function Reversal({ loanId, operation, onDone, close }: { loanId: string; operation: LoanOperationDto; onDone: (d: BankLoanDto) => void; close: () => void }) {
  const { comment, busy, run, field, needComment } = useDecision((d) => {
    onDone(d);
    close();
  });
  return (
    <section className="card loan-pay" aria-label="Сторно">
      <h3>
        Сторно: {OPERATION_LABEL[operation.kind]} {formatMoney(operation.amount)} от {formatDay(operation.businessDate)}
      </h3>
      <p className="small muted">Остатки вернутся, прежняя операция останется в журнале со ссылкой.</p>
      {field}
      <div className="row">
        <GatedButton view="accent" size={48} loading={busy} reason={needComment ? 'Напишите причину сторно' : null} onClick={() => void run(() => bankLoansApi.reverse(loanId, operation.id, comment))}>
          Сторнировать
        </GatedButton>
        <Button view="secondary" size={48} onClick={close}>
          Отмена
        </Button>
      </div>
    </section>
  );
}
