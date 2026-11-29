import { Button } from '@alfalab/core-components/button';
import { Status } from '@alfalab/core-components/status';
import { Typography } from '@alfalab/core-components/typography';
import { useEffect, useRef, useState } from 'react';
import { useOutletContext } from 'react-router-dom';
import { offersApi, type Campaign, type FunnelRow, type ManagerOffer, type OfferCard, type OfferTrigger } from '../../shared/api/offers';
import { INDUSTRY_LABEL } from '../../shared/domain/types';
import { GatedButton } from '../../shared/access/Gated';
import { Hidden } from '../../shared/access/Hidden';
import { usePolled } from '../../shared/ui/LoanBits';
import { companyName } from '../../shared/domain/loans';
import { OFFER_STATUS, TRIGGER_LABEL, formatUntil, share } from '../../shared/domain/offers';
import { formatPercent, formatRub, formatRubShort } from '../../shared/domain/money';
import type { BankOutletContext } from './bankContext';
import { EmptyState, InlineLoader, SkeletonRows } from '../../shared/ui/Loading';

const PRODUCTS: Array<[string, string]> = [
  ['OVERDRAFT', 'Овердрафт'],
  ['EXPRESS', 'Экспресс-кредит'],
  ['GROWTH', 'Кредит на развитие'],
  ['SECURED', 'Инвестиционный под залог'],
];

function isWithClient(o: ManagerOffer) {
  return (o.status === 'SENT' || o.status === 'VIEWED') && (o.channel === 'CLIENT' || o.channel === 'CAMPAIGN')
    && !o.control && Date.parse(o.validUntil) > Date.now();
}

/** «Возможности»: кому, что и почему предложить. Показывают клиентам менеджер и кредитный аналитик; оценки риска в предложении нет */
export function BackofficeOffers() {
  const { bank } = useOutletContext<BankOutletContext>();
  const canSend = bank.isManager || bank.isUnderwriter;
  // Менеджер продаж не видит PD — подсказываем, у кого она; аналитик видит её в карточке заявки
  const pdHidden = bank.isManager && !bank.isUnderwriter;
  const { data, error, reload } = usePolled('bank-offers', () => offersApi.all(), 8000);
  const [trigger, setTrigger] = useState('');
  const [product, setProduct] = useState('');
  const [status, setStatus] = useState('NEW');
  const [industry, setIndustry] = useState('');
  const [selected, setSelected] = useState<string | null>(null);
  const [scan, setScan] = useState<string[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState<string | null>(null);
  const [picked, setPicked] = useState<Set<string>>(new Set());
  const [sending, setSending] = useState(false);
  const [sent, setSent] = useState<string | null>(null);
  const [pendingOne, setPendingOne] = useState<string | null>(null);
  const [limit, setLimit] = useState(PAGE);
  // Другой фильтр — снова с первой страницы
  useEffect(() => setLimit(PAGE), [trigger, industry, product, status]);
  const filtered = (data ?? []).filter((o) => (!industry || o.industry?.toLowerCase() === industry) && (!trigger || o.trigger === trigger) && (!product || o.product === product));
  const withClient = filtered.filter(isWithClient);
  const rows = status === 'WITH_CLIENT' ? withClient : filtered.filter((o) => !status || o.status === status);
  const runScan = async () => {
    setBusy(true);
    setNote(null);
    try {
      const result = await offersApi.scan();
      setScan(result.map((r) => `${companyName(r.inn)}: ${r.created > 0 ? `предложений ${r.created}` : 'нет предложений'}${r.skipped.length ? ` · ${r.skipped.map((s) => `${s.product ? `${PRODUCTS.find(([c]) => c === s.product)?.[1]}: ` : ''}${s.reason}`).join('; ')}` : ''}`));
      await reload();
    } catch (e) {
      setNote((e as Error).message);
    } finally {
      setBusy(false);
    }
  };
  // Отправить можно только новое и не из контрольной группы
  const sendable = (o: ManagerOffer) => o.status === 'NEW' && !o.control;
  // Длинный список — по страницам: отметка «все» берёт только видимые строки
  const shown = rows.slice(0, limit);
  const ready = rows.filter((o) => sendable(o) && picked.has(o.id));
  const allPicked = shown.some(sendable) && shown.filter(sendable).every((o) => picked.has(o.id));
  const toggle = (id: string) => setPicked((x) => {
    const next = new Set(x);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    return next;
  });
  const toggleAll = () => setPicked(allPicked ? new Set() : new Set(shown.filter(sendable).map((o) => o.id)));
  const sendPicked = async () => {
    setSending(true);
    setSent(null);
    setNote(null);
    const failed: string[] = [];
    const done: ManagerOffer[] = [];
    for (const o of ready) {
      try {
        await offersApi.send(o.id);
        done.push(o);
      } catch (e) {
        failed.push(`${o.companyName ?? companyName(o.companyInn)}: ${(e as Error).message}`);
      }
    }
    const clients = new Set(done.map((o) => o.companyInn)).size;
    setSent(done.length > 0 ? `Показано клиентам: ${clients}, предложений: ${done.length}. Они увидят их в кабинете.` : null);
    if (failed.length) setNote(`Не отправлено: ${failed.join('; ')}`);
    setPicked(new Set());
    setSending(false);
    await reload();
  };
  const changeOne = async (o: ManagerOffer, action: 'send' | 'withdraw') => {
    if (pendingOne || sending) return;
    setPendingOne(o.id);
    setSent(null);
    setNote(null);
    try {
      await offersApi[action](o.id);
      const result = action === 'send' ? 'показано в кабинете клиента' : 'отозвано';
      setSent(`${o.companyName ?? companyName(o.companyInn)}: предложение «${o.productName}» ${result}.`);
      if (action === 'withdraw') setSelected(current => current === o.id ? null : current);
      setPicked((x) => {
        const next = new Set(x);
        next.delete(o.id);
        return next;
      });
    } catch (e) {
      setNote(`${o.companyName ?? companyName(o.companyInn)}: ${(e as Error).message}`);
    } finally {
      await reload();
      setPendingOne(null);
    }
  };
  const all = data ?? [];
  const count = (...statuses: string[]) => all.filter((o) => statuses.includes(o.status)).length;
  const fresh = all.filter(sendable);
  return (
    <main className="page">
      <div className="page-head">
        <div className="row between">
          <Typography.Title tag="h1" view="medium">
            Возможности
          </Typography.Title>
          {canSend && (
            <Button view="secondary" size={48} loading={busy} onClick={() => void runScan()}>
              Пересчитать
            </Button>
          )}
        </div>
        <p>Кому, что и почему предложить сейчас. Приоритет — шанс одобрения × ценность клиенту × срочность; доход банка в него не входит.</p>
      </div>
      {data && (
        <div className="bo-queue-kpis offers-kpis">
          <Kpi label="Можно показать" value={String(fresh.length)} note={`клиентов: ${new Set(fresh.map((o) => o.companyInn)).size}`} />
          <Kpi label="Показано клиентам" value={String(count('SENT', 'VIEWED', 'APPLIED', 'DISBURSED', 'DISMISSED', 'DECLINED', 'RENEWAL_REQUESTED'))} note={`просмотрели: ${count('VIEWED', 'APPLIED', 'DISBURSED')}`} />
          <Kpi label="Подали заявку" value={String(count('APPLIED', 'DISBURSED'))} note={`выдано: ${count('DISBURSED')}`} />
          <Kpi label="Неинтересно" value={String(count('DISMISSED'))} note="клиент отказался — повторно не беспокоим" />
        </div>
      )}
      {note && (
        <p className="loan-bad" role="alert">
          {note}
        </p>
      )}
      {sent && (
        <p className="loan-ok" role="status">
          {sent}
        </p>
      )}
      {scan && (
        <details className="card" open>
          <summary>Результат расчёта</summary>
          <ul className="loan-requests">
            {scan.map((s) => (
              <li key={s}>{s}</li>
            ))}
          </ul>
        </details>
      )}
      <div className="row" style={{ margin: '12px 0' }}>
        <Select label="Повод" value={trigger} onChange={setTrigger} options={Object.entries(TRIGGER_LABEL)} />
        <Select label="Отрасль" value={industry} onChange={setIndustry} options={Object.entries(INDUSTRY_LABEL)} />
        <Select label="Продукт" value={product} onChange={setProduct} options={PRODUCTS} />
        <Select label="Статус" value={status} onChange={setStatus} options={[
          ['WITH_CLIENT', `У клиентов · ${withClient.length}`],
          ...Object.entries(OFFER_STATUS).filter(([k]) => k === status || count(k) > 0).map(([k, v]): [string, string] => [k, `${v.label} · ${count(k)}`]),
        ]} />
      </div>
      {!data && <div className="card offers-empty">{error ? `Не загрузилось: ${error}` : <SkeletonRows rows={4} label="Загружаем…" />}</div>}
      {data && rows.length === 0 && (
        <div className="card offers-empty">
          <EmptyState compact pose="inspect" action={status === 'NEW' && withClient.length > 0 && (
            <Button view="secondary" size={40} onClick={() => setStatus('WITH_CLIENT')}>Открыть предложения у клиентов</Button>
          )}>
            <p>{status === 'NEW' ? 'Новых предложений по выбранным фильтрам нет.' : 'По выбранным фильтрам предложений нет.'}</p>
          </EmptyState>
        </div>
      )}
      {canSend && rows.some(sendable) && (
        <div className="offers-bulk" role="toolbar" aria-label="Отправка выбранных">
          {ready.length ? (
            <>
              <span>
                Выбрано предложений: <b>{ready.length}</b>, клиентов: <b>{new Set(ready.map((o) => o.companyInn)).size}</b>
              </span>
              <span className="row">
                <Button view="secondary" size={40} disabled={sending} onClick={() => setPicked(new Set())}>
                  Снять выбор
                </Button>
                <Button view="accent" size={40} loading={sending} disabled={pendingOne !== null} onClick={() => void sendPicked()}>
                  {`Показать клиентам (${ready.length})`}
                </Button>
              </span>
            </>
          ) : (
            <span className="muted">Отметьте предложения слева, чтобы показать их нескольким клиентам сразу, или нажмите «Показать» в строке</span>
          )}
        </div>
      )}
      {rows.length > 0 && (
        <section className="card table-scroll" tabIndex={0} role="region" aria-label="Предложения">
          <table className="table">
            <thead>
              <tr>
                {canSend && (
                  <th className="offers-pick">
                    <input type="checkbox" aria-label="Выбрать все новые" checked={allPicked} disabled={!shown.some(sendable)} onChange={toggleAll} />
                  </th>
                )}
                <th className="num">Приоритет</th>
                <th>Клиент</th>
                <th>Предложение</th>
                <th>Почему сейчас</th>
                <th>Статус</th>
                {canSend && <th className="offers-act" aria-label="Действие" />}
              </tr>
            </thead>
            <tbody>
              {shown.map((o) => (
                <tr key={o.id} className={`clickable${selected === o.id ? ' on' : ''}`} onClick={() => setSelected(o.id)}>
                  {canSend && (
                    <td className="offers-pick" onClick={(e) => e.stopPropagation()}>
                      <input type="checkbox" aria-label={`Выбрать: ${o.companyName ?? companyName(o.companyInn)}, ${o.productName}`} checked={picked.has(o.id)} disabled={!sendable(o)} onChange={() => toggle(o.id)} />
                    </td>
                  )}
                  <td className="num">
                    {num(o.priority)}
                    <div className="small muted">
                      {num(o.priorityParts.chance)} × {num(o.priorityParts.value)} × {num(o.priorityParts.urgency)}
                    </div>
                  </td>
                  <th scope="row">
                    <button type="button" className="link-btn" onClick={() => setSelected(o.id)}>
                      {o.companyName ?? companyName(o.companyInn)}
                    </button>
                  </th>
                  <td>
                    {o.productName}, {formatRubShort(o.amount)} под {formatPercent(o.rate)}
                    {o.needsAnalyst && <div className="small muted">решит аналитик</div>}
                  </td>
                  <td>
                    {TRIGGER_LABEL[o.trigger]}
                    <div className="small muted">{o.reasons[0]}</div>
                  </td>
                  <td>
                    <OfferBadge offer={o} />
                  </td>
                  {canSend && (
                    <td className="offers-act" onClick={(e) => e.stopPropagation()}>
                      {sendable(o) && (
                        <Button view="secondary" size={32} loading={pendingOne === o.id} disabled={sending || pendingOne !== null} onClick={() => void changeOne(o, 'send')}>
                          Показать
                        </Button>
                      )}
                      {(o.status === 'SENT' || o.status === 'VIEWED') && (
                        <Button view="secondary" size={32} loading={pendingOne === o.id} disabled={sending || pendingOne !== null} onClick={() => void changeOne(o, 'withdraw')}>
                          Отозвать
                        </Button>
                      )}
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
          {rows.length > shown.length && (
            <div className="row offers-more">
              <Button view="secondary" size={40} onClick={() => setLimit(limit + PAGE)}>
                {`Показать ещё ${Math.min(PAGE, rows.length - shown.length)}`}
              </Button>
              <span className="small muted">
                Показано {shown.length} из {rows.length}, по убыванию приоритета
              </span>
            </div>
          )}
        </section>
      )}
      {selected && <CardPanel key={selected} id={selected} canSend={canSend} pdHidden={pdHidden}
        onWithdraw={o => void changeOne(o, 'withdraw')} pendingAction={pendingOne !== null || sending}
        onChanged={() => void reload()} close={() => setSelected(null)} />}
      <Campaigns canLaunch={bank.isMarketing} />
      <Funnel />
    </main>
  );
}

const PAGE = 20;

const num = (v: number) => v.toLocaleString('ru-RU', { maximumFractionDigits: 2 });

function Kpi({ label, value, note }: { label: string; value: string; note?: string }) {
  return (
    <div className="card">
      <div className="label">{label}</div>
      <div className="kpi">{value}</div>
      {note && <div className="small muted">{note}</div>}
    </div>
  );
}

function OfferBadge({ offer }: { offer: ManagerOffer }) {
  return (
    <>
      <Status color={OFFER_STATUS[offer.status].tone} view="soft">
        {OFFER_STATUS[offer.status].label}
      </Status>
      {offer.control && <div className="small muted">контрольная группа</div>}
      {offer.dismissReason && <div className="small muted">{offer.dismissReason}</div>}
    </>
  );
}

function Select({ label, value, onChange, options }: { label: string; value: string; onChange: (v: string) => void; options: Array<[string, string]> }) {
  return (
    <label className="loan-field">
      <span className="label">{label}</span>
      <select value={value} onChange={(e) => onChange(e.target.value)}>
        <option value="">все</option>
        {options.map(([v, l]) => (
          <option key={v} value={v}>
            {l}
          </option>
        ))}
      </select>
    </label>
  );
}

function CardPanel({ id, canSend, pdHidden, onChanged, onWithdraw, pendingAction, close }: {
  id: string; canSend: boolean; pdHidden: boolean; onChanged(): void;
  onWithdraw(offer: ManagerOffer): void; pendingAction: boolean; close(): void;
}) {
  const { data, error, reload } = usePolled<OfferCard>(id, () => offersApi.card(id), 10_000);
  const [problem, setProblem] = useState<string | null>(null);
  const ref = useRef<HTMLDivElement>(null);
  // Карточка открывается под длинной таблицей: показываем её сразу
  useEffect(() => {
    ref.current?.scrollIntoView({ behavior: 'smooth', block: 'start' });
  }, [id, !!data]);
  if (!data) return <div className="card" ref={ref}>{error ?? <InlineLoader title="Загружаем карточку…" />}</div>;
  const { offer } = data;
  const run = (call: Promise<unknown>) =>
    call
      .then(() => {
        setProblem(null);
        onChanged();
        return reload();
      })
      .catch((e: Error) => setProblem(e.message));
  const open = offer.status === 'NEW';
  const reason = offer.control ? 'Контрольная группа: не показываем' : open ? null : 'Уже отправлено или закрыто';
  return (
    <section className="card loan-pay offers-card" aria-label="Карточка предложения" ref={ref}>
      <div className="row between">
        <h3>
          {offer.companyName ?? companyName(offer.companyInn)} — {offer.productName}, {formatRubShort(offer.amount)}
        </h3>
        <button type="button" className="link-btn" onClick={close}>
          Закрыть
        </button>
      </div>
      <p>
        {TRIGGER_LABEL[offer.trigger]}. Платёж {formatRub(offer.monthlyPayment)} в месяц, действует до {formatUntil(offer.validUntil)}. <OfferBadge offer={offer} />
      </p>
      {pdHidden && <Hidden label="Вероятность дефолта" who="кредитному аналитику банка" />}
      <div className="grid-2">
        <div>
          <h4>Аргументы</h4>
          <ul>
            {data.arguments.map((a) => (
              <li key={a}>{a}</li>
            ))}
          </ul>
        </div>
        <div>
          <h4>Если возражает</h4>
          <dl>
            {data.objections.map((o) => (
              <div key={o.objection}>
                <dt>
                  <b>«{o.objection}»</b>
                </dt>
                <dd style={{ margin: '2px 0 8px' }}>{o.answer}</dd>
              </div>
            ))}
          </dl>
        </div>
      </div>
      {problem && (
        <p className="loan-bad" role="alert">
          {problem}
        </p>
      )}
      {canSend && <div className="row">
        <GatedButton view="accent" size={48} reason={reason} onClick={() => void run(offersApi.send(id))}>
          Показать клиенту
        </GatedButton>
        {data.agents.map((a) => (
          <GatedButton key={a.agentId} view="secondary" size={48} reason={reason} onClick={() => void run(offersApi.assign(id, a.agentId))}>
            {`Передать: ${a.name}`}
          </GatedButton>
        ))}
        <GatedButton view="secondary" size={48} reason={reason} onClick={() => void run(offersApi.postpone(id, 7))}>
          Отложить на неделю
        </GatedButton>
        <GatedButton view="secondary" size={48} disabled={pendingAction} reason={['NEW', 'SENT', 'VIEWED'].includes(offer.status) ? null : 'Уже закрыто'} onClick={() => onWithdraw(offer)}>
          Отозвать
        </GatedButton>
      </div>}
      {canSend && data.agents.length === 0 && <p className="small muted">Передать агенту нельзя: действующего доступа к клиенту ни у кого нет.</p>}
      {data.result && (
        <p>
          Заявка: {data.result.status}
          {data.result.amount ? `, ${formatRubShort(data.result.amount)}` : ''}. {data.result.explanation}
        </p>
      )}
      {data.history.length > 0 && (
        <>
          <h4>История контактов</h4>
          <ul className="loan-requests">
            {data.history.map((h) => (
              <li key={h.id}>
                {new Date(h.createdAt).toLocaleDateString('ru-RU')} · {h.productName}, {formatRubShort(h.amount)} — {OFFER_STATUS[h.status].label}
                {h.sentBy && ` · отправил(а) ${h.sentBy}`}
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

/** Кампании: сегмент → предпросмотр → запуск → остановка. Запускает маркетинг */
function Campaigns({ canLaunch }: { canLaunch: boolean }) {
  const { data, reload } = usePolled('campaigns', () => offersApi.campaigns(), 15_000);
  const [name, setName] = useState('');
  const [product, setProduct] = useState('');
  const [trigger, setTrigger] = useState('');
  const [note, setNote] = useState<string | null>(null);
  const [preview, setPreview] = useState<Record<string, string>>({});
  const run = (call: Promise<unknown>) =>
    call
      .then(() => {
        setNote(null);
        return reload();
      })
      .catch((e: Error) => setNote(e.message));
  return (
    <section className="card loan-pay">
      <h3>Кампании</h3>
      <div className="row">
        <label className="loan-field">
          <span className="label">Название</span>
          <input value={name} maxLength={100} onChange={(e) => setName(e.target.value)} />
        </label>
        <Select label="Продукт" value={product} onChange={setProduct} options={PRODUCTS} />
        <Select label="Повод" value={trigger} onChange={setTrigger} options={Object.entries(TRIGGER_LABEL)} />
        <GatedButton
          view="secondary"
          size={48}
          reason={name.trim() ? null : 'Введите название'}
          onClick={() => void run(offersApi.createCampaign({ name, product: product || undefined, trigger: (trigger as OfferTrigger) || undefined, minPriority: 0 }).then(() => setName('')))}
        >
          Создать
        </GatedButton>
      </div>
      {note && (
        <p className="loan-bad" role="alert">
          {note}
        </p>
      )}
      <ul className="loan-requests">
        {(data ?? []).map((c: Campaign) => (
          <li key={c.id}>
            <b>{c.name}</b> — {c.product ? PRODUCTS.find(([p]) => p === c.product)?.[1] : 'все продукты'}
            {c.trigger && `, ${TRIGGER_LABEL[c.trigger]}`} · {{ DRAFT: 'черновик', RUNNING: `запущена, отправлено ${c.sent}`, STOPPED: `остановлена, отправлено ${c.sent}` }[c.status]} {preview[c.id] && <span className="muted">· {preview[c.id]}</span>}
            <div className="row" style={{ marginTop: 6 }}>
              {c.status === 'DRAFT' && (
                <>
                  <Button
                    view="secondary"
                    size={40}
                    onClick={() =>
                      void offersApi
                        .previewCampaign(c.id)
                        .then((p) => setPreview((x) => ({ ...x, [c.id]: `клиентов ${p.companies}, предложений ${p.offers}; отсеет частота ${p.excludedByFrequency}, контрольная группа ${p.excludedByControl}` })))
                        .catch((e: Error) => setNote(e.message))
                    }
                  >
                    Кому уйдёт
                  </Button>
                  {canLaunch && <Button view="secondary" size={40} onClick={() => void run(offersApi.launchCampaign(c.id))}>
                    Запустить
                  </Button>}
                </>
              )}
              {canLaunch && c.status === 'RUNNING' && (
                <Button view="secondary" size={40} onClick={() => void run(offersApi.stopCampaign(c.id))}>
                  Остановить
                </Button>
              )}
            </div>
          </li>
        ))}
      </ul>
    </section>
  );
}

/** Воронка: шаги «рассчитано → выдано» крупно, разрезы по поводу, продукту и каналу — по раскрытию */
function Funnel() {
  const { data } = usePolled('offer-metrics', () => offersApi.metrics(), 20_000);
  if (!data) return null;
  const pct = (v: number | null | undefined) => (v === null || v === undefined ? '—' : formatPercent(v));
  const t = data.total;
  const steps: Array<[string, number, string?]> = [
    ['Рассчитано', t.calculated],
    ['Показано', t.sent, pct(share(t.sent, t.calculated))],
    ['Просмотрено', t.viewed, pct(share(t.viewed, t.sent))],
    ['Заявка', t.applied, pct(share(t.applied, t.sent))],
    ['Одобрено', t.approved],
    ['Выдано', t.disbursed, t.disbursedAmount ? formatRubShort(t.disbursedAmount) : undefined],
  ];
  const groups: Array<[string, FunnelRow[]]> = [
    ['Повод', data.byTrigger],
    ['Продукт', data.byProduct],
    ['Канал', data.byChannel],
  ];
  return (
    <section className="card loan-pay offers-funnel">
      <h3>Воронка предложений</h3>
      <ol className="offers-steps">
        {steps.map(([label, value, note]) => (
          <li key={label}>
            <span className="label">{label}</span>
            <b className="kpi">{value}</b>
            {note && <span className="small muted">{note}</span>}
          </li>
        ))}
      </ol>
      <p className="small muted">
        Эффект: <b>{data.effect === undefined ? 'данных мало' : pct(data.effect)}</b>. {data.effectNote}. Показали {data.shownCompanies} компаниям, в контроле {data.controlCompanies}. Кредитов по
        предложениям: {data.loansFromOffers}, с просрочкой: {data.loansFromOffersOverdue}.
        {data.dismissReasons.length > 0 && <> Почему неинтересно: {data.dismissReasons.map((r) => `${r.reason} — ${r.count}`).join('; ')}.</>}
      </p>
      <details>
        <summary>По поводам, продуктам и каналам</summary>
        <div className="table-scroll" tabIndex={0} role="region" aria-label="Воронка по разрезам">
          <table className="table">
            <thead>
              <tr>
                <th>Разрез</th>
                <th className="num">Рассчитано</th>
                <th className="num">Показано</th>
                <th className="num">Просмотрено</th>
                <th className="num">Заявка</th>
                <th className="num">Одобрено</th>
                <th className="num">Выдано</th>
                <th className="num">Сумма</th>
                <th className="num">Дней до заявки</th>
              </tr>
            </thead>
            {groups
              .filter(([, rows]) => rows.length > 0)
              .map(([title, rows]) => (
                <tbody key={title}>
                  <tr className="offers-group">
                    <th colSpan={9} scope="rowgroup">
                      {title}
                    </th>
                  </tr>
                  {rows.map((r) => (
                    <tr key={r.key}>
                      <th scope="row">{LABELS[r.key] ?? r.key}</th>
                      <td className="num">{r.calculated}</td>
                      <td className="num">{r.sent}</td>
                      <td className="num">{r.viewed}</td>
                      <td className="num">
                        {r.applied} <span className="small muted">{pct(share(r.applied, r.sent))}</span>
                      </td>
                      <td className="num">{r.approved}</td>
                      <td className="num">{r.disbursed}</td>
                      <td className="num">{formatRubShort(r.disbursedAmount)}</td>
                      <td className="num">{r.medianDaysToApply == null ? '—' : r.medianDaysToApply.toLocaleString('ru-RU', { maximumFractionDigits: 1 })}</td>
                    </tr>
                  ))}
                </tbody>
              ))}
          </table>
        </div>
      </details>
    </section>
  );
}

const LABELS: Record<string, string> = {
  Client: 'Кабинет клиента',
  Agent: 'Агент',
  Campaign: 'Кампания',
  CashGap: 'Кассовый разрыв',
  LoanHalfRepaid: 'Кредит погашен наполовину',
  LoanClosed: 'Кредит закрыт',
  RevenueGrowth: 'Выручка выросла',
  LimitExpiring: 'Лимит заканчивается',
  RejectionLifted: 'Причина отказа снята',
  Regular: 'Обороты позволяют',
};
