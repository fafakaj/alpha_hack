import { Button } from '@alfalab/core-components/button';
import { Checkbox } from '@alfalab/core-components/checkbox';
import { Typography } from '@alfalab/core-components/typography';
import { useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { api, type AiText } from '../api/client';
import { Alternatives, DecisionPassport, RiskStats, outcomeTitle } from '../components/DecisionPassport';
import { LiveTracker } from '../components/LiveTracker';
import { StatusBadge } from '../components/StatusBadge';
import { formatPercent, formatRub, formatRubShort, formatTime } from '../domain/money';
import { productById } from '../domain/products';
import { STATUS_LABEL } from '../domain/status';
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

      <div className="app-layout">
        <div className="card">
          <h3 style={{ marginBottom: 16 }}>Где сейчас заявка</h3>
          <LiveTracker app={app} bkiDown={store.bkiDown} />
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

function OfferView({ offer, revolving = false }: { offer: Offer; revolving?: boolean }) {
  if (revolving || offer.revolving) {
    const daily = offer.dailyInterest ?? (offer.amount * offer.rate) / 365;
    return (
      <>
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
      <p className="small" style={{ margin: '10px 0 0' }}>
        Графика платежей нет: проценты — только за дни, когда остаток ниже нуля. День на весь лимит — <b>{formatRub(daily)}</b>, 10 дней —{' '}
        <b>{formatRub(daily * 10)}</b>. Раз в 60 дней остаток должен хотя бы на день вернуться в ноль.
      </p>
      </>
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

/** Демо: выписка компании из «другого банка» в формате 1С (её выгружает mock-external по профилю счёта) */
async function demoStatement(inn: string): Promise<File> {
  const text = await api.demoStatement(inn);
  return new File([text], 'Выписка_1С_6_мес.txt', { type: 'text/plain' });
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
      {state.loading ? 'Формулируем объяснение…' : 'Объяснить простыми словами'}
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
        <h3>{app.pipelineIssue ? 'Проверка задерживается' : 'Работаем над заявкой'}</h3>
        {app.pipelineIssue ? (
          <p className="muted">
            Один из внешних источников отвечает дольше обычного. Ничего делать не нужно: мы продолжаем попытки, а дежурный аналитик уже знает о задержке.
            Сообщим в ленте, как только продолжим.
          </p>
        ) : (
          <p className="muted">Ничего делать не нужно — статус обновится сам. Обычно решение по этому продукту приходит {productById(app.productId).decisionTime}.</p>
        )}
      </div>
    );
  }

  if (app.status === 'NEED_INFO') {
    return (
      <div className="card">
        <h3>Нужна выписка по расчётному счёту</h3>
        <p className="muted">
          Вы обслуживаетесь в другом банке, поэтому мы не видим обороты. Выгрузите выписку за последние 6 месяцев из интернет-банка в формате 1С (файл TXT)
          или CSV — мы разберём поступления и регулярные платежи и посчитаем, какой платёж бизнесу по силам.
        </p>
        {app.documents.length > 0 && (
          <p className="small">
            Загружено: {app.documents.map((doc) => doc.name).join(', ')}. {app.statementMonths ? '' : 'Обороты из PDF не разобрать — нужна выгрузка 1С или CSV.'}
          </p>
        )}
        <div className="row" style={{ marginTop: 12 }}>
          <label className="file-btn">
            Выбрать файл
            <input
              type="file"
              accept=".txt,.csv,.pdf"
              className="visually-hidden"
              onChange={(e) => {
                const f = e.target.files?.[0];
                if (f) void store.uploadStatement(app.id, f).catch(() => undefined);
              }}
            />
          </label>
          <Button view="accent" size={48} onClick={() => void demoStatement(app.companyInn).then((f) => store.uploadStatement(app.id, f)).catch(() => undefined)}>
            Загрузить демо-выписку
          </Button>
        </div>
        <p className="small muted" style={{ marginBottom: 0 }}>
          В целевой версии — импорт оборотов из другого банка по согласию через открытые API (Open Banking).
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
            <p className="small">
              Вы просили {formatRubShort(app.amount)}
              {d.requested ? ` на ${d.requested.termMonths} мес. — на такие платежи поток бизнеса покрывает только ×${d.requested.dscr.toLocaleString('ru-RU')}` : ''}. Банк
              подобрал вариант, при котором денег на платежи хватает с запасом.
            </p>
          )}
          {app.statementMonths && <p className="small">Обороты посчитаны по вашей выписке за {app.statementMonths} мес.</p>}
          {d.conditions.map((c) => (
            <p key={c} className="small condition">
              {c}
            </p>
          ))}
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
              Другой вариант откроется в калькуляторе — оттуда можно подать заявку на него.
            </p>
          </div>
        )}
      </>
    );
  }

  if (app.status === 'OFFER_ACCEPTED' && d?.offer) {
    return <SignOffer app={app} offer={d.offer} />;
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

/** Подписание: клиент подтверждает именно те условия, что видит; отпечаток условий уходит на сервер вместе с подписью */
function SignOffer({ app, offer }: { app: LoanApplication; offer: Offer }) {
  const store = useStore();
  const [confirmed, setConfirmed] = useState(false);
  const [sending, setSending] = useState(false);
  return (
    <div className="card">
      <h3>Подпишите договор</h3>
      <OfferView offer={offer} revolving={app.productId === 'overdraft'} />
      <div style={{ margin: '16px 0' }}>
        <Checkbox
          size={24}
          checked={confirmed}
          onChange={(_, { checked }) => setConfirmed(checked)}
          label={`Я проверил условия: ${formatRub(offer.amount)}, ${formatPercent(offer.rate)} годовых, ${offer.termMonths} мес.`}
          hint={app.offerDigest ? `Отпечаток условий договора: ${app.offerDigest}. Если банк изменит условия, подпись не пройдёт.` : undefined}
        />
      </div>
      <p className="small muted">Договор подписывается простой электронной подписью внутри кабинета, без SMS и звонков.</p>
      <Button
        view="accent"
        size={48}
        disabled={!confirmed || !app.offerDigest || sending}
        loading={sending}
        onClick={() => {
          setSending(true);
          void store.sign(app.id, app.offerDigest!).catch(() => setSending(false));
        }}
      >
        Подписать договор
      </Button>
    </div>
  );
}
