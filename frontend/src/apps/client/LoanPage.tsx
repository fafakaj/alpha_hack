import { Typography } from '@alfalab/core-components/typography';
import { LimitedInput } from '../../shared/ui/LimitHint';
import { useEffect, useState, type FormEvent } from 'react';
import { Link, useParams, useSearchParams } from 'react-router-dom';
import { loansApi, type LoanDetailsDto } from '../../shared/api/loans';
import { GatedButton } from '../../shared/access/Gated';
import { DrawForm, EarlyRepayment, RestructuringPanel, TranchesPanel, useLoanSubmit } from '../../shared/ui/LoanServicing';
import { LoanBadge, LoanProgress, LoanTables, SignalList, usePolled } from '../../shared/ui/LoanBits';
import { actionOf, formatDay, formatMoney, parseMoney, paymentProblem } from '../../shared/domain/loans';
import { formatPercent, formatRub, monthsWord } from '../../shared/domain/money';
import { usePersona } from '../../shared/state/usePersona';
import { PageLoader } from '../../shared/ui/Loading';

export function LoanPage() {
  const { id = '' } = useParams();
  const [searchParams] = useSearchParams();
  const { persona } = usePersona();
  const inn = persona.company.inn;
  const { data, error, set } = usePolled(`${inn}/${id}`, () => loansApi.get(inn, id));

  if (!data && !error) return <PageLoader title="Загружаем кредит…" />;
  if (!data)
    return (
      <main className="page">
        <div className="card" role="alert">
          <p style={{ marginTop: 0 }}>{error}</p>
          <Link className="link" to="/app/loans">
            Мои кредиты
          </Link>
        </div>
      </main>
    );
  const { loan } = data;
  const payAction = actionOf(data.availableActions, 'PAY');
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
          {loan.nextStep.amount != null && <div className="kpi">{formatMoney(loan.nextStep.amount)}</div>}
          <p className="muted">{loan.nextStep.text}</p>
          <SignalList signals={loan.signals} />
          <LoanProgress loan={loan} byPrincipal />
        </section>
        <section className="card">
          <h3>Сколько осталось</h3>
          <dl className="loan-list">
            <Fact name={loan.revolving ? 'Лимит' : 'Основной долг'} value={loan.revolving ? loan.approvedAmount : loan.principalOutstanding} />
            {loan.revolving && loan.overdraftDebt > 0 && <Fact name="Занято с процентами" value={loan.overdraftDebt} />}
            {loan.revolving && loan.status !== 'CLOSED' && <Fact name="Проценты за день на текущий долг" value={loan.overdraftInterestPerDay} />}
            {loan.revolving && <Fact name="Можно занять" value={loan.availableLimit} />}
            {loan.undrawnAmount > 0 && <Fact name="Ещё не выдано по траншам" value={loan.undrawnAmount} />}
            {loan.overdueAmount > 0 && <Fact name="Просрочено по графику" value={loan.overdueAmount} />}
            {loan.penaltyDue > 0 && <Fact name="Пени" value={loan.penaltyDue} />}
            {loan.advanceBalance > 0 && <Fact name="Внесено вперёд" value={loan.advanceBalance} />}
          </dl>
        </section>
      </div>
      {payAction && (payAction.allowed || (loan.revolving && loan.status !== 'CLOSED')) && (
        <PayForm key={loan.id} inn={inn} details={data} onPaid={set}
          unavailableReason={payAction.allowed ? undefined : payAction.reason ?? 'Платёж пока недоступен'} />
      )}
      <DrawForm inn={inn} details={data} onDone={set} />
      <TranchesPanel inn={inn} details={data} onDone={set} />
      <EarlyRepayment inn={inn} details={data} onDone={set} />
      <RestructuringPanel inn={inn} details={data} onDone={set} offerId={searchParams.get("renewalOffer") ?? undefined} />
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
function PayForm({ inn, details, onPaid, unavailableReason }: { inn: string; details: LoanDetailsDto; onPaid: (d: LoanDetailsDto) => void; unavailableReason?: string }) {
  const { loan, maxPayment } = details;
  const suggested = String(loan.revolving ? maxPayment : loan.nextStep.amount ?? 0).replace('.', ',');
  const [text, setText] = useState(suggested);
  const [touched, setTouched] = useState(false);
  const { send, busy, view } = useLoanSubmit(onPaid);
  // Пока клиент сумму не менял, подставляем нужную сейчас
  useEffect(() => {
    if (!touched) setText(suggested);
  }, [suggested, touched]);
  const amount = parseMoney(text);
  const problem = unavailableReason ?? paymentProblem(amount, maxPayment);
  // Кредит без невыданных траншей: потолок платежа — ровно сумма, которая закрывает его сегодня
  const closes = !loan.revolving && loan.undrawnAmount === 0 && maxPayment > 0;
  const payAll = () => {
    setText(String(maxPayment).replace('.', ','));
    setTouched(true);
  };

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (busy || problem || amount === null) return;
    const paid = await send(key => loansApi.pay(inn, loan.id, amount, key),
      `Платёж ${formatMoney(amount)} принят`, JSON.stringify([inn, loan.id, amount]));
    if (paid) setTouched(false);
  };

  return (
    <form className="card loan-pay" onSubmit={(e) => void submit(e)} noValidate>
      <h3>Внести платёж</h3>
      <p>
        {loan.revolving
          ? 'Платёж погашает задолженность. Лимит действует до конца договора.'
          : closes
            ? `Это платёж по графику. Внесёте ${formatMoney(maxPayment)} — кредит закроется сегодня, проценты за будущие месяцы не возьмём.`
            : 'Это платёж по графику. Чтобы закрыть кредит сегодня, выберите «Погасить досрочно».'}
      </p>
      <div className="loan-pay-row">
        <label className="label" htmlFor="loan-payment-amount">Сумма, ₽</label>
        <LimitedInput
          id="loan-payment-amount"
          inputMode="decimal"
          disabled={busy || !!unavailableReason}
          value={text}
          max={maxPayment > 0 ? maxPayment : undefined}
          format={formatMoney}
          onValue={(v) => {
            setText(v.replace('.', ','));
            setTouched(true);
          }}
        />
        <GatedButton view="accent" size={48} type="submit" reason={problem} loading={busy}>
          {closes && amount === maxPayment ? 'Внести и закрыть кредит' : 'Внести'}
        </GatedButton>
      </div>
      {closes && amount !== maxPayment && (
        <button type="button" className="link-btn" disabled={busy} onClick={payAll}>
          Закрыть кредит целиком: {formatMoney(maxPayment)}
        </button>
      )}
      <p className="small muted">
        Сначала гасятся просроченные проценты и долг, потом текущий платёж, потом пени. Лишнее полежит авансом до следующей даты.
      </p>
      {view}
    </form>
  );
}
