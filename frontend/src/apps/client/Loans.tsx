import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { Link, useNavigate } from 'react-router-dom';
import { loansApi, type LoanDto } from '../../shared/api/loans';
import { LoanBadge, LoanProgress, SignalList, usePolled } from '../../shared/ui/LoanBits';
import { Mascot } from '../../shared/ui/Mascot';
import { formatMoney } from '../../shared/domain/loans';
import { formatRubShort } from '../../shared/domain/money';
import { usePersona } from '../../shared/state/usePersona';
import { SkeletonRows } from '../../shared/ui/Loading';

/** «Мои кредиты»: что выдано, сколько осталось и что делать дальше */
export function Loans() {
  const { persona } = usePersona();
  const inn = persona.company.inn;
  const navigate = useNavigate();
  const { data, error, reload } = usePolled(inn, () => loansApi.list(inn));
  const active = data?.filter(loan => loan.status !== 'CLOSED');
  const archived = data?.filter(loan => loan.status === 'CLOSED');

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Мои кредиты
        </Typography.Title>
        <p>График, платежи и остаток — по данным банка.</p>
      </div>
      {error && !data && (
        <div className="card" role="alert">
          <p style={{ marginTop: 0 }}>Кредиты не загрузились: {error}</p>
          <button type="button" className="link-btn" onClick={() => void reload()}>
            Повторить
          </button>
        </div>
      )}
      {!data && !error && (
        <div className="card">
          <SkeletonRows rows={3} label="Загружаем кредиты…" />
        </div>
      )}
      {active?.length === 0 && (
        <div className="card apps-empty">
          <Mascot pose="hello" height={130} />
          <p className="muted">Действующих кредитов нет. Здесь появится график, как только деньги поступят на счёт.</p>
          <Button view="accent" size={48} onClick={() => navigate('/app/products')}>
            Подобрать кредит
          </Button>
        </div>
      )}
      {active && <LoanCards loans={active} />}
      {!!archived?.length && (
        <details className="loan-archive">
          <summary>Архив закрытых кредитов ({archived.length})</summary>
          <LoanCards loans={archived} />
        </details>
      )}
    </main>
  );
}

function LoanCards({ loans }: { loans: LoanDto[] }) {
  return (
    <div className="stack">
      {loans.map((loan) => (
        <article key={loan.id} className={`card loan-card ${loan.daysPastDue > 0 ? 'late' : ''}`}>
          <div className="row between">
            <h2>
              <Link to={`/app/loans/${loan.id}`}>
                {loan.productName} · {loan.number}
              </Link>
            </h2>
            <LoanBadge status={loan.status} />
          </div>
          <dl className="loan-facts">
            <div>
              <dt>{loan.revolving ? 'Лимит' : 'Основной долг'}</dt>
              <dd>{loan.revolving ? formatRubShort(loan.approvedAmount) : formatMoney(loan.principalOutstanding)}</dd>
            </div>
            {loan.advanceBalance > 0 && (
              <div>
                <dt>Внесено вперёд</dt>
                <dd>{formatMoney(loan.advanceBalance)}</dd>
              </div>
            )}
            <div>
              <dt>{loan.nextStep.title}</dt>
              <dd>{loan.nextStep.amount != null ? formatMoney(loan.nextStep.amount) : '—'}</dd>
            </div>
          </dl>
          <p className="small muted">{loan.nextStep.text}</p>
          <SignalList signals={loan.signals} />
          <LoanProgress loan={loan} byPrincipal />
        </article>
      ))}
    </div>
  );
}
