import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { api, type AiText } from '../api/client';
import { Alternatives, DecisionPassport, RiskStats, outcomeTitle } from '../components/DecisionPassport';
import { StatusBadge } from '../components/StatusBadge';
import { formatPercent, formatRub, formatRubShort, formatTime } from '../domain/money';
import { productById } from '../domain/products';
import { STATUS_LABEL, TRACKER_STAGES, stageIndex } from '../domain/status';
import type { LoanApplication, Offer } from '../domain/types';
import { useStore } from '../state/store';

export function ApplicationPage() {
  const { id } = useParams();
  const store = useStore();
  const app = store.applications.find((a) => a.id === id);
  if (!app) {
    return (
      <main className="page">
        <p>
          {store.online === null ? 'Загружаем заявку…' : 'Заявка не найдена.'} <Link to="/app/applications">К списку заявок</Link>
        </p>
      </main>
    );
  }
  const product = productById(app.productId);

  return (
    <main className="page">
      <div className="page-head row between">
        <div>
          <Typography.Title tag="h1" view="medium">
            {product.name} · {formatRubShort(app.amount)}
          </Typography.Title>
          <p>
            Заявка {app.number} · {app.purpose} · {app.termMonths} мес.
          </p>
        </div>
        <StatusBadge status={app.status} />
      </div>

      <div className="grid-2" style={{ gridTemplateColumns: 'minmax(0, 1fr) minmax(0, 1.5fr)' }}>
        <div className="card">
          <h3 style={{ marginBottom: 16 }}>Где сейчас заявка</h3>
          <Tracker app={app} bkiDown={store.bkiDown} />
        </div>
        <div className="stack">
          <ActionPanel app={app} />
          <details className="card events">
            <summary style={{ cursor: 'pointer', fontWeight: 600 }}>История изменений ({app.events.length})</summary>
            <table className="table" style={{ marginTop: 10 }}>
              <tbody>
                {app.events.map((e, i) => (
                  <tr key={i}>
                    <td className="at">{formatTime(e.at)}</td>
                    <td>
                      {e.from ? `${STATUS_LABEL[e.from]} → ` : ''}
                      <b>{STATUS_LABEL[e.to]}</b>
                      {e.note && <div className="muted">{e.note}</div>}
                    </td>
                    <td className="muted">{e.actor}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </details>
        </div>
      </div>
    </main>
  );
}

function Tracker({ app, bkiDown }: { app: LoanApplication; bkiDown: boolean }) {
  const current = stageIndex(app.status);
  const finished = app.status === 'DISBURSED';
  return (
    <ol className="tracker">
      {TRACKER_STAGES.map((s, i) => {
        const done = i < current || finished;
        const isCurrent = i === current && !finished;
        const warn = isCurrent && (app.status === 'NEED_INFO' || app.status === 'COUNTER_OFFER' || (app.status === 'ENRICHMENT' && bkiDown));
        const bad = isCurrent && app.status === 'REJECTED';
        let hint = s.hint;
        if (isCurrent && app.status === 'NEED_INFO') hint = 'Нужна выписка по счёту — загрузите справа';
        if (isCurrent && app.status === 'ENRICHMENT' && bkiDown) hint = `Кредитное бюро не отвечает, повторяем запрос (попытка ${app.enrichmentRetries + 1}). Заявка не потеряется.`;
        if (isCurrent && app.status === 'MANUAL_REVIEW') hint = 'Заявку смотрит кредитный аналитик, обычно до 1 рабочего дня';
        if (isCurrent && ['APPROVED', 'COUNTER_OFFER', 'REJECTED'].includes(app.status)) hint = outcomeTitle(app.status as 'APPROVED');
        const inFlight = isCurrent && ['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING', 'MANUAL_REVIEW', 'SIGNING'].includes(app.status);
        return (
          <li key={s.key} className={`${done ? 'done' : ''} ${isCurrent ? 'current' : ''} ${warn ? 'warn' : ''} ${bad ? 'bad' : ''}`}>
            <span className={`dot ${inFlight ? 'pulse' : ''}`}>{done ? '✓' : bad ? '×' : i + 1}</span>
            <div>
              <div className="t" style={!done && !isCurrent ? { color: 'var(--text-3)' } : undefined}>
                {s.title}
              </div>
              {(isCurrent || done) && <div className="h">{hint}</div>}
            </div>
          </li>
        );
      })}
    </ol>
  );
}

function OfferView({ offer, revolving = false }: { offer: Offer; revolving?: boolean }) {
  if (revolving) {
    return (
      <div className="row" style={{ gap: 28 }}>
        <span>
          <span className="label">Лимит</span>
          <br />
          <b>{formatRub(offer.amount)}</b>
        </span>
        <span>
          <span className="label">Ставка</span>
          <br />
          <b>{formatPercent(offer.rate)}</b>
        </span>
        <span>
          <span className="label">Срок лимита</span>
          <br />
          <b>{offer.termMonths} мес.</b>
        </span>
        <span>
          <span className="label">Погашение</span>
          <br />
          <b>автоматически с поступлений</b>
        </span>
      </div>
    );
  }
  return (
    <div className="row" style={{ gap: 28 }}>
      <span>
        <span className="label">Сумма</span>
        <br />
        <b>{formatRub(offer.amount)}</b>
      </span>
      <span>
        <span className="label">Ставка</span>
        <br />
        <b>{formatPercent(offer.rate)}</b>
      </span>
      <span>
        <span className="label">Срок</span>
        <br />
        <b>{offer.termMonths} мес.</b>
      </span>
      <span>
        <span className="label">Платёж</span>
        <br />
        <b>{formatRub(offer.monthlyPayment)}</b>
      </span>
      <span>
        <span className="label">Переплата</span>
        <br />
        <b>{formatRubShort(offer.overpayment)}</b>
      </span>
    </div>
  );
}

/** Небольшой PDF-файл для демо-загрузки выписки (проходит проверку сигнатуры на бэкенде) */
function demoStatement(): File {
  return new File(['%PDF-1.4\n% демо-выписка за 6 месяцев\n'], 'Выписка_за_6_мес.pdf', { type: 'application/pdf' });
}

/** «Объясните простыми словами»: LLM пересказывает паспорт решения (или шаблон, если модель недоступна) */
function Explain({ applicationId, inn }: { applicationId: string; inn: string }) {
  const [state, setState] = useState<{ loading: boolean; result?: AiText; error?: string }>({ loading: false });
  if (state.result) {
    return (
      <div className="explain">
        <span className="ai-mode llm-tag">{state.result.mode === 'llm' ? `ИИ · ${state.result.model}` : 'по правилам'}</span>
        <p>{state.result.text}</p>
      </div>
    );
  }
  return (
    <button
      className="explain-btn"
      disabled={state.loading}
      onClick={async () => {
        setState({ loading: true });
        try {
          setState({ loading: false, result: await api.explain(inn, applicationId) });
        } catch (e) {
          setState({ loading: false, error: (e as Error).message });
        }
      }}
    >
      ✦ {state.loading ? 'Формулируем объяснение…' : 'Объяснить простыми словами'}
      {state.error && <span className="small"> — {state.error}</span>}
    </button>
  );
}

function ActionPanel({ app }: { app: LoanApplication }) {
  const store = useStore();
  const navigate = useNavigate();
  const d = app.decision;

  if (['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING'].includes(app.status)) {
    return (
      <div className="card">
        <h3>Работаем над заявкой</h3>
        <p className="muted">Ничего делать не нужно — статус обновится сам. Обычно решение по этому продукту приходит {productById(app.productId).decisionTime}.</p>
      </div>
    );
  }

  if (app.status === 'NEED_INFO') {
    return (
      <div className="card">
        <h3>Нужна выписка по расчётному счёту</h3>
        <p className="muted">Вы обслуживаетесь в другом банке, поэтому мы не видим обороты. Загрузите выписку за последние 6 месяцев (PDF или 1С-формат).</p>
        <div className="row" style={{ marginTop: 12 }}>
          <label className="goal" style={{ padding: '10px 14px' }}>
            Выбрать файл
            <input
              type="file"
              accept=".pdf,.txt,.csv"
              hidden
              onChange={(e) => {
                const f = e.target.files?.[0];
                if (f) void store.uploadStatement(app.id, f).catch(() => undefined);
              }}
            />
          </label>
          <Button view="primary" size={48} onClick={() => void store.uploadStatement(app.id, demoStatement()).catch(() => undefined)}>
            Загрузить демо-выписку
          </Button>
        </div>
        <p className="small muted" style={{ marginBottom: 0 }}>
          В целевой версии — импорт оборотов из другого банка по согласию через открытые API.
        </p>
      </div>
    );
  }

  if (app.status === 'MANUAL_REVIEW') {
    return (
      <div className="card">
        <h3>Заявку смотрит кредитный аналитик</h3>
        <p className="muted">Сумма выше лимита автоматического решения, поэтому подключился специалист. Если понадобятся документы — попросим здесь же.</p>
      </div>
    );
  }

  if (d && ['APPROVED', 'COUNTER_OFFER', 'REJECTED'].includes(app.status)) {
    return (
      <>
        <div className={`outcome ${app.status}`}>
          <h3>{outcomeTitle(app.status as 'APPROVED')}</h3>
          {d.offer && (
            <div style={{ marginTop: 10 }}>
              <OfferView offer={d.offer} revolving={app.productId === 'overdraft'} />
            </div>
          )}
          {app.status === 'COUNTER_OFFER' && (
            <p className="small">Вы просили {formatRubShort(app.amount)}. Банк подобрал вариант, при котором поток бизнеса покрывает платежи с запасом.</p>
          )}
          <RiskStats decision={d} />
          {app.status !== 'REJECTED' && (
            <div className="row" style={{ marginTop: 14 }}>
              <Button view="accent" size={48} onClick={() => void store.acceptOffer(app.id).catch(() => undefined)}>
                Принять условия
              </Button>
              <Button view="secondary" size={48} onClick={() => void store.cancel(app.id).catch(() => undefined)}>
                Отказаться
              </Button>
            </div>
          )}
        </div>
        <div className="card">
          <h3 style={{ marginBottom: 12 }}>Паспорт решения</h3>
          <Explain applicationId={app.id} inn={app.companyInn} />
          <DecisionPassport decision={d} />
        </div>
        {app.status === 'COUNTER_OFFER' && d.alternatives.length > 1 && (
          <div className="card">
            <Alternatives
              decision={d}
              onPick={(a) => navigate(`/app/simulator?product=${app.productId}&amount=${a.offer.amount}&term=${a.offer.termMonths}&umbrella=${a.umbrella ? 1 : 0}`)}
            />
            <p className="small muted" style={{ margin: '8px 0 0' }}>
              Другой вариант откроется в симуляторе — оттуда можно подать заявку на него.
            </p>
          </div>
        )}
      </>
    );
  }

  if (app.status === 'OFFER_ACCEPTED' && d?.offer) {
    return (
      <div className="card">
        <h3>Подпишите оферту</h3>
        <OfferView offer={d.offer} revolving={app.productId === 'overdraft'} />
        <p className="small muted">
          Нажимая «Подписать», вы подписываете кредитный договор простой электронной подписью. В прототипе подтверждение кодом отключено; в целевом решении
          — повторное подтверждение (step-up) внутри кабинета, без SMS.
        </p>
        <Button view="accent" size={48} onClick={() => void store.sign(app.id).catch(() => undefined)}>
          Подписать договор
        </Button>
      </div>
    );
  }

  if (app.status === 'SIGNING') {
    return (
      <div className="card">
        <h3>Регистрируем договор</h3>
        <p className="muted">Ещё несколько секунд — и деньги будут на счёте.</p>
      </div>
    );
  }

  if (app.status === 'DISBURSED' && d?.offer && app.productId === 'overdraft') {
    return (
      <div className="card">
        <h3>Овердрафт {formatRubShort(d.offer.amount)} подключён</h3>
        <p className="muted">
          Когда на счёте не хватит денег на платёж, банк доплатит из лимита. Проценты — только за дни в минусе, долг гасится автоматически с
          ближайших поступлений. Прогнозируемый кассовый разрыв закрыт.
        </p>
      </div>
    );
  }

  if (app.status === 'DISBURSED' && d?.offer) {
    return (
      <div className="card">
        <h3>{formatRub(d.offer.amount)} на вашем счёте</h3>
        <p className="muted">Первый платёж — через месяц. Если поступления снизятся, мы предупредим заранее и предложим сдвинуть платёж.</p>
        <Schedule offer={d.offer} />
      </div>
    );
  }

  return (
    <div className="card">
      <h3>{STATUS_LABEL[app.status]}</h3>
    </div>
  );
}

function Schedule({ offer }: { offer: Offer }) {
  const rows: Array<{ n: number; date: Date; payment: number; interest: number; principal: number; rest: number }> = [];
  let rest = offer.amount;
  const r = offer.rate / 12;
  for (let n = 1; n <= offer.termMonths; n++) {
    const interest = rest * r;
    const principal = offer.monthlyPayment - interest;
    rest = Math.max(0, rest - principal);
    const date = new Date();
    date.setMonth(date.getMonth() + n);
    rows.push({ n, date, payment: offer.monthlyPayment, interest, principal, rest });
  }
  const shown = rows.slice(0, 6);
  return (
    <div className="table-scroll">
      <table className="table">
        <thead>
          <tr>
            <th>№</th>
            <th>Дата</th>
            <th className="num">Платёж</th>
            <th className="num">Проценты</th>
            <th className="num">Основной долг</th>
            <th className="num">Остаток</th>
          </tr>
        </thead>
        <tbody>
          {shown.map((row) => (
            <tr key={row.n}>
              <td>{row.n}</td>
              <td>{row.date.toLocaleDateString('ru-RU')}</td>
              <td className="num">{formatRub(row.payment)}</td>
              <td className="num">{formatRub(row.interest)}</td>
              <td className="num">{formatRub(row.principal)}</td>
              <td className="num">{formatRub(row.rest)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {rows.length > shown.length && <p className="small muted">…и ещё {rows.length - shown.length} платежей</p>}
    </div>
  );
}
