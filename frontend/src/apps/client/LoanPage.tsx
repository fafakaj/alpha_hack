import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Link, useParams } from 'react-router-dom';
import { ApiError } from '../../shared/api/client';
import { loansApi, type LoanDetailsDto } from '../../shared/api/loans';
import { GatedButton } from '../../shared/access/Gated';
import { DrawForm, EarlyRepayment, RestructuringPanel, TranchesPanel } from '../../shared/ui/LoanServicing';
import { LoanBadge, LoanProgress, LoanTables, SignalList, usePolled } from '../../shared/ui/LoanBits';
import { actionOf, formatDay, formatMoney, parseMoney, paymentProblem } from '../../shared/domain/loans';
import { formatPercent, formatRub, monthsWord } from '../../shared/domain/money';
import { usePersona } from '../../shared/state/usePersona';

export function LoanPage() {
  const { id = '' } = useParams();
  const { persona } = usePersona();
  const inn = persona.company.inn;
  const { data, error, set } = usePolled(`${inn}/${id}`, () => loansApi.get(inn, id));

  if (!data)
    return (
      <main className="page">
        <div className="card" role={error ? 'alert' : undefined}>
          <p style={{ marginTop: 0 }}>{error ?? 'Загружаем кредит…'}</p>
          <Link className="link" to="/app/loans">
            Мои кредиты
          </Link>
        </div>
      </main>
    );
  const { loan } = data;
  return (
    <main className="page">
      <Link className="link small" to="/app/loans">
        ← Мои кредиты
      </Link>
      <div className="page-head" style={{ marginTop: 8 }}>
        <div className="row">
          <Typography.Title tag="h1" view="medium">
            {loan.productName} · {loan.number}
          </Typography.Title>
          <LoanBadge status={loan.status} />
        </div>
        <p>
          {formatRub(loan.approvedAmount)} на {loan.termMonths} {monthsWord(loan.termMonths)} под {formatPercent(loan.rate)}, с {formatDay(loan.openedOn)}. Данные на{' '}
          {formatDay(loan.businessDate)}.
        </p>
      </div>
      <div className="grid-2 loan-top">
        <section className={`card ${loan.daysPastDue > 0 ? 'loan-late' : ''}`}>
          <h3>{loan.nextStep.title}</h3>
          {loan.nextStep.amount ? <div className="kpi">{formatMoney(loan.nextStep.amount)}</div> : null}
          <p className="muted">{loan.nextStep.text}</p>
          <SignalList signals={loan.signals} />
          <LoanProgress loan={loan} />
        </section>
        <section className="card">
          <h3>Сколько осталось</h3>
          <dl className="loan-list">
            <Fact name={loan.revolving ? 'Лимит' : 'Основной долг'} value={loan.revolving ? loan.approvedAmount : loan.principalOutstanding} />
            {loan.revolving && loan.overdraftDebt > 0 && <Fact name="Занято с процентами" value={loan.overdraftDebt} />}
            {loan.revolving && <Fact name="Можно занять" value={loan.availableLimit} />}
            {loan.undrawnAmount > 0 && <Fact name="Ещё не выдано по траншам" value={loan.undrawnAmount} />}
            {loan.overdueAmount > 0 && <Fact name="Просрочено по графику" value={loan.overdueAmount} />}
            {loan.penaltyDue > 0 && <Fact name="Пени" value={loan.penaltyDue} />}
            {loan.advanceBalance > 0 && <Fact name="Внесено вперёд" value={loan.advanceBalance} />}
          </dl>
        </section>
      </div>
      {actionOf(data.availableActions, 'PAY')?.allowed && <PayForm key={loan.id} inn={inn} details={data} onPaid={set} />}
      <DrawForm inn={inn} details={data} onDone={set} />
      <TranchesPanel inn={inn} details={data} onDone={set} />
      <EarlyRepayment inn={inn} details={data} onDone={set} />
      <RestructuringPanel inn={inn} details={data} onDone={set} />
      <LoanTables details={data} download={(kind) => loansApi.exportClient(inn, loan.id, kind)} />
    </main>
  );
}

function Fact({ name, value }: { name: string; value: number }) {
  return (
    <div>
      <dt>{name}</dt>
      <dd>{formatMoney(value)}</dd>
    </div>
  );
}

/** Ключ платежа живёт, пока сумма та же и ответа нет: повтор после обрыва связи не спишет деньги второй раз */
function PayForm({ inn, details, onPaid }: { inn: string; details: LoanDetailsDto; onPaid: (d: LoanDetailsDto) => void }) {
  const { loan, maxPayment } = details;
  const suggested = String(loan.nextStep.amount ?? 0).replace('.', ',');
  const [text, setText] = useState(suggested);
  const [touched, setTouched] = useState(false);
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<{ ok: boolean; text: string } | null>(null);
  const key = useRef(crypto.randomUUID());
  // Пока клиент сумму не менял, подставляем нужную сейчас
  useEffect(() => {
    if (!touched) setText(suggested);
  }, [suggested, touched]);
  const amount = parseMoney(text);
  const problem = paymentProblem(amount, maxPayment);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy || problem || amount === null) return;
    setBusy(true);
    setNote(null);
    try {
      onPaid(await loansApi.pay(inn, loan.id, amount, key.current));
      key.current = crypto.randomUUID();
      setTouched(false);
      setNote({ ok: true, text: `Платёж ${formatMoney(amount)} принят` });
    } catch (err) {
      // Отказ сервера окончателен — следующая попытка с новым ключом; обрыв связи — с тем же
      if (err instanceof ApiError && err.status >= 400 && err.status < 500 && err.status !== 409) key.current = crypto.randomUUID();
      setNote({ ok: false, text: (err as Error).message });
    } finally {
      setBusy(false);
    }
  };

  return (
    <form className="card loan-pay" onSubmit={(e) => void submit(e)} noValidate>
      <h3>Внести платёж</h3>
      <p>{loan.revolving ? 'Платёж погашает задолженность. Лимит действует до конца договора.' : 'Это платёж по графику. Чтобы закрыть кредит сегодня, выберите «Погасить досрочно».'}</p>
      <div className="row loan-pay-row">
        <label className="loan-field">
          <span className="label">Сумма, ₽</span>
          <input
            inputMode="decimal"
            value={text}
            onChange={(e) => {
              setText(e.target.value);
              setTouched(true);
              key.current = crypto.randomUUID();
            }}
          />
        </label>
        <GatedButton view="accent" size={48} type="submit" reason={problem} loading={busy}>
          Внести
        </GatedButton>
      </div>
      <p className="small muted">
        Сначала гасятся просроченные проценты и долг, потом текущий платёж, потом пени. Лишнее полежит авансом до следующей даты.
      </p>
      {note && (
        <p className={note.ok ? 'loan-ok' : 'loan-bad'} role={note.ok ? 'status' : 'alert'}>
          {note.text}
        </p>
      )}
    </form>
  );
}
