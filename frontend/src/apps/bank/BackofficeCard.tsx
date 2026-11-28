import { Button } from '@alfalab/core-components/button';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useState } from 'react';
import { Link, useOutletContext, useParams } from 'react-router-dom';
import { api, type AiPoints, type ClientDebtDto, type CollateralFinding, type CounterOfferPreview, type EnrichmentSnapshotDto, type UnderwriterTerms } from '../../shared/api/client';
import { ConfirmDialog } from '../../shared/ui/ConfirmDialog';
import { GatedButton } from '../../shared/access/Gated';
import { DecisionPassport } from '../../shared/ui/DecisionPassport';
import { StatusBadge } from '../../shared/ui/StatusBadge';
import { OverdraftCost } from '../../shared/ui/OverdraftCost';
import { formatPercent, formatRub, formatRubShort, formatTime } from '../../shared/domain/money';
import { requiredText } from '../../shared/domain/reasons';
import { productById } from '../../shared/domain/products';
import { STATUS_LABEL } from '../../shared/domain/status';
import { COLLATERAL_LABEL, type Decision, type LoanApplication, type Pledge } from '../../shared/domain/types';
import { useStore } from '../../shared/state/store';
import type { BankOutletContext } from './bankContext';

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

/** Ставка с сотыми: минимум 24,75% нельзя округлить до 24,8 */
const formatRate = (rate: number) => `${(rate * 100).toLocaleString('ru-RU', { maximumFractionDigits: 2 })}%`;

/** Контроферта с условиями аналитика: по умолчанию — 70% запроса в пределах лимита политики (выше сервер не примет) */
function CounterOfferForm({ app, onSubmit }: { app: LoanApplication; onSubmit: (terms: UnderwriterTerms) => void }) {
  const product = productById(app.productId);
  const d = app.decision;
  const [open, setOpen] = useState(false);
  const [amount, setAmount] = useState(() => Math.max(product.minAmount, Math.min(d?.limit ?? app.amount, Math.floor((app.amount * 0.7) / 100_000) * 100_000)));
  const [term, setTerm] = useState(app.termMonths);
  const [ratePct, setRatePct] = useState(() => +((d?.offer?.rate ?? product.baseRate) * 100).toFixed(2));
  // Платёж, минимальная ставка и отказ — с сервера: тот же расчёт, что у оферты и у самого решения
  const [preview, setPreview] = useState<{ key: string; data: CounterOfferPreview } | null>(null);
  const [previewError, setPreviewError] = useState<string | null>(null);
  const terms: UnderwriterTerms = { amount, termMonths: term, rate: +(ratePct / 100).toFixed(4) };
  const key = `${app.id}|${amount}|${term}|${terms.rate}`;
  useEffect(() => {
    if (!open) return;
    let alive = true;
    const t = window.setTimeout(() => {
      api
        .previewCounterOffer(app.id, terms)
        .then((data) => {
          if (!alive) return;
          setPreview({ key, data });
          setPreviewError(null);
        })
        .catch((e: Error) => alive && setPreviewError(e.message));
    }, 250);
    return () => {
      alive = false;
      window.clearTimeout(t);
    };
  }, [key, open]);
  if (!open) {
    return (
      <Button view="secondary" size={48} block onClick={() => setOpen(true)}>
        Предложить другие условия…
      </Button>
    );
  }
  const p = preview?.data;
  const fresh = preview?.key === key;
  // Почему отправить нельзя — текстом у кнопки, а не после отказа сервера
  const blocked = previewError ?? (!fresh ? null : (p?.problem ?? null));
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
        <input type="number" step={0.25} min={p ? +(p.minRate * 100).toFixed(2) : undefined} value={ratePct} onChange={(e) => setRatePct(+e.target.value)} />
      </label>
      <div className="uw-preview" aria-live="polite">
        {p ? (
          <>
            {p.offer && !p.offer.revolving && (
              <>
                Платёж <b>{formatRub(p.offer.monthlyPayment)}</b> в месяц ·{' '}
              </>
            )}
            лимит политики {formatRubShort(p.limit)} · ставка от {formatRate(p.minRate)} до {formatRate(p.maxRate)}
          </>
        ) : (
          'Считаем условия…'
        )}
        {p?.offer?.revolving && <OverdraftCost cost={p.offer.revolving} />}
      </div>
      {/* Почему отправить нельзя — у кнопки, а не после отказа сервера */}
      <GatedButton view="secondary" size={48} block reason={blocked} disabled={!fresh && !blocked} onClick={() => onSubmit(terms)}>
        Отправить контроферту {formatRubShort(amount)} на {term} мес.
      </GatedButton>
    </div>
  );
}

/** Сводка для решения: сколько бизнес потянет по потоку, сколько даёт залог, сколько клиент уже должен */
function LimitSummary({ decision, pledge, debt }: { decision: Decision; pledge?: Pledge; debt: ClientDebtDto | null }) {
  return (
    <dl className="uw-summary">
      <div>
        <dt>Лимит по политике</dt>
        <dd>{formatRubShort(decision.limit)}</dd>
      </div>
      <div>
        <dt>По потоку</dt>
        <dd>до {formatRubShort(decision.maxAmountByDscr)}</dd>
      </div>
      {decision.maxAmountByCollateral !== undefined && pledge && (
        <div>
          <dt>Под залог</dt>
          <dd>
            до {formatRubShort(decision.maxAmountByCollateral)} <span className="muted">(LTV {pledge.type === 'REAL_ESTATE' ? '70' : '50'}%)</span>
          </dd>
        </div>
      )}
      {debt && (
        <div>
          <dt>Совокупный долг клиента с этой заявкой</dt>
          <dd>
            {formatRubShort(debt.total)}
            <span className="small muted">
              {' '}
              (по кредитной истории {formatRubShort(debt.bureau)}, наши новые решения {formatRubShort(debt.bank)}, эта заявка {formatRubShort(debt.requested)})
            </span>
          </dd>
        </div>
      )}
    </dl>
  );
}

function StatementReceipts({ app }: { app: LoanApplication }) {
  const store = useStore();
  const [pending, setPending] = useState('');
  const [error, setError] = useState('');
  if (!app.statementFiles?.length) return null;
  async function confirm(id: string) {
    setPending(id);
    setError('');
    try {
      await store.confirmStatementReceipt(app.id, id);
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setPending('');
    }
  }
  return (
    <details>
      <summary>Получение выписок</summary>
      {app.statementFiles.map((file) => (
        <div key={file.id} className="stack">
          <strong>{file.fileName}</strong>
          <small>{file.statement ? `${file.statement.from} — ${file.statement.to}` : 'Период неизвестен'} · ID {file.id}</small>
          {file.bankReceivedAt
            ? <span>Получение подтвердил {file.bankReceivedBy}, {formatTime(Date.parse(file.bankReceivedAt))}</span>
            : <button disabled={!!pending} onClick={() => void confirm(file.id)}>Подтвердить получение</button>}
        </div>
      ))}
      {error && <p role="alert">{error}</p>}
    </details>
  );
}

function CollateralReviewForm({ id }: { id: string }) {
  const store = useStore();
  const [kind, setKind] = useState<CollateralFinding | ''>('');
  const [evidence, setEvidence] = useState('');
  const [saving, setSaving] = useState(false);
  const [message, setMessage] = useState('');
  async function save() {
    if (!evidence.trim() || saving) return;
    setSaving(true);
    try {
      await store.recordCollateral(id, kind || null, evidence.trim());
      setEvidence('');
      setKind('');
      setMessage('Запись сохранена в истории заявки.');
    } catch (e) {
      setMessage((e as Error).message);
    } finally {
      setSaving(false);
    }
  }
  return (
    <details>
      <summary>Проверка обеспечения</summary>
      <label className="uw-label" htmlFor="collateral-finding">Результат проверки банка</label>
      <select id="collateral-finding" value={kind} disabled={saving} onChange={(e) => { setKind(e.target.value as CollateralFinding | ''); setMessage(''); }}>
        <option value="">Определить по тексту сообщения</option>
        <option value="LOWER_VALUATION">Оценка банка ниже оценки клиента</option>
        <option value="COVERAGE_SHORTFALL">Банк подтвердил нехватку обеспечения</option>
        <option value="LARGER_AMOUNT">Банк предложил рассмотреть большую сумму</option>
        <option value="RESOLVED">Вопрос об обеспечении закрыт</option>
      </select>
      <label className="uw-label" htmlFor="collateral-evidence">Что установил банк? Запись увидят клиент и его агент.</label>
      <textarea id="collateral-evidence" className="uw-comment" maxLength={400} disabled={saving} value={evidence} onChange={(e) => { setEvidence(e.target.value); setMessage(''); }} />
      <Button view="secondary" size={40} disabled={!evidence.trim() || saving} onClick={() => void save()}>Сохранить результат</Button>
      <p role="status">{message}</p>
    </details>
  );
}

/** Что аналитик чаще всего просит у клиента — кнопкой в комментарий */
const DOCUMENT_PRESETS = [
  'Выписка по счёту в другом банке за 6 месяцев (1С или CSV)',
  'Отчёт об оценке залога',
  'Выписка из ЕГРН на объект залога',
  'Договоры с ключевыми покупателями',
];

export function BackofficeCard() {
  const { id } = useParams();
  const store = useStore();
  const [comment, setComment] = useState('');
  const [confirmReject, setConfirmReject] = useState(false);
  const { bank } = useOutletContext<BankOutletContext>();
  const app = store.applications.find((a) => a.id === id);
  // Данные источников — снимок конвейера с сервера: на нём принято решение, копия персоны во фронте не нужна
  const [snapshot, setSnapshot] = useState<EnrichmentSnapshotDto | null>(null);
  const [debt, setDebt] = useState<ClientDebtDto | null>(null);
  const hasSnapshot = app?.checks.length !== 0;
  useEffect(() => {
    if (!id || !hasSnapshot) return;
    let alive = true;
    api
      .backofficeApplication(id)
      .then((r) => {
        if (!alive) return;
        setSnapshot(r.snapshot);
        setDebt(r.debt);
      })
      .catch(() => alive && setSnapshot(null));
    return () => {
      alive = false;
    };
  }, [id, hasSnapshot]);
  if (!app) {
    return (
      <main className="page">
        <p>
          {store.online === null ? 'Загружаем заявку…' : 'Заявка не найдена: её нет или клиент её ещё не подтвердил.'} <Link to="/backoffice">К очереди</Link>
        </p>
      </main>
    );
  }
  const c = snapshot?.registration;
  const canDecide = app.status === 'MANUAL_REVIEW';
  const d = app.decision;
  const pending = app.pendingDecision;
  // Вторую подпись ставит другой сотрудник: свою же заявку на подпись подтвердить нельзя (сервер ответит 422)
  const ownProposal = pending !== undefined && bank.name !== null && pending.proposedBy.endsWith(bank.name);

  return (
    <main className="page">
      <Link to="/backoffice" className="small muted">
        ← Очередь заявок
      </Link>
      <div className="page-head row between" style={{ marginTop: 8 }}>
        <div>
          <Typography.Title tag="h1" view="medium">
            {app.number} · {c?.name ?? `ИНН ${app.companyInn}`}
          </Typography.Title>
          {app.agent && <p>Агентский канал · {app.agent.name} · {app.agent.organization}</p>}
          <p>
            {productById(app.productId).name} · {formatRubShort(app.amount)} · {app.termMonths} мес. · {app.purpose}
            {app.collateral && (app.pledge ? ` · залог: ${COLLATERAL_LABEL[app.pledge.type].toLowerCase()}, оценка ${formatRubShort(app.pledge.value)}` : ' · залог')}
            {app.umbrella && ' · поручительство МСП'}
          </p>
        </div>
        <StatusBadge status={app.status} />
      </div>

      {app.delay && (
        <div className="card uw-pending bo-delay" role="status">
          <div>
            <b>Конвейер остановился {new Date(app.delay.since).toLocaleString('ru-RU')}</b>
            <p className="small" style={{ margin: '4px 0 0' }}>
              {app.delay.reason}. Клиент видит: «{app.delay.message}»
            </p>
          </div>
          <Button view="secondary" size={40} onClick={() => void store.retryPipeline(app.id).catch(() => undefined)}>
            Повторить шаг
          </Button>
        </div>
      )}

      <div className="grid-2">
        <div className="stack">
          <Copilot applicationId={app.id} version={app.events.length} />

          {d && (
            <div className="card">
              <h3 style={{ marginBottom: 12 }}>Скоринг и политика</h3>
              <LimitSummary decision={d} pledge={app.pledge} debt={debt} />
              <DecisionPassport decision={d} showTech />
            </div>
          )}

          <div className="card">
            <h3 style={{ marginBottom: 10 }}>Данные из источников</h3>
            {!snapshot || !c ? (
              <p className="small muted">Конвейер ещё собирает данные — снимок появится после этапа обогащения.</p>
            ) : (
              <>
            <p className="small muted" style={{ margin: '0 0 10px' }}>
              Снимок конвейера от {new Date(snapshot.collectedAt).toLocaleString('ru-RU')} — на этих данных принято решение.
            </p>
            <div className="prefilled small">
              <div>
                <span>{c.form === 'ИП' ? 'ЕГРИП' : 'ЕГРЮЛ'}</span>
                {c.status === 'ACTIVE' ? 'Действующая' : 'Ликвидация'} · рег. {new Date(c.registeredAt).toLocaleDateString('ru-RU')} · {c.region}
                <br />
                {c.okved}
              </div>
              <div>
                <span>«Прозрачный бизнес» ФНС</span>
                Массовый адрес: {snapshot.flags.massAddress ? 'да' : 'нет'} · Налоговый долг: {snapshot.flags.taxDebt ? 'да' : 'нет'}
              </div>
              <div>
                <span>БКИ</span>
                Текущая просрочка: {snapshot.bureau.overdueNow ? 'да' : 'нет'} · 30+ за год: {snapshot.bureau.overdue30Last12m} · запросов за 30 дн.:{' '}
                {snapshot.bureau.inquiries30d}
              </div>
              <div>
                <span>{c.form === 'ИП' ? 'ФНС: декларация ИП' : 'ГИР БО'}</span>
                Выручка {snapshot.statements.revenueLastYear ? formatRubShort(snapshot.statements.revenueLastYear) : '—'} (пред. год{' '}
                {snapshot.statements.revenuePrevYear ? formatRubShort(snapshot.statements.revenuePrevYear) : '—'})
              </div>
            </div>
            {snapshot.bureau.loans.length > 0 && (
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
              </>
            )}
          </div>
        </div>

        <div className="stack">
          <div className="card">
            <h3>Решение аналитика</h3>
            {(canDecide || app.status === 'NEED_INFO') && <StatementReceipts key={app.id} app={app} />}
            {canDecide && pending && (
              <div className="uw-pending" role="status">
                <b>Ждёт второй подписи</b>
                <span>
                  {pending.verdict === 'APPROVE' ? 'Одобрение' : 'Контроферта'} {formatRubShort(pending.amount)} на {pending.termMonths} мес.
                  {pending.rate !== undefined && ` под ${formatPercent(pending.rate)}`} — предложил {pending.proposedBy.replace(/^Андеррайтер /, '')},{' '}
                  {formatTime(pending.at)}
                </span>
                {pending.comment && <span className="muted">«{pending.comment}»</span>}
                {ownProposal ? (
                  <span className="small muted">Вы предложили это решение. Подтвердить его или вернуть на доработку должен другой аналитик (демо: analyst2 / alfa-demo).</span>
                ) : (
                  // Второй аналитик решает только одно: подписать это решение или вернуть его первому с причиной
                  <div className="stack" style={{ gap: 8, marginTop: 4 }}>
                    <label className="uw-label" htmlFor="uw-comment">
                      Комментарий — для возврата обязателен, виден в истории заявки
                    </label>
                    <textarea id="uw-comment" className="uw-comment" maxLength={500} value={comment} onChange={(e) => setComment(e.target.value)} />
                    <Button
                      view="accent"
                      size={48}
                      block
                      onClick={() =>
                        void store
                          // Одобрение — только на запрошенных условиях, его подтверждаем без условий; контроферту — с теми же условиями
                          .underwriterDecide(
                            app.id,
                            pending.verdict === 'APPROVE' ? 'APPROVED' : 'COUNTER_OFFER',
                            comment || pending.comment || '',
                            pending.verdict === 'APPROVE' ? undefined : { amount: pending.amount, termMonths: pending.termMonths, rate: pending.rate },
                          )
                          .catch(() => undefined)
                      }
                    >
                      Подтвердить решение
                    </Button>
                    <GatedButton
                      view="secondary"
                      size={48}
                      block
                      reason={requiredText(comment, 'Напишите в комментарии, что доработать')}
                      onClick={() => void store.returnForRework(app.id, comment.trim()).catch(() => undefined)}
                    >
                      Вернуть на доработку
                    </GatedButton>
                  </div>
                )}
              </div>
            )}
            {/* Пока решение ждёт второй подписи, других действий нет: ни у первого аналитика, ни у второго */}
            {canDecide && !pending ? (
              <>
                {app.tranches && (
                  <p className="small">
                    Частями: {app.tranches.map((t) => `${formatRubShort(t.amount)} через ${t.month} мес. — ${t.purpose}`).join('; ')}
                    {app.trancheAdvice && ` · совет: ${{ PARTS: 'частями', SINGLE: 'одной суммой', EITHER: 'без разницы' }[app.trancheAdvice.advice]}, выгода ${formatRubShort(app.trancheAdvice.benefit)}`}
                  </p>
                )}
                <p className="small muted">Автоматическое предложение: {d?.offer ? `${formatRubShort(d.offer.amount)} под ${formatPercent(d.offer.rate)}` : 'нет'}.</p>
                {!app.delay && <CollateralReviewForm key={app.id} id={app.id} />}
                <label className="uw-label" htmlFor="uw-comment">
                  Комментарий — виден в истории заявки
                </label>
                <textarea id="uw-comment" className="uw-comment" maxLength={500} value={comment} onChange={(e) => setComment(e.target.value)} />
                {/* Частые запросы документов: клиент увидит этот текст в карточке заявки и в ленте */}
                <div className="chips" style={{ margin: '8px 0' }} aria-label="Добавить в комментарий">
                  {DOCUMENT_PRESETS.map((p) => (
                    <Button key={p} size={32} view="secondary" onClick={() => setComment((c) => (c.trim() ? `${c.trim().replace(/[.;]$/, '')}; ${p}` : p))}>
                      {p}
                    </Button>
                  ))}
                </div>
                <div className="stack" style={{ gap: 8, marginTop: 12 }}>
                  <Button view="accent" size={48} block onClick={() => void store.underwriterDecide(app.id, 'APPROVED', comment).catch(() => undefined)}>
                    Одобрить запрошенную сумму
                  </Button>
                  <CounterOfferForm app={app} onSubmit={(terms) => void store.underwriterDecide(app.id, 'COUNTER_OFFER', comment, terms).catch(() => undefined)} />
                  <GatedButton
                    view="secondary"
                    size={48}
                    block
                    reason={requiredText(comment, 'Напишите в комментарии, какие документы нужны клиенту')}
                    onClick={() => void store.underwriterDecide(app.id, 'NEED_INFO', comment.trim()).catch(() => undefined)}
                  >
                    Запросить документы
                  </GatedButton>
                  <Button view="outlined" size={48} block onClick={() => setConfirmReject(true)} aria-haspopup="dialog">
                    Отказать
                  </Button>
                </div>
                {/* Отказ — необратимое решение: причина обязательна, клиент увидит её в истории заявки */}
                <ConfirmDialog
                  open={confirmReject}
                  title={`Отказать по заявке ${app.number}?`}
                  confirmLabel="Отказать"
                  reason={requiredText(comment, 'Напишите причину отказа')}
                  onConfirm={() => void store.underwriterDecide(app.id, 'REJECTED', comment.trim()).catch(() => undefined)}
                  onClose={() => setConfirmReject(false)}
                >
                  <label className="uw-label" htmlFor="uw-reject-reason">
                    Причина отказа — обязательно
                  </label>
                  <textarea id="uw-reject-reason" maxLength={500} className="uw-comment" value={comment} onChange={(e) => setComment(e.target.value)} />
                  <p className="small muted">Клиент увидит причину в истории заявки. Изменить решение после отказа нельзя.</p>
                </ConfirmDialog>
                <p className="small muted" style={{ marginBottom: 0 }}>
                  Сервер проверяет условия по политике продукта: сумма не выше запроса и лимита политики, срок в пределах продукта, ставка в коридоре.
                  Одобрение и контроферту от 50 млн ₽ подтверждает второй аналитик (принцип четырёх глаз).
                </p>
              </>
            ) : (
              !canDecide && (
                <p className="muted">
                  Сейчас заявка в статусе «{STATUS_LABEL[app.status]}» — действия аналитика не требуются.
                </p>
              )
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
                    <td className="muted">{({AGENT:'Агент', CLIENT:'Клиент', UNDERWRITER:'Аналитик', SYSTEM:'Система'} as Record<string,string>)[e.role ?? '']} · {e.actor}</td>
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
