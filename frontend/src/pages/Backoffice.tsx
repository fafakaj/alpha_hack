import { Typography } from '@alfalab/core-components/typography';
import { useNavigate } from 'react-router-dom';
import { AnimatedNumber, useFlip } from '../components/Motion';
import { StatusBadge } from '../components/StatusBadge';
import { formatPercent, formatRubShort, formatTime } from '../domain/money';
import { demoByInn } from '../domain/demo';
import { productById } from '../domain/products';
import { TRACKER_STAGES, stageIndex } from '../domain/status';
import { useStore } from '../state/store';
import { CompanyIcon } from '../components/Glyph';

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
    { label: 'Решено без человека', value: decided.length ? Math.round((auto / decided.length) * 100) : null, suffix: '%' },
  ];
  // Воронка: сколько заявок сейчас на каждом этапе конвейера
  const funnel = TRACKER_STAGES.map((stage, i) => ({ stage, count: applications.filter((a) => stageIndex(a.status) === i).length }));
  const maxCount = Math.max(1, ...funnel.map((f) => f.count));
  const bodyRef = useFlip<HTMLTableSectionElement>([sorted.map((a) => a.id + a.status).join()]);
  const now = Date.now();

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Очередь заявок МСБ
        </Typography.Title>
        <p>Заявки из кабинета клиентов появляются здесь сразу. Сначала — те, что ждут решения аналитика.</p>
      </div>
      <div className="grid-3 kpi-grid" style={{ marginBottom: 20 }}>
        {kpis.map((k) => (
          <div key={k.label} className="card">
            <div className="label">{k.label}</div>
            <div className="kpi">{k.value === null ? '—' : <AnimatedNumber value={k.value} format={(n) => `${Math.round(n)}${k.suffix ?? ''}`} />}</div>
          </div>
        ))}
      </div>
      <div className="card bo-funnel">
        <div className="row between">
          <h3>Конвейер сейчас</h3>
          <span className="live-dot">обновляется в реальном времени</span>
        </div>
        <div className="bo-funnel-grid">
          {funnel.map(({ stage, count }) => (
            <div key={stage.key} className={`bo-stage ${count ? 'busy' : ''}`}>
              <div className="bo-bar">
                <span style={{ height: `${(count / maxCount) * 100}%` }} />
              </div>
              <b>{count}</b>
              <span>{stage.title}</span>
            </div>
          ))}
        </div>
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
          <tbody ref={bodyRef}>
            {sorted.map((a) => {
              const open = () => navigate(`/backoffice/${a.id}`);
              return (
                <tr
                  key={a.id}
                  data-flip-key={a.id}
                  className={`clickable ${now - a.updatedAt < 8000 ? 'fresh' : ''}`}
                  tabIndex={0}
                  aria-label={`Заявка ${a.number}, ${a.companyName || 'ИНН ' + a.companyInn}`}
                  onClick={open}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' || e.key === ' ') {
                      e.preventDefault();
                      open();
                    }
                  }}
                >
                  <td>
                    {a.number}
                    {a.pipelineIssue && <span className="chip tone-attention small">задержка</span>}
                  </td>
                  <td>
                    <span className="bo-client">
                      <CompanyIcon personaId={demoByInn(a.companyInn)?.id ?? ''} />
                      <span>
                        {a.companyName || demoByInn(a.companyInn)?.shortName || 'Данные ещё собираются'}
                        <span className="small muted">ИНН {a.companyInn}</span>
                      </span>
                    </span>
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
