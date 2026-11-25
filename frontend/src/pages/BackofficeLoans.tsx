import { Typography } from '@alfalab/core-components/typography';
import { useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { loansApi } from '../api/loans';
import { LoanBadge, usePolled } from '../components/LoanBits';
import { companyName, formatDay, formatMoney } from '../domain/loans';
import { formatPercent, formatRubShort } from '../domain/money';

/** Портфель банка: объём, корзины просрочки, кредиты по выбранной корзине */
export function BackofficeLoans() {
  const [delay, setDelay] = useState<string | null>(null);
  const navigate = useNavigate();
  const { data, error, reload } = usePolled(delay ?? 'all', () => loansApi.portfolio(delay));
  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Кредитный портфель
        </Typography.Title>
        <p>Выданные кредиты: остаток долга, просрочка, дефолты. Корзина просрочки отбирает список.</p>
      </div>
      {!data && (
        <div className="card" role={error ? 'alert' : undefined}>
          <p style={{ marginTop: 0 }}>{error ? `Портфель не загрузился: ${error}` : 'Загружаем портфель…'}</p>
          {error && (
            <button type="button" className="link-btn" onClick={() => void reload()}>
              Повторить
            </button>
          )}
        </div>
      )}
      {data && (
        <>
          <div className="bo-queue-kpis">
            <Kpi label="Остаток долга" value={formatRubShort(data.principal)} />
            <Kpi label="Открытые лимиты овердрафта" value={formatRubShort(data.overdraftLimits)} />
            <Kpi label="В просрочке" value={data.overdueShare === undefined ? '—' : formatPercent(data.overdueShare)} note={formatRubShort(data.overduePrincipal)} />
            <Kpi label="Кредитов открыто" value={String(data.open)} note={`дефолт ${data.defaults} · закрыто ${data.closed}`} />
          </div>
          <section className="card">
            <div className="row between">
              <h3>Просрочка, дней</h3>
              {delay && (
                <button type="button" className="link-btn" onClick={() => setDelay(null)}>
                  Показать все
                </button>
              )}
            </div>
            <div className="loan-buckets">
              {data.buckets.map((b) => (
                <button key={b.delay} type="button" className={`loan-bucket b-${b.delay.toLowerCase()} ${delay === b.delay ? 'on' : ''}`} aria-pressed={delay === b.delay} onClick={() => setDelay(delay === b.delay ? null : b.delay)}>
                  <span className="label">{b.days}</span>
                  <b>{formatRubShort(b.principal)}</b>
                  <span className="small muted">
                    кредитов: {b.count}
                    {b.share !== undefined && ` · ${formatPercent(b.share)}`}
                  </span>
                  <span className="loan-bar" aria-hidden="true">
                    <span style={{ width: `${(b.share ?? 0) * 100}%` }} />
                  </span>
                </button>
              ))}
            </div>
          </section>
          <section className="card table-scroll" tabIndex={0} role="region" aria-label="Кредиты">
            {data.loans.length === 0 ? (
              <p className="muted">{delay ? 'В этой корзине кредитов нет.' : 'Выданных кредитов пока нет: они появятся после подписания первой оферты.'}</p>
            ) : (
              <table className="table">
                <thead>
                  <tr>
                    <th>Кредит</th>
                    <th>Клиент</th>
                    <th>Продукт</th>
                    <th className="num">Выдано / лимит</th>
                    <th className="num">Остаток долга</th>
                    <th className="num">Пени</th>
                    <th className="num">Дней просрочки</th>
                    <th>Статус</th>
                    <th>Дата кредита</th>
                  </tr>
                </thead>
                <tbody>
                  {data.loans.map((l) => (
                    <tr key={l.id} className="clickable" onClick={() => navigate(`/backoffice/loans/${l.id}`)}>
                      <th scope="row">
                        <Link to={`/backoffice/loans/${l.id}`} onClick={(e) => e.stopPropagation()}>
                          {l.number}
                        </Link>
                      </th>
                      <td>{companyName(l.companyInn)}</td>
                      <td>{l.productName}</td>
                      <td className="num">{formatRubShort(l.approvedAmount)}</td>
                      <td className="num">{formatMoney(l.principalOutstanding)}</td>
                      <td className="num">{l.penaltyDue ? formatMoney(l.penaltyDue) : '—'}</td>
                      <td className="num">{l.daysPastDue || '—'}</td>
                      <td>
                        <LoanBadge status={l.status} />
                      </td>
                      <td>{formatDay(l.businessDate)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </section>
        </>
      )}
    </main>
  );
}

function Kpi({ label, value, note }: { label: string; value: string; note?: string }) {
  return (
    <div className="card">
      <div className="label">{label}</div>
      <div className="kpi">{value}</div>
      {note && <div className="small muted">{note}</div>}
    </div>
  );
}
