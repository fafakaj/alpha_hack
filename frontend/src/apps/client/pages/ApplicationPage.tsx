import { Button } from '@alfalab/core-components/button';
import { Checkbox } from '@alfalab/core-components/checkbox';
import { Typography } from '@alfalab/core-components/typography';
import { useRef, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { api } from '../api';
import type { AiText } from '../../../shared/api/dto';
import { DraftConfirmation } from './ClientAgents';
import { Alternatives, DecisionPassport, RiskStats, outcomeTitle } from '../../../shared/ui/DecisionPassport';
import { GatedButton } from '../../../shared/access/Gated';
import { hasAction, whyNot } from '../../../shared/access/actions';
import { DEMO } from '../../../shared/ui/DemoBar';
import { LoanOfApplication } from '../../../shared/ui/LoanBits';
import { OverdraftCost } from '../../../shared/ui/OverdraftCost';
import { ConfirmDialog } from '../../../shared/ui/ConfirmDialog';
import { Mascot } from '../../../shared/ui/Mascot';
import { LiveTracker, shownStatus, useReplayedStage } from '../components/LiveTracker';
import { StatusBadge } from '../../../shared/ui/StatusBadge';
import { counterOfferHint, gapCoverageText } from '../../../shared/domain/calculator';
import { formatPercent, formatRub, formatRubShort, formatTime } from '../../../shared/domain/money';
import { productById } from '../../../shared/domain/products';
import { STATUS_LABEL, stageOf } from '../../../shared/domain/status';
import type { LoanApplication, Offer } from '../../../shared/domain/types';
import { useStore } from '../state/store';
import { useBankCashflow } from '../state/usePersona';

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
  return <ApplicationView app={app} />;
}

function ApplicationView({ app: actualApp }: { app: LoanApplication }) {
  const product = productById(actualApp.productId);
  // Свежая заявка: бейдж и панель действий показывают тот же этап, что проигрывает трекер, — решение появляется вместе с ним
  const shown = useReplayedStage(stageOf(actualApp), actualApp.createdAt);
  const status = shownStatus(actualApp, shown);
  const app = status === actualApp.status ? actualApp : { ...actualApp, status };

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
          <LiveTracker app={actualApp} shown={shown} />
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
                    <td className="muted">{e.role === 'AGENT' ? e.actor : clientActor(e.actor)}</td>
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

/** Клиенту — кто действовал простыми словами: он сам или банк (конвейер, движок и аналитик — внутренняя кухня банка) */
const BANK_ACTOR = /^(Конвейер|Движок|Андеррайтер|Банк|Система)/;
function clientActor(actor: string): string {
  return BANK_ACTOR.test(actor) ? 'Банк' : 'Вы';
}

function OfferView({ offer, revolving = false }: { offer: Offer; revolving?: boolean }) {
  if (revolving) {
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
      {offer.revolving && <OverdraftCost cost={offer.revolving} />}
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

/** Демо-выгрузка из банк-клиента в формате 1С за 6 месяцев: бэкенд её разбирает и считает поток по счёту */
async function demoStatement(inn: string): Promise<File> {
  return new File([await api.demoStatement(inn)], `kl_to_1c_${inn}.txt`, { type: 'text/plain' });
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

/** Типы и размер — как проверяет сервер (DocumentPolicy): отказ видно сразу, без загрузки */
const DOCUMENT_TYPES = /\.(pdf|jpe?g|png|txt|csv)$/i;
const MAX_DOCUMENT_BYTES = 5 * 1024 * 1024;

/** Аналитик просит документы: его текст — что загрузить, файлы — сканы, фото или выписка */
function AnalystRequest({ app }: { app: LoanApplication }) {
  const store = useStore();
  const fileRef = useRef<HTMLInputElement>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const upload = (file: File) => {
    if (!DOCUMENT_TYPES.test(file.name)) return setProblem(`«${file.name}»: подойдёт PDF, JPG или PNG, выписка — выгрузкой 1С (.txt) или CSV`);
    if (file.size > MAX_DOCUMENT_BYTES) return setProblem(`«${file.name}» больше 5 МБ — сожмите скан или разделите на части`);
    setProblem(null);
    void store.uploadDocument(app.id, file).catch(() => undefined);
  };
  return (
    <div className="card">
      <h3>Аналитик просит документы</h3>
      <blockquote className="analyst-request">{app.infoRequest!.what}</blockquote>
      <p className="muted">
        Загрузите скан или фото — PDF, JPG или PNG до 5 МБ, выписку по счёту — выгрузкой из банк-клиента (1С или CSV). После загрузки заявка вернётся к аналитику.
      </p>
      <input
        ref={fileRef}
        type="file"
        accept=".pdf,.jpg,.jpeg,.png,.txt,.csv"
        hidden
        onChange={(e) => {
          const f = e.target.files?.[0];
          if (f) upload(f);
          e.target.value = '';
        }}
      />
      <GatedButton view="accent" size={48} reason={whyNot(app, 'UPLOAD_DOCUMENT')} onClick={() => fileRef.current?.click()}>
        Выбрать файл
      </GatedButton>
      {problem && (
        <p className="small doc-problem" role="alert">
          {problem}
        </p>
      )}
    </div>
  );
}

function ActionPanel({ app }: { app: LoanApplication }) {
  const store = useStore();
  const navigate = useNavigate();
  const d = app.decision;
  const [confirmCancel, setConfirmCancel] = useState(false);
  const fileRef = useRef<HTMLInputElement>(null);

  // Заявку готовит агент: кнопки «Подтвердить» и «Вернуть» появятся, когда он отправит её клиенту
  if (app.status === 'DRAFT') {
    return (
      <div className="card">
        <h3>Агент готовит заявку</h3>
        <p className="muted">Она ещё не отправлена в банк. Когда черновик будет готов, вы проверите условия и решите, подавать ли заявку.</p>
      </div>
    );
  }

  if (app.status === 'AWAITING_CLIENT') {
    return <DraftConfirmation key={app.id + ':' + app.agent?.revision} application={app} />;
  }

  if (['SUBMITTED', 'VALIDATION', 'ENRICHMENT', 'SCORING'].includes(app.status)) {
    return (
      <div className="card">
        <Mascot pose="wait" height={110} className="card-cat" />
        <h3>Работаем над заявкой</h3>
        <p className="muted">Ничего делать не нужно — статус обновится сам. Обычно решение по этому продукту приходит {productById(app.productId).decisionTime}.</p>
      </div>
    );
  }

  if (app.status === 'NEED_INFO' && app.infoRequest?.byAnalyst) {
    return <AnalystRequest app={app} />;
  }

  if (app.status === 'NEED_INFO') {
    return (
      <div className="card">
        <h3>Нужна выписка по расчётному счёту</h3>
        <p className="muted">Вы обслуживаетесь в другом банке, поэтому мы не видим обороты. Загрузите выписку за последние 6 месяцев — выгрузку из банк-клиента в формате 1С (.txt) или CSV. По ней мы посчитаем, сколько денег остаётся бизнесу после расходов.</p>
        <div className="row" style={{ marginTop: 12 }}>
          {/* Кнопка открывает выбор файла: доступно с клавиатуры, в отличие от label со скрытым input */}
          <input
            ref={fileRef}
            type="file"
            accept=".txt,.csv"
            hidden
            onChange={(e) => {
              const f = e.target.files?.[0];
              if (f) void store.uploadStatement(app.id, f).catch(() => undefined);
              e.target.value = '';
            }}
          />
          <GatedButton view="secondary" size={48} reason={whyNot(app, 'UPLOAD_DOCUMENT')} onClick={() => fileRef.current?.click()}>
            Выбрать файл
          </GatedButton>
          {DEMO && (
            <GatedButton view="accent" size={48} reason={whyNot(app, 'UPLOAD_DOCUMENT')} onClick={() => void demoStatement(app.companyInn).then((f) => store.uploadStatement(app.id, f)).catch(() => undefined)}>
              Загрузить демо-выписку
            </GatedButton>
          )}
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
        <Mascot pose="wait" height={110} className="card-cat" />
        <h3>Решение примет кредитный аналитик</h3>
        {/* Почему заявка у аналитика и сколько ждать — из совета движка: сумма, поручительство, политика */}
        {(app.decision?.advice ?? []).map((a) => (
          <p key={a} className="muted">
            {a}
          </p>
        ))}
        <p className="muted">Если понадобятся документы — попросим здесь же.</p>
        {hasAction(app, 'CANCEL') && (
          <GatedButton view="secondary" size={48} reason={whyNot(app, 'CANCEL')} onClick={() => setConfirmCancel(true)}>
            Отозвать заявку
          </GatedButton>
        )}
        <ConfirmDialog
          open={confirmCancel}
          title="Отозвать заявку?"
          confirmLabel="Отозвать"
          onConfirm={() => void store.cancel(app.id).catch(() => undefined)}
          onClose={() => setConfirmCancel(false)}
        >
          <p>Аналитик перестанет её рассматривать. Если деньги снова понадобятся, подайте новую заявку — параметры подставим из этой.</p>
        </ConfirmDialog>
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
          {app.status !== 'REJECTED' && d.offer?.validUntil && (
            <p className="small" style={{ marginBottom: 0 }}>
              Предложение действует до {new Date(d.offer.validUntil).toLocaleDateString('ru-RU', { day: 'numeric', month: 'long', year: 'numeric' }).replace(/\.$/, '')}. Потом
              условия придётся пересчитать.
            </p>
          )}
          {app.status === 'COUNTER_OFFER' && (
            <p className="small">Вы просили {formatRubShort(app.amount)}. {d.decidedBy === 'auto' ? `${counterOfferHint(d)}.` : 'Условия предложил аналитик.'}</p>
          )}
          <RiskStats decision={d} />
          {app.status !== 'REJECTED' && (
            <div className="row" style={{ marginTop: 14 }}>
              {hasAction(app, 'ACCEPT_OFFER') && (
                <GatedButton view="accent" size={48} reason={whyNot(app, 'ACCEPT_OFFER')} onClick={() => void store.acceptOffer(app.id).catch(() => undefined)}>
                  Принять условия
                </GatedButton>
              )}
              {hasAction(app, 'CANCEL') && (
                <GatedButton view="secondary" size={48} reason={whyNot(app, 'CANCEL')} onClick={() => setConfirmCancel(true)}>
                  Отказаться
                </GatedButton>
              )}
            </div>
          )}
          <ConfirmDialog
            open={confirmCancel}
            title="Отказаться от предложения?"
            confirmLabel="Отказаться"
            onConfirm={() => void store.cancel(app.id).catch(() => undefined)}
            onClose={() => setConfirmCancel(false)}
          >
            <p>Заявка закроется, условия банка перестанут действовать. Чтобы получить деньги позже, понадобится новая заявка.</p>
          </ConfirmDialog>
        </div>
        <div className="card">
          <h3 style={{ marginBottom: 12 }}>Паспорт решения</h3>
          <Explain applicationId={app.id} inn={app.companyInn} />
          <DecisionPassport decision={d} />
        </div>
        {app.status === 'COUNTER_OFFER' && d.alternatives.length > 0 && (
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
    return <SignStep offer={d.offer} revolving={app.productId === 'overdraft'} why={whyNot(app, 'SIGN')} onSign={() => void store.sign(app.id).catch(() => undefined)} />;
  }

  if (app.status === 'SIGNING') {
    return (
      <div className="card">
        <Mascot pose="wait" height={110} className="card-cat" />
        <h3>Регистрируем договор</h3>
        <p className="muted">Ещё несколько секунд — и деньги будут на счёте.</p>
      </div>
    );
  }

  if (app.status === 'DISBURSED' && d?.offer && app.productId === 'overdraft') {
    return (
      <>
        <OverdraftConnected offer={d.offer} />
        <div className="card">
          <LoanOfApplication applicationId={app.id} inn={app.companyInn} />
        </div>
      </>
    );
  }

  if (app.status === 'DISBURSED' && d?.offer) {
    return (
      <div className="card">
        <h3>{formatRub(d.offer.amount)} на вашем счёте</h3>
        <LoanOfApplication applicationId={app.id} inn={app.companyInn} />
      </div>
    );
  }

  if (app.status === 'CANCELLED') {
    const again = `/app/apply/${app.productId}?amount=${app.amount}&term=${app.termMonths}&purpose=${encodeURIComponent(app.purpose)}&umbrella=${app.umbrella ? 1 : 0}&collateral=${app.collateral ? 1 : 0}&source=manual`;
    return (
      <div className="card">
        <h3>Заявка отменена</h3>
        <p className="muted">Условия по ней больше не действуют. Деньги всё ещё нужны — подайте новую заявку: параметры подставим из этой, решение посчитаем заново.</p>
        <div className="row" style={{ marginTop: 12 }}>
          <Button view="accent" size={48} onClick={() => navigate(again)}>
            Подать заново
          </Button>
          <Button view="secondary" size={48} onClick={() => navigate('/app/products')}>
            Подобрать другой кредит
          </Button>
        </div>
      </div>
    );
  }

  return (
    <div className="card">
      <h3>{STATUS_LABEL[app.status]}</h3>
    </div>
  );
}

/** Овердрафт подключён. Про разрыв говорим, только если он есть в прогнозе и лимит его закрывает — целиком или частью */
function OverdraftConnected({ offer }: { offer: Offer }) {
  const { coverage } = useBankCashflow();
  const gap = gapCoverageText(coverage);
  return (
    <div className="card">
      <h3>Овердрафт {formatRubShort(offer.amount)} подключён</h3>
      <p className="muted">
        Когда на счёте не хватит денег на платёж, банк доплатит из лимита. Проценты — только за дни в минусе, долг гасится автоматически с ближайших
        поступлений.{gap && ` ${gap}`}
      </p>
      {offer.revolving && <OverdraftCost cost={offer.revolving} />}
    </div>
  );
}

/** Подпись — после того как клиент увидел все условия: график платежей (или условия лимита) и подтверждение, что он с ними ознакомлен */
function SignStep({ offer, revolving, why, onSign }: { offer: Offer; revolving: boolean; why: string | null; onSign: () => void }) {
  const [agreed, setAgreed] = useState(false);
  return (
    <div className="card">
      <h3>Подпишите договор</h3>
      <OfferView offer={offer} revolving={revolving} />
      {revolving ? (
        <p className="small" style={{ marginTop: 12 }}>
          Графика платежей у овердрафта нет: банк доплачивает платежи из лимита, проценты {formatPercent(offer.rate)} годовых начисляются только за дни в
          минусе, долг гасится с ближайших поступлений.
        </p>
      ) : (
        <>
          <h4 style={{ margin: '16px 0 8px' }}>График платежей</h4>
          <Schedule offer={offer} />
        </>
      )}
      <div style={{ margin: '12px 0' }}>
        <Checkbox
          checked={agreed}
          onChange={(_, { checked }) => setAgreed(checked)}
          label={revolving ? 'С условиями лимита ознакомлен(а)' : 'С условиями и графиком платежей ознакомлен(а)'}
        />
      </div>
      <p className="small muted">
        Нажимая «Подписать договор», вы подписываете кредитный договор простой электронной подписью. В прототипе подтверждение отключено; в рабочей
        версии банк попросит подтвердить подпись ещё раз в приложении, без SMS.
      </p>
      <GatedButton view="accent" size={48} reason={why ?? (agreed ? null : 'Подтвердите, что ознакомились с условиями')} onClick={onSign}>
        Подписать договор
      </GatedButton>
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
    <div className="table-scroll" tabIndex={0} role="region" aria-label="График платежей">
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
