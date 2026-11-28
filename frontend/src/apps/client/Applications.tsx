import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { Link, useNavigate } from 'react-router-dom';
import { usePersona } from '../../shared/state/usePersona';
import { Mascot } from '../../shared/ui/Mascot';
import { StatusBadge } from '../../shared/ui/StatusBadge';
import { formatDate, formatRubShort } from '../../shared/domain/money';
import { productById } from '../../shared/domain/products';
import { useStore } from '../../shared/state/store';

export function Applications() {
  const { applications } = useStore();
  const { persona } = usePersona();
  const navigate = useNavigate();
  // Свежие сверху
  const mine = applications.filter((a) => a.companyInn === persona.company.inn).sort((a, b) => b.createdAt - a.createdAt);

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Мои заявки
        </Typography.Title>
        <Link to="/app/collection">Подготовить досье с помощником</Link>
      </div>
      <div className="card table-scroll">
        {mine.length === 0 ? (
          <div className="apps-empty">
            <Mascot pose="hello" height={130} />
            <p className="muted">Заявок пока нет. Подберём кредит под задачу бизнеса — это займёт пару минут.</p>
            <Button view="accent" size={48} onClick={() => navigate('/app/products')}>
              Подобрать кредит
            </Button>
          </div>
        ) : (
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
              {mine.map((a) => (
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
        )}
        {mine.length > 0 && (
          <ul className="app-cards">
            {mine.map((a) => (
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
        )}
      </div>
    </main>
  );
}
