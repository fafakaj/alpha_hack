import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { Link, useNavigate } from 'react-router-dom';
import { usePersona } from '../../shared/state/usePersona';
import { Mascot } from '../../shared/ui/Mascot';
import { StatusBadge } from '../../shared/ui/StatusBadge';
import { formatDate, formatRubShort } from '../../shared/domain/money';
import { productById } from '../../shared/domain/products';
import { isFinalStatus } from '../../shared/domain/status';
import type { LoanApplication } from '../../shared/domain/types';
import { useStore } from '../../shared/state/store';

export function Applications() {
  const { applications } = useStore();
  const { persona } = usePersona();
  const navigate = useNavigate();
  // Свежие сверху
  const mine = applications.filter((a) => a.companyInn === persona.company.inn).sort((a, b) => b.createdAt - a.createdAt);
  const active = mine.filter((a) => !isFinalStatus(a.status));
  const archived = mine.filter((a) => isFinalStatus(a.status));

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Мои заявки
        </Typography.Title>
      </div>
      {active.length === 0 ? (
        <div className="card apps-empty">
          <Mascot pose="inspect" height={130} />
          <p className="muted">{archived.length ? 'Активных заявок нет.' : 'Заявок пока нет. Подберём кредит под задачу бизнеса — это займёт пару минут.'}</p>
          <Button view="accent" size={48} onClick={() => navigate('/app/products')}>
            Подобрать кредит
          </Button>
        </div>
      ) : (
        <ApplicationList applications={active} />
      )}
      {archived.length > 0 && (
        <details className="loan-archive">
          <summary>Архив завершённых заявок ({archived.length})</summary>
          <ApplicationList applications={archived} />
        </details>
      )}
    </main>
  );
}

function ApplicationList({ applications }: { applications: LoanApplication[] }) {
  const navigate = useNavigate();
  return (
    <div className="card table-scroll">
      <table className="table with-cards">
        <thead>
          <tr>
            <th>Номер</th>
            <th>Дата</th>
            <th>Продукт</th>
            <th className="num">Сумма</th>
            <th>Цель</th>
            <th>Статус</th>
          </tr>
        </thead>
        <tbody>
          {applications.map((a) => (
            <tr key={a.id} className="clickable" onClick={() => navigate(`/app/applications/${a.id}`)}>
              <th scope="row">
                <Link to={`/app/applications/${a.id}`} onClick={(e) => e.stopPropagation()}>
                  {a.number}
                </Link>
              </th>
              <td>{formatDate(a.createdAt)}</td>
              <td>{productById(a.productId).name}</td>
              <td className="num">{formatRubShort(a.amount)}</td>
              <td>{a.purpose}</td>
              <td>
                <StatusBadge status={a.status} />
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <ul className="app-cards">
        {applications.map((a) => (
          <li key={a.id}>
            <Link to={`/app/applications/${a.id}`}>
              <span>
                <b>{productById(a.productId).name}</b>
                <span className="small muted">
                  {a.number} от {formatDate(a.createdAt)} · {formatRubShort(a.amount)} · {a.purpose}
                </span>
              </span>
              <StatusBadge status={a.status} />
            </Link>
          </li>
        ))}
      </ul>
    </div>
  );
}
