import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { api, type FunnelStep, type PilotMetrics } from '../api/client';
import { useStore } from '../state/store';

const pct = (v?: number) => (v === undefined || v === null ? '—' : `${(v * 100).toLocaleString('ru-RU', { maximumFractionDigits: 1 })}%`);

/** Воронка горизонтальными полосами: длина — доля от первого шага, подпись — конверсия из предыдущего */
function Funnel({ title, steps }: { title: string; steps: FunnelStep[] }) {
  const top = Math.max(1, steps[0]?.count ?? 0);
  return (
    <div className="card">
      <h3>{title}</h3>
      <ol className="funnel">
        {steps.map((s) => (
          <li key={s.title}>
            <span className="funnel-title">{s.title}</span>
            <span className="funnel-bar" aria-hidden="true">
              <span style={{ width: `${Math.max(2, (s.count / top) * 100)}%` }} />
            </span>
            <b>{s.count}</b>
            <span className="small muted funnel-conv">{s.conversionFromPrevious === undefined || s.conversionFromPrevious === null ? '' : `${pct(s.conversionFromPrevious)} из предыдущего`}</span>
          </li>
        ))}
      </ol>
    </div>
  );
}

/**
 * Метрики пилота для банка: воронка радара по журналу ленты (показ → клик → заявка → одобрение → выдача),
 * доля решений без человека, время до решения, мониторинг модели (PSI против обучения). Цели — из бизнес-модели.
 */
export function Metrics() {
  const { applications } = useStore();
  const [days, setDays] = useState(30);
  const [data, setData] = useState<PilotMetrics | null>(null);
  const [error, setError] = useState<string | null>(null);
  const key = applications.map((a) => a.id + a.status).join();
  useEffect(() => {
    api
      .metrics(days)
      .then((m) => {
        setData(m);
        setError(null);
      })
      .catch((e: Error) => setError(e.message));
  }, [days, key]);

  return (
    <main className="page">
      <div className="page-head row between">
        <div>
          <Typography.Title tag="h1" view="medium">
            Метрики пилота
          </Typography.Title>
          <p>По данным конвейера и журналу показов ленты. Так банк решает, масштабировать ли радар после пилота.</p>
        </div>
        <label className="period">
          <span className="small muted">Период</span>
          <select value={days} onChange={(e) => setDays(Number(e.target.value))} aria-label="Период метрик">
            <option value={7}>7 дней</option>
            <option value={30}>30 дней</option>
            <option value={90}>90 дней</option>
          </select>
        </label>
      </div>
      {error && <div className="card">{error}</div>}
      {data && (
        <div className="stack">
          <div className="card">
            <h3>Цели пилота</h3>
            <table className="table">
              <thead>
                <tr>
                  <th>Метрика</th>
                  <th>Цель</th>
                  <th>Сейчас</th>
                  <th>Статус</th>
                </tr>
              </thead>
              <tbody>
                {data.targets.map((t) => (
                  <tr key={t.metric}>
                    <td>{t.metric}</td>
                    <td>{t.target}</td>
                    <td>{t.actual}</td>
                    <td>
                      <span className={`chip ${t.met === true ? 'tone-positive' : t.met === false ? 'tone-negative' : ''}`}>
                        {t.met === true ? 'достигнута' : t.met === false ? 'не достигнута' : 'нет данных'}
                      </span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="grid-2 metrics-grid">
            <Funnel title="Воронка радара" steps={data.radarFunnel} />
            <Funnel title="Все заявки" steps={data.applicationFunnel} />
          </div>
          <div className="grid-3 kpi-grid">
            <div className="card">
              <div className="label">Решено без человека</div>
              <div className="kpi">{pct(data.autoDecisionShare)}</div>
            </div>
            <div className="card">
              <div className="label">Одобрено (с контрофертой)</div>
              <div className="kpi">{pct(data.approvalRate)}</div>
            </div>
            <div className="card">
              <div className="label">Медиана до решения</div>
              <div className="kpi">{data.pipeline.medianMinutesToDecision ?? '—'} мин</div>
            </div>
            <div className="card">
              <div className="label">В конвейере / требуют внимания</div>
              <div className="kpi">
                {data.pipeline.inPipeline} / {data.pipeline.needAttention}
              </div>
            </div>
          </div>
          <div className="card">
            <h3>Модель и политика</h3>
            <p className="small">
              {data.model.modelVersion} · {data.model.policyVersion}. Оценено заявок: {data.model.scoredApplications}. PSI баллов против обучения:{' '}
              <b>{data.model.psi.toLocaleString('ru-RU')}</b> — {data.model.psiStatus}. Средняя PD одобренных: {pct(data.model.averageApprovedPd)}.
            </p>
            <p className="small muted" style={{ marginBottom: 0 }}>
              Грейды: {Object.entries(data.model.grades).map(([g, n]) => `${g} — ${n}`).join(', ') || 'нет решений'}. Источники заявок:{' '}
              {Object.entries(data.bySource).map(([s, n]) => `${s === 'RADAR' ? 'радар' : s === 'SIMULATOR' ? 'калькулятор' : 'вручную'} — ${n}`).join(', ') || '—'}.
            </p>
          </div>
        </div>
      )}
    </main>
  );
}
