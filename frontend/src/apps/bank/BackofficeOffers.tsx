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

/** «Возможности» менеджера: кому, что и почему предложить. Оценки риска здесь нет */
export function BackofficeOffers() {
  const { bank } = useOutletContext<BankOutletContext>();
  const manager = bank.roles.includes('manager');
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
  const rows = (data ?? []).filter((o) => (!industry || o.industry?.toLowerCase() === industry) && (!trigger || o.trigger === trigger) && (!product || o.product === product) && (!status || o.status === status));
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
  const ready = rows.filter((o) => sendable(o) && picked.has(o.id));
  const allPicked = rows.some(sendable) && rows.filter(sendable).every((o) => picked.has(o.id));
  const toggle = (id: string) => setPicked((x) => {
    const next = new Set(x);
    if (next.has(id)) next.delete(id);
    else next.add(id);
    return next;
  });
  const toggleAll = () => setPicked(allPicked ? new Set() : new Set(rows.filter(sendable).map((o) => o.id)));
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
  return (
    <main className="page">
      <div className="page-head">
        <div className="row between">
          <Typography.Title tag="h1" view="medium">
            Возможности
          </Typography.Title>
          {manager && (
            <Button view="accent" size={48} loading={busy} onClick={() => void runScan()}>
              Пересчитать
            </Button>
          )}
        </div>
        <p>Предложения по приоритету: шанс одобрения × ценность клиенту × срочность. Доход банка в приоритет не входит.</p>
      </div>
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
        <Select label="Статус" value={status} onChange={setStatus} options={Object.entries(OFFER_STATUS).map(([k, v]) => [k, v.label])} />
      </div>
      {!data && <div className="card">{error ? `Не загрузилось: ${error}` : <SkeletonRows rows={4} label="Загружаем…" />}</div>}
      {data && rows.length === 0 && (
        <div className="card">
          <EmptyState compact>
            <p>По этому фильтру предложений нет. Нажмите «Пересчитать» или снимите фильтр.</p>
          </EmptyState>
        </div>
      )}
      {manager && rows.some(sendable) && (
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
                <Button view="accent" size={40} loading={sending} onClick={() => void sendPicked()}>
                  {`Показать клиентам (${ready.length})`}
                </Button>
              </span>
            </>
          ) : (
            <span className="muted">Отметьте предложения слева, чтобы показать их нескольким клиентам сразу</span>
          )}
        </div>
      )}
      {rows.length > 0 && (
        <section className="card table-scroll" tabIndex={0} role="region" aria-label="Предложения">
          <table className="table">
            <thead>
              <tr>
                {manager && (
                  <th className="offers-pick">
                    <input type="checkbox" aria-label="Выбрать все новые" checked={allPicked} disabled={!rows.some(sendable)} onChange={toggleAll} />
                  </th>
                )}
                <th className="num">Приоритет</th>
                <th>Клиент</th>
                <th>Предложение</th>
                <th>Почему сейчас</th>
                <th>Статус</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((o) => (
                <tr key={o.id} className={`clickable${selected === o.id ? ' on' : ''}`} onClick={() => setSelected(o.id)}>
                  {manager && (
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
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      )}
      {selected && <CardPanel key={selected} id={selected} manager={manager} onChanged={() => void reload()} close={() => setSelected(null)} />}
      <Campaigns canLaunch={bank.isMarketing} />
      <Funnel />
    </main>
  );
}

const num = (v: number) => v.toLocaleString('ru-RU', { maximumFractionDigits: 2 });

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

function CardPanel({ id, manager, onChanged, close }: { id: string; manager: boolean; onChanged: () => void; close: () => void }) {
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
      {manager && <Hidden label="Вероятность дефолта" who="кредитному аналитику банка" />}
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
      {manager && <div className="row">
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
        <GatedButton view="secondary" size={48} reason={['NEW', 'SENT', 'VIEWED'].includes(offer.status) ? null : 'Уже закрыто'} onClick={() => void run(offersApi.withdraw(id))}>
          Отозвать
        </GatedButton>
      </div>}
      {manager && data.agents.length === 0 && <p className="small muted">Передать агенту нельзя: действующего доступа к клиенту ни у кого нет.</p>}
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

function Funnel() {
  const { data } = usePolled('offer-metrics', () => offersApi.metrics(), 20_000);
  if (!data) return null;
  const pct = (v: number | null | undefined) => (v === null || v === undefined ? '—' : formatPercent(v));
  const table = (title: string, rows: FunnelRow[]) =>
    rows.length > 0 && (
      <div className="table-scroll" tabIndex={0} role="region" aria-label={title}>
        <table className="table">
          <thead>
            <tr>
              <th>{title}</th>
              <th className="num">Рассчитано</th>
              <th className="num">Отправлено</th>
              <th className="num">Просмотрено</th>
              <th className="num">Заявка</th>
              <th className="num">Одобрено</th>
              <th className="num">Выдано</th>
              <th className="num">Сумма</th>
              <th className="num">Медиана до заявки, дней</th>
            </tr>
          </thead>
          <tbody>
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
        </table>
      </div>
    );
  return (
    <section className="card loan-pay">
      <h3>Воронка</h3>
      {table('Всего', [data.total])}
      {table('Канал', data.byChannel)}
      {table('Повод', data.byTrigger)}
      {table('Продукт', data.byProduct)}
      <p>
        Эффект: <b>{data.effect === undefined ? 'данных мало' : pct(data.effect)}</b>. {data.effectNote}. Показали {data.shownCompanies} компаниям, в контроле {data.controlCompanies}.
      </p>
      <p>
        Кредитов по предложениям: {data.loansFromOffers}, из них с просрочкой: {data.loansFromOffersOverdue}.
      </p>
      {data.dismissReasons.length > 0 && <p>Почему неинтересно: {data.dismissReasons.map((r) => `${r.reason} — ${r.count}`).join('; ')}.</p>}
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
