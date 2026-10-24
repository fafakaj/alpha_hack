import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { api, type AiPoints, type UnderwriterTerms } from '../api/client';
import { DecisionPassport } from '../components/DecisionPassport';
import { StatusBadge } from '../components/StatusBadge';
import { annuityPayment, formatPercent, formatRub, formatRubShort, formatTime } from '../domain/money';
import { personaById } from '../domain/personas';
import { productById } from '../domain/products';
import { STATUS_LABEL } from '../domain/status';
import type { LoanApplication } from '../domain/types';
import { useStore } from '../state/store';

/** Сводка для аналитика: локальная LLM по снимку данных (или правила). Решение остаётся за человеком */
function Copilot({ applicationId, version }: { applicationId: string; version: number }) {
  const [data, setData] = useState<AiPoints | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    let alive = true;
    setData(null);
    api
      .copilot(applicationId)
      .then((r) => alive && setData(r))
      .catch((e: Error) => alive && setError(e.message));
    return () => {
      alive = false;
    };
  }, [applicationId, version]);
  return (
    <div className="copilot">
      <div className="row between">
        <b>✦ Сводка для аналитика</b>
        <span className="ai-mode llm-tag">{data ? (data.mode === 'llm' ? `ИИ · ${data.model}` : 'по правилам') : 'готовим…'}</span>
      </div>
      {error && <p className="small">{error}</p>}
      {!data && !error && (
        <div className="skeleton-lines">
          <span />
          <span />
          <span />
        </div>
      )}
      {data && (
        <ul>
          {data.points.map((s) => (
            <li key={s}>{s}</li>
          ))}
        </ul>
      )}
      <p className="small muted" style={{ margin: '8px 0 0' }}>
        Модель видит только факты заявки и не принимает решение.
      </p>
    </div>
  );
}

/** Контроферта с условиями аналитика: по умолчанию — 70% запроса в пределах лимита модели */
function CounterOfferForm({ app, onSubmit }: { app: LoanApplication; onSubmit: (terms: UnderwriterTerms) => void }) {
  const product = productById(app.productId);
  const d = app.decision;
  const [open, setOpen] = useState(false);
  const [amount, setAmount] = useState(() => Math.max(product.minAmount, Math.min(d?.limit ?? app.amount, Math.floor((app.amount * 0.7) / 100_000) * 100_000)));
  const [term, setTerm] = useState(app.termMonths);
  const [ratePct, setRatePct] = useState(() => +((d?.offer?.rate ?? product.baseRate) * 100).toFixed(1));
  if (!open) {
    return (
      <Button view="secondary" size={48} block onClick={() => setOpen(true)}>
        Предложить другие условия…
      </Button>
    );
  }
  const payment = annuityPayment(amount, ratePct / 100, term);
  return (
    <div className="uw-terms">
      <label>
        <span>Сумма, ₽</span>
        <input type="number" step={100_000} min={product.minAmount} max={app.amount} value={amount} onChange={(e) => setAmount(+e.target.value)} />
      </label>
      <label>
        <span>Срок, мес.</span>
        <input type="number" min={product.minTerm} max={product.maxTerm} value={term} onChange={(e) => setTerm(+e.target.value)} />
      </label>
      <label>
        <span>Ставка, %</span>
        <input type="number" step={0.5} value={ratePct} onChange={(e) => setRatePct(+e.target.value)} />
      </label>
      <div className="uw-preview">
        Платёж <b>{formatRub(Math.round(payment))}</b> в месяц · лимит модели {d ? formatRubShort(d.limit) : '—'}
        {d && amount > d.limit && <span className="uw-warn"> · выше лимита модели — под вашу ответственность</span>}
      </div>
      <Button view="secondary" size={48} block onClick={() => onSubmit({ amount, termMonths: term, rate: +(ratePct / 100).toFixed(4) })}>
        Отправить контроферту {formatRubShort(amount)} на {term} мес.
      </Button>
    </div>
  );
}

export function BackofficeCard() {
  const { id } = useParams();
  const store = useStore();
  const [comment, setComment] = useState('');
  const app = store.applications.find((a) => a.id === id);
  const persona = app ? personaById(app.personaId) : null;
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
            {app.number} · {c.name}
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
          <Copilot applicationId={app.id} version={app.events.length} />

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
                <textarea className="uw-comment" placeholder="Комментарий (виден в истории заявки)" value={comment} onChange={(e) => setComment(e.target.value)} />
                <div className="stack" style={{ gap: 8, marginTop: 12 }}>
                  <Button view="primary" size={48} block onClick={() => void store.underwriterDecide(app.id, 'APPROVED', comment).catch(() => undefined)}>
                    Одобрить запрошенную сумму
                  </Button>
                  <CounterOfferForm app={app} onSubmit={(terms) => void store.underwriterDecide(app.id, 'COUNTER_OFFER', comment, terms).catch(() => undefined)} />
                  <Button view="secondary" size={48} block onClick={() => void store.underwriterDecide(app.id, 'NEED_INFO', comment || 'Нужны дополнительные документы').catch(() => undefined)}>
                    Запросить документы
                  </Button>
                  <Button view="outlined" size={48} block onClick={() => void store.underwriterDecide(app.id, 'REJECTED', comment).catch(() => undefined)}>
                    Отказать
                  </Button>
                </div>
                <p className="small muted" style={{ marginBottom: 0 }}>
                  Сервер проверяет условия по политике продукта: сумма не выше запроса и не ниже минимума, срок в пределах продукта, ставка в коридоре.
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
