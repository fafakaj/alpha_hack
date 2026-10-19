import { Typography } from '@alfalab/core-components/typography';
import { useNavigate } from 'react-router-dom';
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
                <tr key={a.id} className="clickable" onClick={() => navigate(`/app/applications/${a.id}`)}>
                  <td>{a.number}</td>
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
      </div>
    </main>
  );
}
