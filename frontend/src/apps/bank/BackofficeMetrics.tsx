import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { Link, useOutletContext } from 'react-router-dom';
import { api, type AgentStatsDto, type DecisionTimingDto, type PilotMetricsDto } from '../../shared/api/client';
import { AnimatedNumber } from '../../shared/ui/Motion';
import { StatusBadge } from '../../shared/ui/StatusBadge';
import { formatPercent, formatRubShort, formatTime } from '../../shared/domain/money';
import { formatMoney } from '../../shared/domain/loans';
import type { BankOutletContext } from './bankContext';
import { PageLoader } from '../../shared/ui/Loading';

/** 8 с · 12 мин · 3 ч 20 мин */
function formatDuration(seconds: number | undefined): string {
  if (seconds === undefined) return '—';
  if (seconds < 60) return `${Math.round(seconds)} с`;
  if (seconds < 3600) return `${Math.round(seconds / 60)} мин`;
  const h = Math.floor(seconds / 3600);
  const m = Math.round((seconds % 3600) / 60);
  return m ? `${h} ч ${m} мин` : `${h} ч`;
}

const share = (v: number | undefined) => (v === undefined ? '—' : formatPercent(v));

function Timing({ title, t }: { title: string; t: DecisionTimingDto }) {
  return (
    <tr>
      <td>{title}</td>
      <td className="num">{t.count}</td>
      <td className="num">{formatDuration(t.medianSeconds)}</td>
      <td className="num">{formatDuration(t.p90Seconds)}</td>
    </tr>
  );
}

function AgentRow({ a }: { a: AgentStatsDto }) {
  return (
    <tr>
      <th scope="row">
        {a.agent}
        {a.organization && <div className="small muted">{a.organization}</div>}
      </th>
      <td className="num">{a.sent}</td>
      <td className="num">
        {a.confirmed} <span className="muted">· {share(a.conversion)}</span>
      </td>
      <td className="num">
        {a.returned} <span className="muted">· {share(a.returnRate)}</span>
      </td>
      <td className="num">{formatDuration(a.toConfirm.medianSeconds)}</td>
      <td className="num">
        {a.rejected} <span className="muted">· {share(a.rejectionRate)}</span>
      </td>
      <td className="num">
        {a.disbursed}
        {a.disbursed > 0 && <span className="muted"> · {formatRubShort(a.disbursedVolume)}</span>}
      </td>
      <td className="num">{formatMoney(a.commission)}</td>
    </tr>
  );
}

const PSI_LEVEL: Record<PilotMetricsDto['model']['level'], { title: string; tone: string }> = {
  NO_DATA: { title: 'Нет данных', tone: '' },
  INSUFFICIENT_DATA: { title: 'Мало данных', tone: '' },
  STABLE: { title: 'Стабильно', tone: 'ok' },
  WATCH: { title: 'Наблюдать', tone: 'warn' },
  REVIEW: { title: 'Пересмотреть модель', tone: 'bad' },
};

const STEPS = [
  { key: 'shown', title: 'Показ' },
  { key: 'clicked', title: 'Клик' },
  { key: 'started', title: 'Начали' },
  { key: 'applications', title: 'Заявка' },
  { key: 'decided', title: 'Решение' },
  { key: 'approved', title: 'Одобрено' },
  { key: 'disbursed', title: 'Выдано' },
] as const;

export function BackofficeMetrics() {
  const { bank } = useOutletContext<BankOutletContext>();
  const [m, setM] = useState<PilotMetricsDto | null>(null);
  const [error, setError] = useState<string | null>(null);

  // Цифры живые: конвейер и лента пишут данные, экран перечитывает их раз в 10 секунд
  useEffect(() => {
    let alive = true;
    let timer: number;
    const load = () =>
      api
        .metrics()
        .then((data) => {
          if (!alive) return;
          setM(data);
          setError(null);
        })
        .catch((e: Error) => alive && setError(e.message))
        .finally(() => {
          if (alive) timer = window.setTimeout(load, 10_000);
        });
    void load();
    return () => {
      alive = false;
      window.clearTimeout(timer);
    };
  }, []);

  if (!m)
    return error ? (
      <main className="page">
        <div className="card muted" role="status">
          {error}
        </div>
      </main>
    ) : (
      <PageLoader title="Считаем метрики пилота…" />
    );

  const d = m.decisions;
  const attention = m.attention.manualReview + m.attention.needInfo + m.attention.stuck;
  const kpis = [
    { label: 'Заявок в пилоте', value: String(m.applications), note: `решено ${d.decided}` },
    { label: 'Решено без человека', value: share(d.autoShare), note: `${d.auto} из ${m.applications} поданных` },
    { label: 'Ручной разбор', value: share(d.manualShareOfSubmitted), note: `${d.manualReviewed} из ${m.applications} поданных` },
    { label: 'Время до решения', value: formatDuration(d.time.medianSeconds), note: `медиана · p90 ${formatDuration(d.time.p90Seconds)}` },
    { label: 'Уровень одобрения', value: share(d.approvalRate), note: `одобрено ${d.approved}, контроферт ${d.counterOffers}` },
    { label: 'Требуют внимания', value: String(attention), note: `аналитик ${m.attention.manualReview} · клиент ${m.attention.needInfo} · конвейер ${m.attention.stuck}` },
  ];
  const maxReason = Math.max(1, ...m.rejectionReasons.map((r) => r.count));
  const cg = m.controlGroup;
  const od = m.money.overdraft;

  return (
    <main className="page">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">
          Метрики пилота
        </Typography.Title>
        <p>
          Все цифры — из заявок конвейера и событий ленты, обновляются каждые 10 секунд. Показы и клики — уникальные за день по компании и карточке. Обновлено в {formatTime(Date.parse(m.generatedAt))}.
        </p>
      </div>

      <div className="bo-kpis">
        {kpis.map((k) => (
          <div key={k.label} className="card">
            <div className="label">{k.label}</div>
            <div className="kpi">{k.value}</div>
            <div className="small muted">{k.note}</div>
          </div>
        ))}
      </div>

      <section className="card" aria-labelledby="tranche-metrics-title" style={{ marginTop: 20 }}>
        <h3 id="tranche-metrics-title">Советы по траншам</h3>
        <p>Показано на экранах клиента и агента: {m.trancheAdvice.shown}.</p>
        <p>В поданных заявках: приняли — {m.trancheAdvice.applied}, изменили — {m.trancheAdvice.changed}, отклонили — {m.trancheAdvice.declined}.</p>
        <p>Средняя расчётная выгода в заявках с советом: {m.trancheAdvice.averageBenefit == null ? 'нет данных' : formatRubShort(m.trancheAdvice.averageBenefit)}.</p>
        {m.trancheAdvice.declineReasons.length > 0 && <>
          <h4>Причины отклонения совета</h4>
          <ul>{m.trancheAdvice.declineReasons.map(r => <li key={r.reason}>{r.reason} — {r.count}</li>)}</ul>
        </>}
      </section>

      <section className="card" aria-labelledby="funnel-title" style={{ marginTop: 20 }}>
        <h3 id="funnel-title">Воронка по каналам</h3>
        <p className="small muted" style={{ margin: '4px 0 12px' }}>
          Показ и клик есть у радара — карточки в ленте. «Начали» — открыли форму заявки (одна компания — одно начало за день); «Начал → отправил» —
          какая доля начавших отправила заявку в тот же день.
        </p>
        <div className="table-scroll" tabIndex={0} role="region" aria-label="Воронка по каналам">
          <table className="table">
            <thead>
              <tr>
                <th>Канал</th>
                {STEPS.map((s) => (
                  <th key={s.key} className="num">
                    {s.title}
                  </th>
                ))}
                <th className="num">Начал → отправил</th>
                <th className="num">Заявка → выдача</th>
              </tr>
            </thead>
            <tbody>
              {m.funnels.map((f) => (
                <tr key={f.source}>
                  <th scope="row">{f.title}</th>
                  {STEPS.map((s) => {
                    const v = f[s.key];
                    return (
                      <td key={s.key} className="num">
                        {v === undefined ? '—' : <AnimatedNumber value={v} format={(n) => String(Math.round(n))} />}
                      </td>
                    );
                  })}
                  <td className="num">{share(f.startToSent)}</td>
                  <td className="num">{f.applications ? formatPercent(f.disbursed / f.applications) : '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>

      <div className="grid-2" style={{ marginTop: 20 }}>
        <section className="card" aria-labelledby="money-title">
          <h3 id="money-title">Деньги</h3>
          <div className="bo-money">
            <div>
              <div className="label">Одобрено</div>
              <div className="kpi">{formatRubShort(m.money.approvedVolume)}</div>
              <div className="small muted">сумма оферт, включая контроферты</div>
            </div>
            <div>
              <div className="label">Выдано</div>
              <div className="kpi">{formatRubShort(m.money.disbursedVolume)}</div>
              <div className="small muted">договор зарегистрирован, деньги на счёте</div>
            </div>
          </div>
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Средняя ставка по каналам">
            <table className="table">
              <thead>
                <tr>
                  <th>Канал</th>
                  <th className="num">Одобрено</th>
                  <th className="num">Средняя ставка</th>
                </tr>
              </thead>
              <tbody>
                {m.money.rates.map((r) => (
                  <tr key={r.source}>
                    <th scope="row">{r.title}</th>
                    <td className="num">{r.approved}</td>
                    <td className="num">{r.averageRate === undefined ? '—' : formatPercent(r.averageRate)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <p className="small muted" style={{ margin: '10px 0 0' }}>
            Ставка — средняя по сумме одобренных оферт. Загрузка лимитов овердрафта:{' '}
            {od.limits === 0
              ? 'выданных лимитов пока нет.'
              : `выдано лимитов: ${od.limits} на ${formatRubShort(od.limitVolume)}; по прогнозу остатка в минусе ${share(od.daysInMinusShare)} дней, лимит в среднем занят на ${share(od.averageUsage)}.`}
          </p>
        </section>

        <section className="card" aria-labelledby="control-title">
          <div className="row between">
            <h3 id="control-title">Контрольная группа радара</h3>
            <span className="small muted">холдаут {cg.holdoutPercent}% по хэшу ИНН</span>
          </div>
          <p className="small muted" style={{ margin: '4px 0 12px' }}>
            Компании контрольной группы не видят карточку радара. Если они берут овердрафт сами почти так же часто, радар не добавляет выдач, а лишь
            переносит их.
          </p>
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Контрольная группа радара">
            <table className="table">
              <thead>
                <tr>
                  <th>Группа</th>
                  <th className="num">Компаний</th>
                  <th className="num">Взяли овердрафт</th>
                  <th className="num">Доля</th>
                </tr>
              </thead>
              <tbody>
                <tr>
                  <th scope="row">Видели карточку</th>
                  <td className="num">{cg.shownCompanies}</td>
                  <td className="num">{cg.shownTook}</td>
                  <td className="num">{share(cg.shownRate)}</td>
                </tr>
                <tr>
                  <th scope="row">Контрольная группа</th>
                  <td className="num">{cg.holdoutCompanies}</td>
                  <td className="num">{cg.holdoutTook}</td>
                  <td className="num">{share(cg.holdoutRate)}</td>
                </tr>
              </tbody>
            </table>
          </div>
          <div className="label" style={{ marginTop: 12 }}>
            Дополнительность
          </div>
          <div className="kpi">{cg.uplift === undefined ? '—' : `${cg.uplift >= 0 ? '+' : '−'}${Math.abs(cg.uplift * 100).toLocaleString('ru-RU', { maximumFractionDigits: 1 })} п. п.`}</div>
          <p className="small muted" style={{ margin: '4px 0 0' }}>
            {cg.uplift === undefined
              ? 'Появится, когда в обеих группах будут компании с разрывом.'
              : 'Разница долей «видели карточку» и «контрольная группа». На малых группах — ориентир, а не вывод.'}
          </p>
        </section>
      </div>

      <div className="grid-2" style={{ marginTop: 20 }}>
        <section className="card" aria-labelledby="feed-title">
          <div className="row between">
            <h3 id="feed-title">Лента</h3>
            <span className="small muted">
              показов {m.feed.shown} · кликов {m.feed.clicked} · CTR {share(m.feed.clickRate)} · скрыто {m.feed.dismissed} · заявок из карточек {m.feed.applications}
            </span>
          </div>
          {m.feed.cards.length === 0 ? (
            <p className="small muted">Событий ленты пока нет — откройте кабинет клиента.</p>
          ) : (
            <div className="table-scroll" tabIndex={0} role="region" aria-label="События ленты по карточкам">
              <table className="table">
                <thead>
                  <tr>
                    <th>Карточка</th>
                    <th className="num">Показ</th>
                    <th className="num">Клик</th>
                    <th className="num">Скрыли</th>
                    <th className="num">Заявки</th>
                  </tr>
                </thead>
                <tbody>
                  {m.feed.cards.map((c) => (
                    <tr key={c.cardId}>
                      <td>{c.title}</td>
                      <td className="num">{c.shown}</td>
                      <td className="num">{c.clicked}</td>
                      <td className="num">{c.dismissed}</td>
                      <td className="num">{c.applications}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>

        <div className="stack">
          <section className="card" aria-labelledby="time-title">
            <h3 id="time-title">Время до решения</h3>
            <div className="table-scroll" tabIndex={0} role="region" aria-label="Время до решения">
              <table className="table">
                <thead>
                  <tr>
                    <th>Кто решил</th>
                    <th className="num">Заявок</th>
                    <th className="num">Медиана</th>
                    <th className="num">p90</th>
                  </tr>
                </thead>
                <tbody>
                  <Timing title="Движок (без человека)" t={d.autoTime} />
                  <Timing title="Аналитик" t={d.manualTime} />
                  <Timing title="Все" t={d.time} />
                </tbody>
              </table>
            </div>
          </section>

          <section className="card" aria-labelledby="psi-title">
            <div className="row between">
              <h3 id="psi-title">Стабильность модели (PSI)</h3>
              <span className={`bo-psi ${PSI_LEVEL[m.model.level].tone}`}>{PSI_LEVEL[m.model.level].title}</span>
            </div>
            {/* Меньше 30 заявок: светофора нет, число — мелко и как ориентир, чтобы его не читали как дрейф */}
            {m.model.level === 'INSUFFICIENT_DATA' ? (
              <p style={{ margin: '8px 0 0' }}>
                Заявок со скорингом {m.model.scored} из 30 нужных для вывода.
                {m.model.psi !== undefined && (
                  <span className="small muted"> PSI ≈ {m.model.psi.toLocaleString('ru-RU', { maximumFractionDigits: 2 })} — ориентир, не сигнал.</span>
                )}
              </p>
            ) : (
              <div className="kpi">{m.model.psi === undefined ? '—' : m.model.psi.toLocaleString('ru-RU', { maximumFractionDigits: 3 })}</div>
            )}
            <p className="small muted" style={{ margin: '4px 0 0' }}>
              Баллы {m.model.scored} заявок со скорингом за {m.model.windowDays} дней против обучающей выборки, модель {m.model.modelVersion}. Меньше 0,1 — стабильно,
              0,1–0,25 — наблюдать, больше 0,25 — пересмотреть модель. Пустые корзины сглажены, поэтому малая выборка не даёт ложный красный сигнал.
            </p>
          </section>

          <section className="card" aria-labelledby="reasons-title">
            <h3 id="reasons-title">Отказы по причинам</h3>
            {m.rejectionReasons.length === 0 ? (
              <p className="small muted">Отказов пока нет.</p>
            ) : (
              <ul className="bo-reasons">
                {m.rejectionReasons.map((r) => (
                  <li key={r.reason}>
                    <span>{r.reason}</span>
                    <span className="bo-reason-bar" aria-hidden="true">
                      <span style={{ width: `${(r.count / maxReason) * 100}%` }} />
                    </span>
                    <b>{r.count}</b>
                  </li>
                ))}
              </ul>
            )}
          </section>
        </div>
      </div>

      <section className="card" aria-labelledby="agents-title" style={{ marginTop: 20 }}>
        <h3 id="agents-title">Агентский канал</h3>
        <p className="small muted" style={{ margin: '4px 0 12px' }}>
          Заявки, которые агент отправил клиенту. Время — от первой отправки до подтверждения, с доработками. Отказы — доля от решений банка. Вознаграждение
          — по агентскому договору: 0,5% от выдачи, не больше 150 тыс. ₽; договоры и акты — в разделе <Link to="/backoffice/agents">«Агенты»</Link>.
        </p>
        {m.agentChannel.agents.length === 0 ? (
          <p className="small muted">Агенты ещё не отправляли заявок клиентам.</p>
        ) : (
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Показатели агентов">
            <table className="table">
              <thead>
                <tr>
                  <th>Агент</th>
                  <th className="num">Отправил</th>
                  <th className="num">Подтвердили</th>
                  <th className="num">Вернули</th>
                  <th className="num">До подтверждения</th>
                  <th className="num">Отказы банка</th>
                  <th className="num">Выдано</th>
                  <th className="num">Вознаграждение</th>
                </tr>
              </thead>
              <tbody>
                {m.agentChannel.agents.map((a) => (
                  <AgentRow key={a.agentId} a={a} />
                ))}
                {m.agentChannel.agents.length > 1 && <AgentRow a={m.agentChannel.total} />}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="card" aria-labelledby="attention-title" style={{ marginTop: 20 }}>
        <h3 id="attention-title">Требуют внимания</h3>
        <p className="small muted" style={{ margin: '4px 0 12px' }}>
          Ждут аналитика или документы клиента, или стоят в автоматическом шаге конвейера дольше 5 минут (повторы источников, dead letter).
        </p>
        {m.attention.items.length === 0 ? (
          <p className="small muted">Все заявки движутся.</p>
        ) : (
          <div className="table-scroll" tabIndex={0} role="region" aria-label="Заявки, требующие внимания">
            <table className="table">
              <thead>
                <tr>
                  <th>Заявка</th>
                  <th>Статус</th>
                  <th>Почему</th>
                  <th className="num">В статусе</th>
                </tr>
              </thead>
              <tbody>
                {m.attention.items.map((i) => (
                  <tr key={i.id}>
                    <td>{bank.isUnderwriter ? <Link to={`/backoffice/${i.id}`}>{i.number}</Link> : i.number}</td>
                    <td>
                      <StatusBadge status={i.status} />
                    </td>
                    <td>{i.why}</td>
                    <td className="num">{formatDuration(i.minutesInStatus * 60)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </main>
  );
}
