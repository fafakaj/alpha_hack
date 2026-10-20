import { Typography } from '@alfalab/core-components/typography';
import { useNavigate } from 'react-router-dom';
import { StatusBadge } from '../components/StatusBadge';
import { formatPercent, formatRubShort, formatTime } from '../domain/money';
import { personaById } from '../domain/personas';
import { productById } from '../domain/products';
import { useStore } from '../state/store';

export function Backoffice() {
  const { applications } = useStore();
  const navigate = useNavigate();
  const sorted = [...applications].sort((a, b) => Number(b.status === 'MANUAL_REVIEW') - Number(a.status === 'MANUAL_REVIEW') || b.updatedAt - a.updatedAt);
  const decided = applications.filter((a) => a.decision);
  const auto = decided.filter((a) => a.decision?.decidedBy === 'auto' && a.status !== 'MANUAL_REVIEW').length;
  const kpis = [
    { label: 'Всего заявок', value: applications.length },
    { label: 'Ждут аналитика', value: applications.filter((a) => a.status === 'MANUAL_REVIEW').length },
    { label: 'В конвейере', value: applications.filter((a) => ['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING'].includes(a.status)).length },
    { label: 'Решено без человека', value: decided.length ? `${Math.round((auto / decided.length) * 100)}%` : '—' },
  ];

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Очередь заявок МСБ
        </Typography.Title>
        <p>Заявки из кабинета клиентов появляются здесь сразу. Сначала — те, что ждут решения аналитика.</p>
      </div>
      <div className="grid-3" style={{ gridTemplateColumns: 'repeat(4, minmax(0, 1fr))', marginBottom: 20 }}>
        {kpis.map((k) => (
          <div key={k.label} className="card">
            <div className="label">{k.label}</div>
            <div className="kpi">{k.value}</div>
          </div>
        ))}
      </div>
      <div className="card table-scroll">
        <table className="table">
          <thead>
            <tr>
              <th>Заявка</th>
              <th>Клиент</th>
              <th>Продукт</th>
              <th className="num">Сумма</th>
              <th className="num">Риск</th>
              <th>Статус</th>
              <th>Обновлена</th>
            </tr>
          </thead>
          <tbody>
            {sorted.map((a) => {
              const p = personaById(a.personaId);
              return (
                <tr key={a.id} className="clickable" onClick={() => navigate(`/backoffice/${a.id}`)}>
                  <td>{a.number}</td>
                  <td>
                    {p.emoji} {p.company.name}
                    <div className="small muted">ИНН {p.company.inn}</div>
                  </td>
                  <td>{productById(a.productId).name}</td>
                  <td className="num">{formatRubShort(a.amount)}</td>
                  <td className="num">{a.decision ? `${a.decision.riskClass} · PD ${formatPercent(a.decision.pd)}` : '—'}</td>
                  <td>
                    <StatusBadge status={a.status} />
                  </td>
                  <td className="small muted">{formatTime(a.updatedAt)}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
    </main>
  );
}
