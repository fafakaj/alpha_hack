import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { allProducts, useProducts } from '../../shared/domain/products';
import { formatMoment, formatPercent, formatRub, formatRubShort } from '../../shared/domain/money';
import { STATUS_LABEL } from '../../shared/domain/status';
import { StatusBadge } from '../../shared/ui/StatusBadge';
import { AgentPlanSummary } from '../../shared/ui/AgentPlanSummary';
import { Hidden } from '../../shared/access/Hidden';
import type { PlannedTranche, TrancheAdvice, loansApi } from '../../shared/api/loans';
import type { ProductId } from '../../shared/domain/types';
import type { AssignedOffer } from './api';
import { adviceRecord, sameTranchePlan, planProblem } from '../../shared/domain/loans';
import { canSplit, TrancheAdviceCard, TranchePlanEditor, useTrancheAdvice } from '../../shared/ui/TrancheAdvisor';

function recordAgentImpression(inn: string, impressionId: string) {
  return call<void>(`/clients/${encodeURIComponent(inn)}/tranche-advice/impressions`, 'POST', { impressionId });
}

function fetchAgentAdvice(inn: string, body: Parameters<typeof loansApi.trancheAdvice>[1]) {
  return call<TrancheAdvice | undefined>(`/clients/${encodeURIComponent(inn)}/tranche-advice`, 'POST', body);
}
import { CollateralFields, completePledge, type PledgeDraft } from '../../shared/ui/CollateralFields';
import { AgentError, appPath, appUrl, call, clientLabel, clientName, type Application, type Checks, type Picks, type Quote } from './api';
import { HintPanel } from './HintPanel';
import type { Portfolio } from './main';
import { ProposalForm } from './Proposal';
import { ClientProfileCard } from './ClientProfileCard';
import { ActionLog } from './ActionLog';
import type { Mandate } from './api';
import { EmptyState, InlineLoader, StepProgress } from '../../shared/ui/Loading';
import { MascotLoader } from '../../shared/ui/MascotLoader';

export function DraftEditor({ data, refresh }: { data: Portfolio; refresh(): void }) {
  const { inn = '' } = useParams();
  const [search]=useSearchParams();
  const offerId=search.get('offer');
  const offer=offerId ? data.offers.find(o=>o.id===offerId && o.companyInn===inn) : undefined;
  const mandate = data.clients.find(
    (c) => c.companyInn === inn && c.status === 'ACTIVE' && c.rights.includes('PREPARE_APPLICATIONS'),
  );
  if (!mandate)
    return (
      <p>
        Для подготовки заявки нужен подтверждённый доступ клиента. <Link to="/agent/clients">К доступам</Link>
      </p>
    );
  if (offerId && !offer) return <p>Предложение уже недоступно. <Link to={`/agent/clients/${inn}`}>Вернуться к клиенту</Link></p>;
  return (
    <>
      {mandate.rights.includes('VIEW_APPLICATIONS') && <ClientProfileCard key={inn} inn={inn} />}
      {!offer && <ProposalForm key={'ai-' + inn} inn={inn} refresh={refresh} />}
      <Editor key={`${inn}-${offerId ?? ''}`} inn={inn} client={clientLabel(data.clients, inn)} offer={offer} refresh={refresh} />
    </>
  );
}

function Editor({
  inn,
  client,
  existing,
  conflicted,
  offer,
  refresh,
  updated,
}: {
  inn: string;
  client: string;
  existing?: Application;
  conflicted?(): void;
  offer?: AssignedOffer;
  refresh(): void;
  updated?(a: Application): void;
}) {
  const catalog = useProducts();
  const products = allProducts();
  const navigate = useNavigate();
  const [product, setProduct] = useState(existing?.product ?? offer?.product ?? 'EXPRESS');
  const current = products.find((p) => p.id.toUpperCase() === product);
  const [amount, setAmount] = useState(String(existing?.amount ?? offer?.amount ?? 500000));
  const [months, setMonths] = useState(String(existing?.termMonths ?? offer?.termMonths ?? 12));
  const [purpose, setPurpose] = useState(existing?.purpose ?? offer?.why ?? '');
  const [collateral, setCollateral] = useState(existing?.collateral ?? offer?.collateral ?? false);
  const [pledge, setPledge] = useState<PledgeDraft>({
    type: existing?.collateralType ?? offer?.collateralType,
    value: existing?.collateralValue ?? offer?.collateralValue,
  });
  const [umbrella, setUmbrella] = useState(existing?.umbrella ?? false);
  const [picks, setPicks] = useState<Picks>();
  const [quote, setQuote] = useState<Quote>();
  const [plan,setPlan]=useState<PlannedTranche[] | null>(existing?.tranches?.length ? existing.tranches : null);
  const [needAllNow,setNeedAllNow]=useState(false);
  const [suggestedPlan, setSuggestedPlan] = useState<PlannedTranche[]>(existing?.trancheAdvice?.choice === 'APPLIED' ? existing.tranches ?? [] : []);
  const [changedPlan,setChangedPlan]=useState(existing?.trancheAdvice?.choice === 'CHANGED');
  const [reason,setReason]=useState(existing?.trancheAdvice?.reason ?? '');
  const productId=product.toLowerCase() as ProductId;
  const split=canSplit(productId);
  const planError = split && plan && current ? planProblem(plan, Number(amount), Math.max(current.minAmount, Number(amount) * 0.1), Number(months)) : null;
  const tranche=useTrancheAdvice(inn,productId,Number(amount),Number(months),purpose,quote?.offer?.rate ?? offer?.rate,plan,needAllNow,fetchAgentAdvice);
  const chosenAdvice = adviceRecord(tranche.advice, plan, changedPlan, reason);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const createKey = useRef({ terms: '', key: '' });
  const useCollateral = current?.collateral === 'required' || (current?.collateral === 'optional' && collateral);
  const terms = {
    product,
    amount: Number(amount),
    termMonths: Number(months),
    purpose: purpose.trim(),
    collateral: useCollateral,
    umbrella,
    collateralType: useCollateral ? pledge.type : undefined,
    collateralValue: useCollateral ? pledge.value : undefined,
  };
  const base = `/clients/${encodeURIComponent(inn)}`;
  async function execute(fn: () => Promise<void>, onConflict?: () => void) {
    setBusy(true);
    setError('');
    try {
      await fn();
    } catch (err) {
      if (err instanceof AgentError && err.status === 409 && onConflict) onConflict();
      else setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  }
  function selectProduct(code: string) {
    setProduct(code);
    setQuote(undefined);
    if (!canSplit(code.toLowerCase() as ProductId)) {setPlan(null);setReason('');setChangedPlan(false);}
  }
  async function save() {
    if (useCollateral && !completePledge(pledge)) throw new Error('Укажите вид и оценочную стоимость залога.');
    if (offer && (product!==offer.product || Number(amount)!==offer.amount || Number(months)!==offer.termMonths))
      throw new Error('Чтобы изменить сумму, срок или продукт предложения банка, создайте обычную заявку.');
    if (planError) throw new Error(planError);
    if (split && !tranche.fresh) throw new Error('Дождитесь расчёта плана выдачи.');
    if (split && tranche.error) throw new Error(tranche.error);
    if (chosenAdvice?.choice==='DECLINED' && !reason.trim()) throw new Error('Укажите причину выбора другого варианта выдачи.');
    const draftTerms={...terms,offerId:offer?.id,tranches:split ? plan ?? undefined : undefined,trancheAdvice:split ? chosenAdvice : undefined};
    const key = JSON.stringify(draftTerms);
    if (key !== createKey.current.terms) {
      const bytes = crypto.getRandomValues(new Uint8Array(16));
      createKey.current = { terms: key, key: Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('') };
    }
    const path = existing ? `${appPath(inn, existing.id)}?expectedRevision=${existing.agent.revision}` : `${base}/applications`;
    const result = await call<Application>(
      path,
      existing ? 'PUT' : 'POST',
      draftTerms,
      existing ? undefined : { 'Idempotency-Key': createKey.current.key },
    );
    refresh();
    if (updated) updated(result);
    else navigate(appUrl(result), { replace: true });
  }
  if (catalog.error)
    return (
      <p role="alert">
        Не удалось загрузить продукты. <button onClick={catalog.retry}>Повторить</button>
      </p>
    );
  if (!catalog.ready) return <InlineLoader title="Загружаем продукты…" />;
  return (
    <form
      className="card"
      onSubmit={(e) => {
        e.preventDefault();
        void execute(save, conflicted);
      }}
      onChange={() => setQuote(undefined)}
    >
      <h2>{existing ? 'Изменить условия' : 'Новая заявка'}</h2>
      <p>{client}</p>
      <fieldset disabled={busy}>
        <label>
          Цель кредита
          <textarea required value={purpose} onChange={(e) => setPurpose(e.target.value)} />
        </label>
        <button
          type="button"
          className="subtle"
          hidden={!!offer}
          onClick={() =>
            void execute(async () =>
              setPicks(
                await call<Picks>(`${base}/recommendations`, 'POST', {
                  text: purpose,
                  amount: Number(amount) || null,
                  termMonths: Number(months) || null,
                  collateral: useCollateral,
                }),
              ),
            )
          }
        >
          Подобрать продукты
        </button>
        {picks && (
          <div aria-live="polite">
            {picks.products.filter((p) => p.eligible).length ? (
              picks.products
                .filter((p) => p.eligible)
                .map((p) => (
                  <button type="button" className="subtle" key={p.product} onClick={() => selectProduct(p.product)}>
                    {p.name}
                  </button>
                ))
            ) : (
              <p>{picks.nothingFits || 'На этих условиях подходящих продуктов нет.'}</p>
            )}
          </div>
        )}
        <label htmlFor="agent-product">Продукт</label>
        <select id="agent-product" disabled={!!offer} value={product} onChange={(e) => selectProduct(e.target.value)}>
          {products.map((p) => (
            <option key={p.id} value={p.id.toUpperCase()}>
              {p.name}
            </option>
          ))}
        </select>
        <div className="agent-row">
          <label>
            Сумма, ₽
            <input
              type="number"
              aria-describedby="agent-limits"
              min={current?.minAmount ?? 1}
              max={current?.maxAmount}
              step="0.01"
              required
              value={amount}
              readOnly={!!offer}
              onChange={(e) => setAmount(e.target.value)}
            />
          </label>
          <label>
            Срок, месяцев
            <input
              type="number"
              aria-describedby="agent-limits"
              min={current?.minTerm ?? 1}
              max={current?.maxTerm}
              required
              value={months}
              readOnly={!!offer}
              onChange={(e) => setMonths(e.target.value)}
            />
          </label>
        </div>
        {current && (
          <p className="muted" id="agent-limits">
            {current.name}: от {formatRubShort(current.minAmount)} до {formatRubShort(current.maxAmount)}, {current.minTerm}–{current.maxTerm} мес.
            {current.collateral === 'required' ? ' Нужен залог.' : current.collateral === 'optional' ? ' Залог не обязателен.' : ''}
          </p>
        )}
        {current?.collateral === 'optional' && (
          <label className="agent-check">
            <input type="checkbox" checked={collateral} disabled={!!offer} onChange={(e) => setCollateral(e.target.checked)} />
            Есть залог
          </label>
        )}
        {useCollateral && (
          <fieldset disabled={!!offer?.collateralType && offer.collateralValue != null}>
            <legend>Залог</legend>
            <CollateralFields value={pledge} onChange={setPledge} />
          </fieldset>
        )}
        <label className="agent-check">
          <input type="checkbox" checked={umbrella} onChange={(e) => setUmbrella(e.target.checked)} />
          Зонтичное поручительство
        </label>
        <button
          type="button"
          className="subtle"
          onClick={() =>
            void execute(async () => {
              setQuote(await call<Quote>(`${base}/simulations`, 'POST', terms));
            })
          }
        >
          Рассчитать условия
        </button>
        {quote && (
          <p role="status">
            {quote.offer
              ? `Предварительный расчёт: ${formatRub(quote.offer.amount)}, ${quote.offer.termMonths} мес., ${formatPercent(quote.offer.rate)} годовых.`
              : 'По указанным условиям предварительной оферты нет.'}{' '}
            {quote.needsStatement && 'Понадобится выписка.'}
          </p>
        )}
        {offer && <p>Предложение банка: {offer.productName} · {formatRub(offer.amount)} · {offer.termMonths} мес. · {formatPercent(offer.rate)} годовых.{' '}
          <Link to={`/agent/clients/${inn}/new`}>Создать заявку с другими условиями</Link>
        </p>}
        {split && <fieldset>
          <legend>План выдачи</legend>
          <label className="agent-check"><input type="checkbox" checked={needAllNow} onChange={e=>setNeedAllNow(e.target.checked)}/>Вся сумма нужна сразу</label>
          {tranche.advice && (
            <div>
              <h3>Как объяснить клиенту</h3>
              <TrancheAdviceCard inn={inn} recordImpression={recordAgentImpression} advice={tranche.advice} />
            </div>
          )}
          {!tranche.fresh && <InlineLoader title="Рассчитываем условия выдачи…" cat={false} />}
          {(planError || tranche.error) && <p role="alert">{planError || tranche.error}</p>}
          <label className="agent-check"><input type="radio" name="agent-tranches" checked={!plan} onChange={()=>{setPlan(null);setChangedPlan(false);}}/>Одной суммой</label>
          <label className="agent-check"><input type="radio" name="agent-tranches" checked={!!plan} onChange={()=>{
            const parts=tranche.advice?.plan;
            setSuggestedPlan(parts ?? []);
            const first=Math.floor(Number(amount)/2);
            setPlan(parts?.length ? parts.map(t=>({...t,month:0})) : [
              {no:1,amount:first,month:0,purpose,document:''},
              {no:2,amount:Number(amount)-first,month:0,purpose,document:''},
            ]);
            setChangedPlan(false);
          }}/>Частями</label>
          {plan && <TranchePlanEditor plan={plan} onChange={next=>{setPlan(next);setChangedPlan(!sameTranchePlan(next, suggestedPlan));}} amount={Number(amount)} purpose={purpose}/>}
          {chosenAdvice?.choice==='DECLINED' && <label>Почему клиенту подходит другой вариант<textarea required maxLength={300} value={reason} onChange={e=>setReason(e.target.value)}/></label>}
        </fieldset>}
        <button type="submit" aria-busy={busy}>
          {busy && <span className="btn-spin" aria-hidden="true" />}
          {busy ? 'Подождите…' : 'Сохранить черновик'}
        </button>
      </fieldset>
      {error && <p role="alert">{error}</p>}
    </form>
  );
}

const checksText: Record<string, string> = {
  QUEUED: 'В очереди',
  RUNNING: 'Идёт проверка',
  PASSED: 'Пройдено',
  WARNING: 'Предупреждение',
  BLOCKED: 'Нужно исправить',
  FAILED: 'Сбой источника',
  SUPERSEDED: 'Устарело',
};
const gates: Record<string, string> = {
  CLIENT_ACTIVE: 'Статус клиента',
  MANDATE_VALID: 'Доступ к клиенту',
  TERMS_ALLOWED: 'Условия',
  NO_DUPLICATE: 'Дубли заявок',
  DOCS_READY: 'Комплект документов',
  TURNOVER_KNOWN: 'Данные об обороте',
  DATA_FRESH: 'Актуальность данных',
  OFFER_MATCH: 'Предложение банка',
};

export function ApplicationScreen({ clients, refresh }: { clients: Mandate[]; refresh(): void }) {
  const { inn = '', id = '' } = useParams();
  const grant = clients.find((c) => c.companyInn === inn && c.status === 'ACTIVE');
  if (!grant?.rights.includes('VIEW_APPLICATIONS'))
    return (
      <p>
        Для просмотра нужен действующий доступ клиента. <Link to="/agent/clients">К доступам</Link>
      </p>
    );
  return (
    <Details
      key={`${inn}:${id}`}
      inn={inn}
      id={id}
      clients={clients}
      refresh={refresh}
      canPrepare={grant.rights.includes('PREPARE_APPLICATIONS')}
      canUpload={grant.rights.includes('UPLOAD_DOCUMENTS')}
    />
  );
}

function Details({
  inn,
  id,
  clients,
  refresh,
  canPrepare,
  canUpload,
}: {
  inn: string;
  id: string;
  clients: Mandate[];
  refresh(): void;
  canPrepare: boolean;
  canUpload: boolean;
}) {
  const path = appPath(inn, id);
  const [app, setApp] = useState<Application>();
  const [checks, setChecks] = useState<Checks>();
  const [ackToken, setAckToken] = useState('');
  const ack = !!checks?.token && checks.token === ackToken;
  const [loan, setLoan] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [edit, setEdit] = useState<Application>();
  const [epoch, reload] = useState(0);
  const [file, setFile] = useState<File>();
  const [kind, setKind] = useState('OTHER');
  const isDraft = app?.status === 'DRAFT';
  useEffect(() => {
    let alive = true;
    let timer: number;
    async function read() {
      try {
        const next = await call<Application>(path);
        if (alive)
          setApp((current) => (!current || Date.parse(next.updatedAt) >= Date.parse(current.updatedAt) ? next : current));
      } catch (e) {
        if (alive) {
          if (e instanceof AgentError && (e.status === 403 || e.status === 404)) setApp(undefined);
          setError((e as Error).message);
        }
      }
      if (alive) timer = window.setTimeout(() => void read(), 15000);
    }
    void read();
    return () => {
      alive = false;
      window.clearTimeout(timer);
    };
  }, [path, epoch]);
  useEffect(() => {
    if (!isDraft) return;
    let alive = true;
    let timer: number;
    const poll = async () => {
      try {
        const value = await call<Checks>(`${path}/checks`);
        if (alive) setChecks(value);
      } catch (e) {
        if (alive) setError((e as Error).message);
      } finally {
        if (alive) timer = window.setTimeout(() => void poll(), 4500);
      }
    };
    void poll();
    return () => {
      alive = false;
      window.clearTimeout(timer);
    };
  }, [path, isDraft, app?.agent?.revision, epoch]);
  useEffect(() => {
    if (app?.status !== 'DISBURSED') return;
    let alive = true;
    call<{ status: string }>(`${path}/loan`)
      .then((r) => {
        if (alive) setLoan(r.status === 'CLOSED' ? 'Закрыт' : 'Действует');
      })
      .catch((e) => {
        if (alive) setError(e.message);
      });
    return () => {
      alive = false;
    };
  }, [app?.status, path]);
  const mutate = useCallback(
    async (fn: () => Promise<void>) => {
      setBusy(true);
      setError('');
      try {
        await fn();
        refresh();
      } catch (e) {
        setError((e as Error).message);
      } finally {
        setBusy(false);
      }
    },
    [refresh],
  );
  async function action(name: string) {
    const a = await call<Application>(`${path}/${name}`, 'POST');
    setApp(a);
    setEdit(undefined);
  }
  if (!app)
    return error ? (
      <p role="alert">
        {error} <button onClick={() => reload((v) => v + 1)}>Повторить</button>
      </p>
    ) : (
      <MascotLoader title="Загружаем заявку…" />
    );
  const pending =
    !checks ||
    checks.revision !== app.agent.revision ||
    !checks.items.length ||
    checks.items.some((c) => c.isStale || c.retryPending || ['QUEUED', 'RUNNING'].includes(c.status));
  const blocked = !!checks?.items.some((c) => c.status === 'BLOCKED');
  const warning = !!checks?.items.some((c) => !c.retryPending && ['WARNING', 'FAILED'].includes(c.status));
  const sendReason = busy ? 'Дождитесь завершения операции.'
    : blocked ? 'Исправьте блокирующие замечания.'
    : pending ? 'Отправка откроется после проверки текущей редакции.'
    : warning && !ack ? 'Для отправки подтвердите предупреждения.' : '';
  const hasUpload = canUpload && (isDraft || app.status === 'NEED_INFO');
  return (
    <>
      <Link to={`/agent/clients/${inn}`}>{clientName(clients, inn)}</Link>
      <h1>Заявка {app.number}</h1>
      <section className="card">
        <StatusBadge status={app.status} />
        <AgentPlanSummary plan={app.tranches} advice={app.trancheAdvice}/>
        <h2>{app.productName}</h2>
        <p>
          {formatRub(app.amount)} · {app.termMonths} мес. · {app.purpose}
        </p>
        <h3>{app.nextStep.title}</h3>
        <p>{app.nextStep.hint}</p>
        <Hidden label="Кредитная оценка" />
        {app.infoRequest && <p>Запрос банка: {app.infoRequest.what}</p>}
        {loan && <p>Кредит: {loan}</p>}
        {app.decision?.offer && (
          <p>
            {['APPROVED', 'COUNTER_OFFER'].includes(app.status) ? 'Оферта' : 'Условия'}: {formatRub(app.decision.offer.amount)} ·{' '}
            {formatPercent(app.decision.offer.rate)} годовых. Условия принимает клиент.
          </p>
        )}
        {canPrepare && ['DRAFT', 'AWAITING_CLIENT'].includes(app.status) && (
          <button className="subtle" disabled={busy} onClick={() => setEdit(edit ? undefined : app)}>
            {edit ? 'Скрыть редактор' : 'Изменить условия'}
          </button>
        )}
        <HintPanel key={`${path}:${app.agent.revision}:${app.status}`} path={path} />
      </section>
      {canPrepare && edit && ['DRAFT', 'AWAITING_CLIENT'].includes(app.status) && (
        <>
        <ClientProfileCard key={inn} inn={inn} />
        <Editor
          key={edit.agent.revision}
          inn={inn}
          client={clientLabel(clients, inn)}
          existing={edit}
          conflicted={() => {
            setEdit(undefined);
            setChecks(undefined);
            setAckToken('');
            setError('Условия черновика изменились. Проверьте текущую редакцию перед сохранением.');
            reload(v => v + 1);
          }}
          refresh={refresh}
          updated={(a) => {
            setApp(a);
            setEdit(undefined);
            setChecks(undefined);
          }}
        />
        </>
      )}
      {isDraft && (
        <section className="card">
          <h2>Проверки черновика</h2>
          <p>Редакция {app.agent.revision}</p>
          {pending && !!checks?.items.length && (
            <StepProgress
              title="Идут проверки черновика"
              steps={checks.items.map((c) => gates[c.gate] ?? c.gate)}
              states={checks.items.map((c) => (c.isStale || c.retryPending ? 'wait' : c.status === 'RUNNING' ? 'run' : c.status === 'QUEUED' ? 'wait' : 'ok'))}
            />
          )}
          {checks?.items.length ? (
            <ul className="agent-list">
              {checks.items.map((c) => (
                <li key={c.gate}>
                  <div>
                    <strong>{gates[c.gate] ?? c.gate}</strong>
                    <small>
                      {c.isStale ? 'Устарело · прошло 24 часа' : (checksText[c.status] ?? c.status)} · {c.message}
                    </small>
                  </div>
                  {c.action &&
                    (hasUpload && ['DOCS_READY', 'TURNOVER_KNOWN'].includes(c.gate) ? (
                      <a href="#agent-upload">{c.action}</a>
                    ) : canPrepare && ['TERMS_ALLOWED', 'NO_DUPLICATE'].includes(c.gate) ? (
                      <button className="subtle" onClick={() => setEdit(app)}>
                        {c.action}
                      </button>
                    ) : c.gate === 'MANDATE_VALID' ? (
                      <Link to={`/agent/clients/${inn}`}>{c.action}</Link>
                    ) : (
                      <span>{c.action}</span>
                    ))}
                </li>
              ))}
            </ul>
          ) : (
            <InlineLoader title="Ожидаем проверки…" />
          )}
          {!!checks?.previous?.length && (
            <details>
              <summary>Устаревшие проверки редакции {checks.previous[0].revision}</summary>
              <ul>
                {checks.previous.map((c) => (
                  <li key={c.gate}>{gates[c.gate] ?? c.gate} · {c.message}</li>
                ))}
              </ul>
            </details>
          )}
          {canPrepare ? (
            <>
              <button
                className="subtle"
                disabled={busy}
                onClick={() => void mutate(async () => setChecks(await call<Checks>(`${path}/checks/retry`, 'POST')))}
              >
                Повторить проверки
              </button>
              {warning && (
                <label className="agent-check">
                  <input
                    type="checkbox"
                    checked={ack}
                    onChange={(e) => setAckToken(e.target.checked && checks ? checks.token : '')}
                  />
                  Я ознакомился с предупреждениями
                </label>
              )}
              <button className="primary"
                aria-disabled={!!sendReason}
                aria-describedby="agent-send-help"
                onClick={() => !sendReason &&
                  void mutate(async () => {
                    if (!checks) return;
                    try {
                      await action(
                        `send?expectedRevision=${checks.revision}&checkToken=${encodeURIComponent(checks.token)}&acknowledgeWarnings=${ack}`,
                      );
                    } catch (e) {
                      setAckToken('');
                      reload((v) => v + 1);
                      throw e;
                    }
                  })
                }
              >
                Отправить клиенту
              </button>
              <p id="agent-send-help" className="muted">
                {sendReason || 'Клиент проверит условия и даст согласия в своём кабинете.'}
              </p>
              <button
                className="subtle"
                disabled={busy}
                onClick={() => {
                  if (window.confirm('Удалить этот черновик?')) void mutate(() => action('cancel'));
                }}
              >
                Удалить черновик
              </button>
            </>
          ) : (
            <p>Клиент разрешил просмотр заявки. Для изменения условий и отправки нужен доступ на подготовку.</p>
          )}
        </section>
      )}
      <section className="card" id="agent-upload">
        <h2>Документы</h2>
        {app.documents.length ? (
          <ul>
            {app.documents.map((d) => (
              <li key={d.id}>{d.fileName}</li>
            ))}
          </ul>
        ) : (
          <EmptyState compact><p>Документов пока нет.</p></EmptyState>
        )}
        {hasUpload && (
          <form
            onSubmit={(e) => {
              e.preventDefault();
              if (busy || !file) return;
              const form = new FormData();
              form.append('file', file);
              form.append('kind', kind);
              const node = e.currentTarget;
              void mutate(async () => {
                const updated = await call<Application>(`${path}/documents`, 'POST', form);
                setApp(updated);
                setFile(undefined);
                node.reset();
                setKind('OTHER');
                reload((v) => v + 1);
              });
            }}
          >
            <label>
              Тип документа
              <select value={kind} onChange={(e) => setKind(e.target.value)}>
                <option value="OTHER">Документ</option>
                <option value="BANK_STATEMENT">Банковская выписка</option>
              </select>
            </label>
            <label>
              Файл до 5 МБ
              <input
                type="file"
                required
                accept=".pdf,.jpg,.jpeg,.png,.csv,.txt"
                onChange={(e) => setFile(e.target.files?.[0])}
              />
            </label>
            <button className="primary" aria-disabled={busy || !file} aria-describedby={busy || !file ? 'agent-upload-help' : undefined}
              onClick={e => { if (busy || !file) e.preventDefault(); }}>Загрузить</button>
            {(busy || !file) && <p id="agent-upload-help" className="muted">{busy ? 'Дождитесь завершения операции.' : 'Выберите файл для загрузки.'}</p>}
          </form>
        )}
      </section>
      {canPrepare && (
        <ActionLog
          inn={inn}
          app={app}
          onApplication={(a) => {
            setApp(a);
            reload((v) => v + 1);
          }}
          refresh={refresh}
        />
      )}
      <section className="card">
        <h2>История заявки</h2>
        <ol>
          {app.history.map((h, i) => (
            <li key={`${h.at}-${i}`}>
              <strong>{STATUS_LABEL[h.to]}</strong> · {h.actor} · {formatMoment(h.at)}
              {h.note && <p>{h.note}</p>}
            </li>
          ))}
        </ol>
      </section>
      {error && (
        <p className="agent-alert" role="alert">
          {error} <button onClick={() => reload((v) => v + 1)}>Обновить</button>
        </p>
      )}
    </>
  );
}
