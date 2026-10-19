import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { useMemo, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { DecisionPassport } from '../components/DecisionPassport';
import { StatusBadge } from '../components/StatusBadge';
import { averageMonthlyTurnover, buildForecast } from '../domain/cashflow';
import { formatPercent, formatRubShort, formatTime } from '../domain/money';
import { personaById } from '../domain/personas';
import { productById } from '../domain/products';
import { STATUS_LABEL } from '../domain/status';
import type { LoanApplication, Persona } from '../domain/types';
import { useStore } from '../state/store';

/** Сводка для аналитика. Сейчас — шаблон по данным заявки; в целевой версии — локальная LLM поверх тех же фактов со ссылками на источники */
function copilotSummary(app: LoanApplication, persona: Persona): string[] {
  const d = app.decision;
  const f = buildForecast(persona);
  const avg = averageMonthlyTurnover(f);
  const lines: string[] = [];
  lines.push(`Запрошено ${formatRubShort(app.amount)} на ${app.termMonths} мес. — это ${(app.amount / avg).toFixed(1)} среднемесячного оборота (${formatRubShort(avg)}).`);
  const debt = persona.bureau.loans.reduce((s, l) => s + l.balance, 0);
  if (debt > 0) lines.push(`Текущий долг ${formatRubShort(debt)} в ${persona.bureau.loans.length} организациях; платежи ${formatRubShort(persona.bureau.loans.reduce((s, l) => s + l.monthlyPayment, 0))}/мес.`);
  if (persona.bureau.overdue30Last12m > 0) lines.push(`⚠ В БКИ ${persona.bureau.overdue30Last12m} просрочка 30+ за 12 мес. — уточнить причину.`);
  if (persona.flags.massAddress) lines.push('⚠ ФНС: адрес массовой регистрации.');
  if (app.collateral) lines.push('Залог заявлен — нужна оценка и проверка обременений (документы приложены).');
  if (d && d.limit < app.amount) lines.push(`Расчётный лимит по нагрузке — ${formatRubShort(d.limit)}; при одобрении полной суммы нагрузка превысит политику.`);
  if (persona.company.revenueLastYear && persona.company.revenuePrevYear) {
    lines.push(`Выручка: ${formatRubShort(persona.company.revenuePrevYear)} → ${formatRubShort(persona.company.revenueLastYear)} (ГИР БО).`);
  }
  return lines;
}

export function BackofficeCard() {
  const { id } = useParams();
  const store = useStore();
  const [comment, setComment] = useState('');
  const app = store.applications.find((a) => a.id === id);
  const persona = app ? personaById(app.personaId) : null;
  const summary = useMemo(() => (app && persona ? copilotSummary(app, persona) : []), [app, persona]);
  if (!app || !persona) {
    return (
      <main className="page">
        <Link to="/backoffice">← К очереди</Link>
      </main>
    );
  }
  const c = persona.company;
  const canDecide = app.status === 'MANUAL_REVIEW';
  const d = app.decision;

  return (
    <main className="page">
      <Link to="/backoffice" className="small muted">
        ← Очередь заявок
      </Link>
      <div className="page-head row between" style={{ marginTop: 8 }}>
        <div>
          <Typography.Title tag="h1" view="medium">
            {app.id} · {c.name}
          </Typography.Title>
          <p>
            {productById(app.productId).name} · {formatRubShort(app.amount)} · {app.termMonths} мес. · {app.purpose}
            {app.collateral && ' · залог'}
            {app.umbrella && ' · поручительство МСП'}
          </p>
        </div>
        <StatusBadge status={app.status} />
      </div>

      <div className="grid-2">
        <div className="stack">
          <div className="copilot">
            <b>Сводка для аналитика</b> <span className="small muted">(шаблон; в целевой версии — локальная LLM, решение не принимает)</span>
            <ul>
              {summary.map((s) => (
                <li key={s}>{s}</li>
              ))}
            </ul>
          </div>

          {d && (
            <div className="card">
              <h3 style={{ marginBottom: 12 }}>Скоринг и политика</h3>
              <DecisionPassport decision={d} showTech />
            </div>
          )}

          <div className="card">
            <h3 style={{ marginBottom: 10 }}>Данные из источников</h3>
            <div className="prefilled small">
              <div>
                <span>ЕГРЮЛ/ЕГРИП</span>
                {persona.flags.status === 'ACTIVE' ? 'Действующая' : 'Ликвидация'} · рег. {new Date(c.registeredAt).toLocaleDateString('ru-RU')}
                <br />
                {c.okved}
              </div>
              <div>
                <span>«Прозрачный бизнес» ФНС</span>
                Массовый адрес: {persona.flags.massAddress ? 'да' : 'нет'} · Налоговый долг: {persona.flags.taxDebt ? 'да' : 'нет'}
              </div>
              <div>
                <span>БКИ</span>
                Текущая просрочка: {persona.bureau.overdueNow ? 'да' : 'нет'} · 30+ за год: {persona.bureau.overdue30Last12m} · запросов за 30 дн.:{' '}
                {persona.bureau.inquiries30d}
              </div>
              <div>
                <span>ГИР БО</span>
                Выручка {c.revenueLastYear ? formatRubShort(c.revenueLastYear) : '—'} (пред. год {c.revenuePrevYear ? formatRubShort(c.revenuePrevYear) : '—'})
              </div>
            </div>
            {persona.bureau.loans.length > 0 && (
              <table className="table small" style={{ marginTop: 12 }}>
                <thead>
                  <tr>
                    <th>Кредитор</th>
                    <th className="num">Остаток</th>
                    <th className="num">Платёж/мес.</th>
                  </tr>
                </thead>
                <tbody>
                  {persona.bureau.loans.map((l) => (
                    <tr key={l.bank}>
                      <td>{l.bank}</td>
                      <td className="num">{formatRubShort(l.balance)}</td>
                      <td className="num">{formatRubShort(l.monthlyPayment)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </div>
        </div>

        <div className="stack">
          <div className="card">
            <h3>Решение аналитика</h3>
            {canDecide ? (
              <>
                <p className="small muted">Автоматическое предложение: {d?.offer ? `${formatRubShort(d.offer.amount)} под ${formatPercent(d.offer.rate)}` : 'нет'}.</p>
                <textarea className="note" placeholder="Комментарий (виден в истории заявки)" value={comment} onChange={(e) => setComment(e.target.value)} />
                <div className="stack" style={{ gap: 8, marginTop: 12 }}>
                  <Button view="primary" size={48} block onClick={() => store.underwriterDecide(app.id, 'APPROVED', comment)}>
                    Одобрить запрошенную сумму
                  </Button>
                  <Button view="secondary" size={48} block onClick={() => store.underwriterDecide(app.id, 'COUNTER_OFFER', comment)}>
                    Предложить меньше: {formatRubShort(Math.min(d?.limit ?? app.amount, app.amount * 0.7))}
                  </Button>
                  <Button view="secondary" size={48} block onClick={() => store.underwriterDecide(app.id, 'NEED_INFO', comment || 'Нужны дополнительные документы')}>
                    Запросить документы
                  </Button>
                  <Button view="outlined" size={48} block onClick={() => store.underwriterDecide(app.id, 'REJECTED', comment)}>
                    Отказать
                  </Button>
                </div>
                <p className="small muted" style={{ marginBottom: 0 }}>
                  В целевой версии: «четыре глаза» для сумм выше порога и запрет решать по своей же заявке.
                </p>
              </>
            ) : (
              <p className="muted">
                Сейчас заявка в статусе «{STATUS_LABEL[app.status]}» — действия аналитика не требуются.
              </p>
            )}
          </div>

          <div className="card events">
            <h3 style={{ fontSize: 16, marginBottom: 8 }}>Аудит</h3>
            <table className="table">
              <tbody>
                {app.events.map((e, i) => (
                  <tr key={i}>
                    <td className="at">{formatTime(e.at)}</td>
                    <td>
                      <b>{STATUS_LABEL[e.to]}</b>
                      {e.note && <div className="muted">{e.note}</div>}
                    </td>
                    <td className="muted">{e.actor}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            {d && <p className="small muted">Политика: {d.policyVersion}</p>}
          </div>
        </div>
      </div>
    </main>
  );
}
