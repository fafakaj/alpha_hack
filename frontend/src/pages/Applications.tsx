import { Typography } from '@alfalab/core-components/typography';
import { Link, useNavigate } from 'react-router-dom';
import { StatusBadge } from '../components/StatusBadge';
import { formatRubShort } from '../domain/money';
import { productById } from '../domain/products';
import { useStore } from '../state/store';

export function Applications() {
  const { applications } = useStore();
  const navigate = useNavigate();
  // Список уже ограничен компанией из токена — API не отдаёт чужие заявки
  const mine = applications;

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Мои заявки
        </Typography.Title>
      </div>
      <div className="card table-scroll">
        {mine.length === 0 ? (
          <p className="muted">Заявок пока нет.</p>
        ) : (
          <table className="table">
            <thead>
              <tr>
                <th>Номер</th>
                <th>Продукт</th>
                <th className="num">Сумма</th>
                <th>Цель</th>
                <th>Статус</th>
              </tr>
            </thead>
            <tbody>
              {mine.map((a) => (
                <tr
                  key={a.id}
                  className="clickable"
                  tabIndex={0}
                  aria-label={`Заявка ${a.number}: ${productById(a.productId).name}, ${formatRubShort(a.amount)}`}
                  onClick={() => navigate(`/app/applications/${a.id}`)}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' || e.key === ' ') {
                      e.preventDefault();
                      navigate(`/app/applications/${a.id}`);
                    }
                  }}
                >
                  <td>
                    <Link to={`/app/applications/${a.id}`} tabIndex={-1} onClick={(e) => e.stopPropagation()}>
                      {a.number}
                    </Link>
                  </td>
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
                      {a.number} · {formatRubShort(a.amount)} · {a.purpose}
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
