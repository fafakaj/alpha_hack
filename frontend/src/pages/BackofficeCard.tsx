import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { api, type AiPoints, type BackofficeSnapshot, type UnderwriterTerms } from '../api/client';
import { DecisionPassport } from '../components/DecisionPassport';
import { StatusBadge } from '../components/StatusBadge';
import { annuityPayment, formatPercent, formatRub, formatRubShort, formatTime } from '../domain/money';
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
        <b>Сводка для аналитика</b>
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
  const payment = product.id === 'overdraft' ? (amount * ratePct) / 100 / 12 : annuityPayment(amount, ratePct / 100, term);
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
        {product.id === 'overdraft' ? 'Проценты при полном использовании' : 'Платёж'} <b>{formatRub(Math.round(payment))}</b> в месяц · лимит по политике{' '}
        {d ? formatRubShort(d.limit) : '—'}
        {d && amount > d.limit && <span className="uw-warn"> · выше лимита по политике — сервер не примет, нужно решение кредитного комитета</span>}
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
  // Снимок источников — из карточки бэк-офиса: на каких данных принято решение
  const [snapshot, setSnapshot] = useState<BackofficeSnapshot | null>(null);
  const snapshotKey = app ? `${app.id}:${app.status}` : '';
  useEffect(() => {
    if (!id) return;
    let alive = true;
    api
      .backofficeCard(id)
      .then((r) => alive && setSnapshot(r.snapshot))
      .catch(() => alive && setSnapshot(null));
    return () => {
      alive = false;
    };
  }, [id, snapshotKey]);
  if (!app) {
    return (
      <main className="page">
        <Link to="/backoffice">← К очереди</Link>
      </main>
    );
  }
  const reg = snapshot?.registration;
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
            {app.number} · {reg?.name ?? app.companyName ?? `ИНН ${app.companyInn}`}
          </Typography.Title>
          <p>
            {productById(app.productId).name} · {formatRubShort(app.amount)} · {app.termMonths} мес. · {app.purpose}
            {app.collateral && ` · залог${app.collateralValue ? ` (оценка ${formatRubShort(app.collateralValue)}, LTV ${Math.round((app.amount / app.collateralValue) * 100)}%)` : ''}`}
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

          {app.pipelineIssue && (
            <div className="card attention-card">
              <h3>Конвейер не может продвинуть заявку</h3>
              <p className="small">{app.pipelineIssue}</p>
              <Button view="accent" size={40} onClick={() => void store.restartPipeline(app.id).catch(() => undefined)}>
                Перезапустить шаг
              </Button>
            </div>
          )}

          <div className="card">
            <h3 style={{ marginBottom: 10 }}>Данные из источников</h3>
            {!snapshot ? (
              <p className="small muted">Снимок появится после этапа «Собираем сведения».</p>
            ) : (
            <div className="prefilled small">
              <div>
                <span>{reg?.form === 'ИП' ? 'ЕГРИП' : 'ЕГРЮЛ'}</span>
                {reg?.status === 'ACTIVE' ? 'Действующая' : 'Ликвидация'} · рег. {reg ? new Date(reg.registeredAt).toLocaleDateString('ru-RU') : '—'}
                <br />
                {reg?.okved}
              </div>
              <div>
                <span>«Прозрачный бизнес» ФНС</span>
                Массовый адрес: {snapshot.flags.massAddress ? 'да' : 'нет'} · Налоговый долг: {snapshot.flags.taxDebt ? 'да' : 'нет'}
              </div>
              <div>
                <span>БКИ</span>
                {snapshot.bureau.hasHistory === false && snapshot.bureau.loans.length === 0 ? 'Кредитной истории нет · ' : ''}
                Текущая просрочка: {snapshot.bureau.overdueNow ? 'да' : 'нет'} · 30+ за год: {snapshot.bureau.overdue30Last12m} · запросов за 30 дн.: {snapshot.bureau.inquiries30d}
              </div>
              <div>
                <span>{reg?.form === 'ИП' ? 'ФНС: декларация ИП' : 'ГИР БО'}</span>
                Выручка {snapshot.statements.revenueLastYear ? formatRubShort(snapshot.statements.revenueLastYear) : '—'} (пред. год{' '}
                {snapshot.statements.revenuePrevYear ? formatRubShort(snapshot.statements.revenuePrevYear) : '—'})
              </div>
              <div>
                <span>Обороты</span>
                {formatRubShort(snapshot.account.avgDailyIncome * 30.4)} поступлений в месяц ·{' '}
                {snapshot.account.source === 'STATEMENT' ? `по выписке другого банка за ${snapshot.account.statementMonths} мес.` : 'счёт в нашем банке'}
              </div>
              <div>
                <span>Реестр МСП</span>
                {snapshot.sme ? (snapshot.sme.included ? `в реестре (${snapshot.sme.category})` : 'нет в реестре') : 'не проверялся'}
              </div>
            </div>
            )}
            {app.documents.length > 0 && (
              <div style={{ marginTop: 12 }}>
                <div className="label">Документы клиента</div>
                <ul className="doc-list">
                  {app.documents.map((doc) => (
                    <li key={doc.id}>
                      <button className="link-button" onClick={() => void api.downloadDocument(app.id, doc.id, doc.name).catch(() => undefined)}>
                        {doc.name}
                      </button>
                      <span className="small muted">
                        {doc.kind === 'BANK_STATEMENT' ? 'выписка, обороты разобраны' : 'документ'} · SHA-256 {doc.sha256?.slice(0, 12)}…
                      </span>
                    </li>
                  ))}
                </ul>
              </div>
            )}
            {snapshot && snapshot.bureau.loans.length > 0 && (
              <table className="table small" style={{ marginTop: 12 }}>
                <thead>
                  <tr>
                    <th>Кредитор</th>
                    <th className="num">Остаток</th>
                    <th className="num">Платёж/мес.</th>
                  </tr>
                </thead>
                <tbody>
                  {snapshot.bureau.loans.map((l) => (
                    <tr key={l.creditor}>
                      <td>{l.creditor}</td>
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
                  <Button view="accent" size={48} block onClick={() => void store.underwriterDecide(app.id, 'APPROVED', comment).catch(() => undefined)}>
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
