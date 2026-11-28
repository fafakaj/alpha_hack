import { Button } from '@alfalab/core-components/button';
import { Checkbox } from '@alfalab/core-components/checkbox';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { api, type AiText } from '../../shared/api/client';
import { DraftConfirmation } from './ClientAgents';
import { Alternatives, DecisionPassport, RiskStats, outcomeTitle } from '../../shared/ui/DecisionPassport';
import { GatedButton } from '../../shared/access/Gated';
import { LoanOfApplication } from '../../shared/ui/LoanBits';
import { OverdraftCost } from '../../shared/ui/OverdraftCost';
import { ConfirmDialog } from '../../shared/ui/ConfirmDialog';
import { Mascot } from '../../shared/ui/Mascot';
import { LiveTracker, shownStatus, useReplayedStage } from '../../shared/ui/LiveTracker';
import { StatusBadge } from '../../shared/ui/StatusBadge';
import { counterOfferHint, gapCoverageText } from '../../shared/domain/calculator';
import { formatRub, formatRubShort, formatTime } from '../../shared/domain/money';
import { productById } from '../../shared/domain/products';
import { STATUS_LABEL, stageOf } from '../../shared/domain/status';
import { formatMoney } from '../../shared/domain/loans';
import type { LoanApplication, Offer, OfferSchedule } from '../../shared/domain/types';
import { useStore } from '../../shared/state/store';
import { useBankCashflow } from '../../shared/state/usePersona';
import { EmptyState, PageLoader } from '../../shared/ui/Loading';

export function ApplicationPage() {
  const { id } = useParams();
  const store = useStore();
  const app = store.applications.find((a) => a.id === id);
  if (!app) {
    if (store.online === null) return <PageLoader title="Загружаем заявку…" />;
    return (
      <main className="page">
        <EmptyState action={<Link to="/app/applications">К списку заявок</Link>}>
          <p>Заявка не найдена.</p>
        </EmptyState>
      </main>
    );
  }
  return <ApplicationView app={app} />;
}

function ApplicationView({ app: actualApp }: { app: LoanApplication }) {
  const store = useStore();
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
          <LiveTracker app={actualApp} shown={shown} bkiDown={store.bkiDown} />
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

const contractRate = new Intl.NumberFormat('ru-RU', { style: 'percent', maximumFractionDigits: 4 });

function OfferView({ offer, revolving = false, schedule }: { offer: Offer; revolving?: boolean; schedule?: OfferSchedule | null }) {
  if (offer.tranches && offer.tranches.length > 1) {
    return (
      <section>
        <h4>Выдача частями</h4>
        <p>Лимит {formatMoney(offer.amount)} на {offer.termMonths} мес. Проценты по ставке {contractRate.format(offer.rate)} годовых начисляются на выданный долг.</p>
        <ol>{offer.tranches.map(t => (
          <li key={t.no}><b>{formatMoney(t.amount)}</b> · {t.month === 0 ? 'при выдаче кредита' : `через ${t.month} мес. после выдачи`} · {t.purpose}{t.document && ` · ${t.document}`}</li>
        ))}</ol>
        {schedule && <p>Проценты по плану составят {formatMoney(schedule.interest)}. Плата за невыбранный лимит — {contractRate.format(schedule.undrawnFeeRate)} годовых, всего {formatMoney(schedule.fee)} по плану.</p>}
      </section>
    );
  }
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
          <b>{contractRate.format(offer.rate)}</b>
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
        <b>{contractRate.format(offer.rate)}</b>
      </span>
      <span>
        <span className="label">Срок</span>
        <br />
        <b>{offer.termMonths} мес.</b>
      </span>
      <span>
        <span className="label">Платёж</span>
        <br />
        <b>{formatMoney(offer.monthlyPayment)}</b>
      </span>
      <span>
        <span className="label">Переплата</span>
        <br />
        <b>{formatMoney(schedule?.interest ?? offer.overpayment)}</b>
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
      <Button view="accent" size={48} onClick={() => fileRef.current?.click()}>
        Выбрать файл
      </Button>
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
  const needsStatement = app.status === 'NEED_INFO' && !app.infoRequest?.byAnalyst;
  const [demoInn, setDemoInn] = useState<string>();
  const [demoError, setDemoError] = useState('');
  useEffect(() => {
    let active = true;
    setDemoInn(undefined);
    setDemoError('');
    if (needsStatement && import.meta.env.VITE_DEMO !== 'false') {
      void api.clientCapabilities(app.companyInn).then(flags => {
        if (active && flags.demoStatement) setDemoInn(app.companyInn);
      }).catch(() => undefined);
    }
    return () => { active = false; };
  }, [app.companyInn, needsStatement]);
  const fileRef = useRef<HTMLInputElement>(null);

  // Заявку готовит агент. Кнопки «Подтвердить» и «Вернуть» — задача B6: POST …/confirm и …/return уже есть в API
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
          <Button view="secondary" size={48} onClick={() => fileRef.current?.click()}>
            Выбрать файл
          </Button>
          {demoInn === app.companyInn && <Button view="accent" size={48} onClick={() => {
            setDemoError('');
            void demoStatement(app.companyInn).then(f => store.uploadStatement(app.id, f)).catch((e: Error) => setDemoError(e.message));
          }}>
            Загрузить демо-выписку
          </Button>}
          {demoError && <p role="alert">{demoError}</p>}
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
        <Button view="secondary" size={48} onClick={() => setConfirmCancel(true)} aria-haspopup="dialog">
          Отозвать заявку
        </Button>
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
              <OfferView offer={d.offer} schedule={app.offerSchedule} revolving={app.productId === 'overdraft'} />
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
              <Button view="accent" size={48} onClick={() => void store.acceptOffer(app.id).catch(() => undefined)}>
                Принять условия
              </Button>
              <Button view="secondary" size={48} onClick={() => setConfirmCancel(true)} aria-haspopup="dialog">
                Отказаться
              </Button>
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
    return <SignStep key={app.id} offer={d.offer} schedule={app.offerSchedule} revolving={app.productId === 'overdraft'} onSign={() => void store.sign(app.id).catch(() => undefined)} />;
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
        <h3>{d.offer.tranches && d.offer.tranches.length > 1 ? `Выдан первый транш ${formatMoney(d.offer.tranches[0].amount)}` : `${formatRub(d.offer.amount)} на вашем счёте`}</h3>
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
function SignStep({ offer, revolving, schedule, onSign }: { offer: Offer; revolving: boolean; schedule?: OfferSchedule | null; onSign: () => void }) {
  const [agreed, setAgreed] = useState(false);
  return (
    <div className="card">
      <h3>Подпишите договор</h3>
      <OfferView offer={offer} revolving={revolving} schedule={schedule} />
      {revolving ? (
        <p className="small" style={{ marginTop: 12 }}>
          Графика платежей у овердрафта нет: банк доплачивает платежи из лимита, проценты {contractRate.format(offer.rate)} годовых начисляются только за дни в
          минусе, долг гасится с ближайших поступлений.
        </p>
      ) : (
        <>
          <h4 style={{ margin: '16px 0 8px' }}>График платежей</h4>
          {schedule ? <Schedule schedule={schedule} /> : <p role="status">График ещё не получен. Обновите страницу.</p>}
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
      <GatedButton view="accent" size={48} reason={!revolving && !schedule ? 'Дождитесь графика платежей' : agreed ? null : 'Подтвердите, что ознакомились с условиями'} onClick={onSign}>
        Подписать договор
      </GatedButton>
    </div>
  );
}

function Schedule({ schedule }: { schedule: OfferSchedule }) {
  const [expanded, setExpanded] = useState(false);
  const rows = schedule.payments;
  const shown = expanded ? rows : rows.slice(0, 6);
  return (
    <div className="table-scroll" tabIndex={0} role="region" aria-label="График платежей">
      <table className="table">
        <thead>
          <tr>
            <th>Месяц после выдачи</th>
            <th className="num">Платёж</th>
            <th className="num">Проценты</th>
            <th className="num">Основной долг</th>
            <th className="num">{schedule.undrawnFeeRate ? 'Плата за невыбранный лимит' : 'Остаток'}</th>
          </tr>
        </thead>
        <tbody>
          {shown.map((row) => (
            <tr key={row.month}>
              <td>{row.month}</td>
              <td className="num">{formatMoney(row.total)}</td>
              <td className="num">{formatMoney(row.interest)}</td>
              <td className="num">{formatMoney(row.principal)}</td>
              <td className="num">{formatMoney(schedule.undrawnFeeRate ? row.fee : rows.slice(row.month).reduce((sum, next) => sum + next.principal, 0))}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {rows.length > 6 && <button type="button" className="explain-btn" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>{expanded ? 'Свернуть график' : `Все платежи (${rows.length})`}</button>}
    </div>
  );
}
