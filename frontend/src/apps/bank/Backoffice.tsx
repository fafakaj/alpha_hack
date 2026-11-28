import { useState } from 'react';
import { Tab, Tabs } from '@alfalab/core-components/tabs';
import { Typography } from '@alfalab/core-components/typography';
import { Link, useNavigate } from 'react-router-dom';
import { AnimatedNumber, useFlip } from '../../shared/ui/Motion';
import { StatusBadge } from '../../shared/ui/StatusBadge';
import { formatPercent, formatRubShort, formatTime } from '../../shared/domain/money';
import { personaById } from '../../shared/domain/personas';
import { productById } from '../../shared/domain/products';
import { NOT_SENT, STATUS_LABEL, TRACKER_STAGES, isFinalStatus, stageOf } from '../../shared/domain/status';
import type { AppStatus, LoanApplication } from '../../shared/domain/types';

import { useStore } from '../../shared/state/store';
import { CompanyIcon } from '../../shared/ui/Glyph';

const DECIDED: AppStatus[] = ['APPROVED', 'COUNTER_OFFER', 'REJECTED'];

const COMPLETED_STATUSES = ['REJECTED', 'CANCELLED', 'DISBURSED'] as const;

export function Backoffice() {
  const { applications } = useStore();
  const [selectedStatus, setSelectedStatus] = useState<string | null>(null);
  // Как на сервере: сначала задержанные конвейером, потом ждущие аналитика
  const sorted = [...applications].sort(
    (a, b) => Number(!!b.delay) - Number(!!a.delay) || Number(b.status === 'MANUAL_REVIEW') - Number(a.status === 'MANUAL_REVIEW') || b.updatedAt - a.updatedAt,
  );
  // Как в метриках пилота: доля от поданных; «без человека» — решение конвейера, и заявка ни разу не была у аналитика
  const submitted = applications.filter((a) => !NOT_SENT.includes(a.status));
  const auto = submitted.filter(
    (a) => a.decision?.decidedBy === 'auto' && a.events.some((e) => DECIDED.includes(e.to)) && !a.events.some((e) => e.to === 'MANUAL_REVIEW'),
  ).length;
  const kpis = [
    { label: 'Всего заявок', value: applications.length },
    { label: 'Ждут аналитика', value: applications.filter((a) => a.status === 'MANUAL_REVIEW').length },
    { label: 'В конвейере', value: applications.filter((a) => ['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING'].includes(a.status)).length },
    { label: 'Решено без человека', value: submitted.length ? Math.round((auto / submitted.length) * 100) : null, suffix: '%' },
  ];
  // Воронка: сколько заявок сейчас на каждом этапе конвейера
  const funnel = TRACKER_STAGES.map((stage, i) => ({ stage, count: applications.filter((a) => stageOf(a) === i).length }));
  const active = sorted.filter((app) => !isFinalStatus(app.status));
  const completed = COMPLETED_STATUSES.map((status) => ({
    status,
    rows: sorted.filter((app) => app.status === status),
  }));
  const selectedTab = selectedStatus ?? completed.find((group) => group.rows.length)?.status ?? COMPLETED_STATUSES[0];
  const maxCount = Math.max(1, ...funnel.map((f) => f.count));

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Очередь заявок МСБ
        </Typography.Title>
        <p>Заявки из кабинета клиентов появляются здесь сразу. Сначала — те, что ждут решения аналитика.</p>
      </div>
      <div className="bo-queue-kpis">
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
      <section className="card table-scroll" aria-labelledby="active-applications">
        <h2 id="active-applications">Активные заявки</h2>
        <QueueList rows={active} emptyText="Активных заявок нет." />
      </section>
      <section className="card table-scroll" aria-labelledby="completed-applications">
        <h2 id="completed-applications">Завершённые заявки</h2>
        <Tabs size="s" scrollable selectedId={selectedTab} onChange={(_, { selectedId }) => setSelectedStatus(String(selectedId))}>
          {completed.map(({ status, rows }) => (
            <Tab key={status} id={status} title={`${STATUS_LABEL[status]} (${rows.length})`}>
              <QueueList rows={rows} emptyText="Заявок с таким статусом нет." />
            </Tab>
          ))}
        </Tabs>
      </section>
    </main>
  );
}

function QueueList({ rows, emptyText }: { rows: LoanApplication[]; emptyText: string }) {
  const navigate = useNavigate();
  const bodyRef = useFlip<HTMLTableSectionElement>([rows.map((a) => a.id + a.status).join()]);
  const now = Date.now();
  if (!rows.length) return <p className="muted">{emptyText}</p>;
  return (
    <>
      <table className="table with-cards">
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
          {rows.map((a) => {
            const p = personaById(a.personaId);
            return (
              <tr key={a.id} data-flip-key={a.id} className={`clickable ${now - a.updatedAt < 8000 ? 'fresh' : ''}`} onClick={() => navigate(`/backoffice/${a.id}`)}>
                {/* Строка кликабельна мышью, а с клавиатуры заявку открывает ссылка в номере */}
                <th scope="row">
                  <Link to={`/backoffice/${a.id}`} onClick={(e) => e.stopPropagation()}>
                    {a.number}
                  </Link>
                </th>
                <td>
                  <span className="bo-client">
                    <CompanyIcon personaId={p.id} />
                    <span>
                      {p.company.name}
                      {a.agent && <small className="small muted">Агент · {a.agent.name} · {a.agent.organization}</small>}
                      {a.source === 'ai_agent' && <small className="small muted">ИИ-ассистент банка · без комиссии агенту</small>}
                      <span className="small muted">ИНН {p.company.inn}</span>
                    </span>
                  </span>
                </td>
                <td>{productById(a.productId).name}</td>
                <td className="num">{formatRubShort(a.amount)}</td>
                <td className="num">{a.decision ? `${a.decision.riskClass} · PD ${formatPercent(a.decision.pd!)}` : '—'}</td>
                <td>
                  <StatusBadge status={a.status} />
                  {a.delay && <span className="bo-stalled">конвейер остановлен</span>}
                </td>
                <td className="small muted">{formatTime(a.updatedAt)}</td>
              </tr>
            );
          })}
        </tbody>
      </table>
      {/* На телефоне — список ссылок: таблица в 7 колонок не помещается, а заявка должна открываться с клавиатуры */}
      <ul className="app-cards">
        {rows.map((a) => (
          <li key={a.id}>
            <Link to={`/backoffice/${a.id}`}>
              <span>
                <b>
                  {a.number} · {personaById(a.personaId).shortName}{a.agent && " · Агент " + a.agent.name}
                </b>
                <span className="small muted">
                  {productById(a.productId).name} · {formatRubShort(a.amount)}
                  {a.decision && ` · ${a.decision.riskClass}, PD ${formatPercent(a.decision.pd!)}`}
                </span>
                {a.delay && <span className="bo-stalled">конвейер остановлен</span>}
              </span>
              <StatusBadge status={a.status} />
            </Link>
          </li>
        ))}
      </ul>
    </>
  );
}
