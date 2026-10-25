import { Typography } from '@alfalab/core-components/typography';
import { Link, useNavigate } from 'react-router-dom';
import { usePersona } from '../state/usePersona';
import { StatusBadge } from '../components/StatusBadge';
import { formatRubShort } from '../domain/money';
import { productById } from '../domain/products';
import { useStore } from '../state/store';

export function Applications() {
  const { applications } = useStore();
  const { persona } = usePersona();
  const navigate = useNavigate();
  const mine = applications.filter((a) => a.personaId === persona.id);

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
          <table className="table with-cards">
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
                <tr key={a.id} className="clickable" onClick={() => navigate(`/app/applications/${a.id}`)}>
                  <th scope="row">
                    <Link to={`/app/applications/${a.id}`} onClick={(e) => e.stopPropagation()}>
                      {a.number}
                    </Link>
                  </th>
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
