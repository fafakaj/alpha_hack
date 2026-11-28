import { useCallback, useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { Typography } from '@alfalab/core-components/typography';
import { aiAgentApi, api, ApiError, type AiAgentOverview, type AiAgentReply, type DossierField } from '../../shared/api/client';
import { requestId } from '../../shared/api/requestId';
import { sendFeedEvents } from '../../shared/domain/feed';
import { formatDate, formatRub } from '../../shared/domain/money';
import { STATUS_LABEL } from '../../shared/domain/status';
import type { LoanApplication } from '../../shared/domain/types';
import { useStore } from '../../shared/state/store';
import { usePersona } from '../../shared/state/usePersona';
import { SendIcon } from '../../shared/ui/Icons';
import { Mascot, MascotFace } from '../../shared/ui/Mascot';
import { StepProgress, useTickingStep } from '../../shared/ui/Loading';
import { OwnDraftPanel } from './OwnDraftPanel';
import './aiagent.css';

interface Message {
  role: 'user' | 'assistant';
  content: string;
  file?: string;
  steps?: string[];
  source?: string;
}

const SUGGESTIONS = ['Нужно 2 млн на оборудование на 24 месяца', 'Не хватает денег на зарплату в следующем месяце', 'Нужно 800 тыс на закупку товара'];
/** Предел сообщения — как на сервере (AiAgentGuard.MaxMessageLength) */
const MAX_MESSAGE = 500;
const percent = (rate: number) => `${(rate * 100).toLocaleString('ru-RU', { maximumFractionDigits: 2 })}%`;

/** Черновик досье компании живёт между визитами: id храним в браузере, само досье — на сервере */
const draftKey = (inn: string) => `ai-agent-draft:${inn}`;

/**
 * ИИ-ассистент банка вместо агента-посредника. Клиент пишет, что нужно, и прикладывает выписку; агент находит пробелы,
 * задаёт вопросы и собирает досье — черновик заявки. Отправляет клиент сам, с согласиями. Банк не платит агенту 0,5% —
 * и на время акции возвращает их клиенту после выдачи.
 */
export function AiAgent() {
  const { persona } = usePersona();
  const inn = persona.company.inn;
  const { applications, refresh } = useStore();
  const [draftId, setDraftId] = useState(() => localStorage.getItem(draftKey(inn)) ?? requestId());
  const [reply, setReply] = useState<AiAgentReply>();
  const [overview, setOverview] = useState<AiAgentOverview>();
  const [messages, setMessages] = useState<Message[]>([]);
  const [input, setInput] = useState('');
  const [file, setFile] = useState<File>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const listRef = useRef<HTMLDivElement>(null);
  const fileRef = useRef<HTMLInputElement>(null);
  const started = useRef(false);
  const step = useTickingStep(3, 1400, busy);

  // Черновик из хранилища — то, что видит кабинет: после «Отправить в банк» он уже не черновик
  const draft: LoanApplication | undefined = applications.find((a) => a.id === draftId) ?? reply?.draft;
  const sent = draft && draft.status !== 'DRAFT';

  // Заявки через ассистента — из хранилища: оно опрашивает сервер, и решение банка появляется без перезагрузки
  const aiApps = applications.filter((a) => a.source === 'ai_agent' && a.status !== 'DRAFT').sort((a, b) => b.createdAt - a.createdAt);
  const statuses = aiApps.map((a) => `${a.id}:${a.status}`).join('|');

  const loadOverview = useCallback(() => aiAgentApi.overview(inn).then(setOverview).catch(() => undefined), [inn]);
  // Сменился статус (выдача начисляет возврат) — перечитываем условия и возвраты
  useEffect(() => void loadOverview(), [loadOverview, sent, statuses]);

  // Сохранённое досье: подтягиваем, что уже собрано. Нет или уже отправлено — начинаем новое
  useEffect(() => {
    localStorage.setItem(draftKey(inn), draftId);
    let alive = true;
    aiAgentApi.dossier(inn, draftId).then((r) => {
      if (!alive) return;
      setReply(r);
      if (r.draft) setMessages([{ role: 'assistant', content: 'Продолжим с того места, где остановились. Досье справа — напишите, если что-то поменять.' }]);
    }).catch(() => alive && setDraftId(requestId()));
    return () => { alive = false; };
  }, [inn, draftId]);

  useEffect(() => {
    listRef.current?.scrollTo({ top: listRef.current.scrollHeight, behavior: 'smooth' });
  }, [messages, busy]);

  async function say(text: string, attach = file) {
    const message = text.trim();
    if ((!message && !attach) || busy || message.length > MAX_MESSAGE) return;
    setMessages((m) => [...m, { role: 'user', content: message, file: attach?.name }]);
    setInput('');
    setError('');
    setBusy(true);
    try {
      // 409 — одновременная запись в хранилище (уведомления, лента): досье не сохранилось, повторяем один раз
      const r = await aiAgentApi.say(inn, draftId, message, attach)
        .catch((e) => e instanceof ApiError && e.status === 409 ? aiAgentApi.say(inn, draftId, message, attach) : Promise.reject(e));
      // «Начал заявку» — для воронки пилота, как у формы. После ответа: вместе с сообщением запись ленты давала 409
      if (!started.current) { started.current = true; sendFeedEvents(inn, [{ cardId: 'start-aiagent', kind: 'START' }]); }
      setReply(r);
      // Файл остаётся у клиента, пока досье не создано: приложим его со следующим сообщением
      if (!attach || r.file?.attached || r.file?.problem) setFile(undefined);
      setMessages((m) => [...m, {
        role: 'assistant',
        content: r.text,
        steps: r.steps,
        source: r.mode === 'guard' ? 'Сообщение не о кредите — модель не вызывалась, досье не менялось'
          : r.mode === 'llm' && r.model ? `Сообщение разобрала модель ${r.model}, суммы и условия посчитал банк` : 'Разбор по правилам банка',
      }]);
      if (r.draft) await refresh();
    } catch (e) {
      setMessages((m) => [...m, { role: 'assistant', content: `Не получилось: ${(e as Error).message}` }]);
    } finally {
      setBusy(false);
    }
  }

  async function demoStatement() {
    try {
      const blob = await api.demoStatement(inn);
      const f = new File([blob], `kl_to_1c_${inn}.txt`, { type: 'text/plain' });
      setFile(f);
      await say('', f);
    } catch (e) { setError((e as Error).message); }
  }

  function startOver() {
    setMessages([]);
    setReply(undefined);
    setFile(undefined);
    setDraftId(requestId());
  }

  const promo = overview?.promo;
  const cashback = draft?.cashbackExpected ?? reply?.cashback?.expected;
  const dossier = reply?.dossier ?? [];
  const missing = dossier.filter((f) => f.missing).length;
  const length = input.trim().length;
  const tooLong = length > MAX_MESSAGE;

  return (
    <main className="page ai-agent">
      <div className="page-head">
        <Typography.Title tag="h1" view="medium">ИИ-ассистент</Typography.Title>
        <p>
          Соберёт заявку вместо агента-посредника: прочитает выписку, найдёт, чего не хватает, и подготовит досье для банка. Решение принимает банк,
          отправляете вы — я ничего не делаю без вас.
        </p>
      </div>

      {promo && (
        <section className="ai-agent-promo" aria-label="Условия ИИ-ассистента">
          <div>
            <span className="ai-agent-promo-label">Агент-посредник</span>
            <b>Банк платит ему {percent(promo.rate)}</b>
            <small>от выданной суммы</small>
          </div>
          <span className="ai-agent-promo-arrow" aria-hidden="true">→</span>
          <div className="on">
            <span className="ai-agent-promo-label">ИИ-ассистент банка</span>
            <b>{percent(promo.rate)} возвращаем вам</b>
            <small>после выдачи, до {formatRub(promo.maxAmount)} на заявку</small>
          </div>
        </section>
      )}

      <div className="ai-agent-grid">
        <section className="card ai-agent-chat" aria-label="Разговор с ИИ-ассистентом">
          <div className="ai-agent-log" ref={listRef} role="log" aria-live="polite" aria-relevant="additions">
            {messages.length === 0 && (
              <div className="ai-agent-hello">
                <Mascot pose="think" height={120} />
                <p>
                  Расскажите, сколько и на что нужно. Если счёт компании в другом банке — приложите выписку (1С .txt или CSV): я прочитаю обороты и
                  посчитаю, какую долю поступлений займёт платёж.
                </p>
                <div className="suggestions">
                  {SUGGESTIONS.map((s) => <button key={s} type="button" onClick={() => void say(s)}>{s}</button>)}
                  {import.meta.env.VITE_DEMO === 'true' && (
                    <button type="button" onClick={() => void demoStatement()}>Приложить демо-выписку из другого банка</button>
                  )}
                </div>
              </div>
            )}
            {messages.map((m, i) => (
              <div key={i} className={`turn from-${m.role}`}>
                {m.role === 'assistant' && <MascotFace size={32} />}
                <div className={`bubble from-${m.role}`}>
                  {m.steps && m.steps.length > 0 && (
                    <div className="steps">{m.steps.map((s) => <span key={s}>✓ {s}</span>)}</div>
                  )}
                  {m.file && <span className="ai-agent-file">📎 {m.file}</span>}
                  {m.content && <p>{m.content}</p>}
                  {m.source && <small>{m.source}</small>}
                </div>
              </div>
            ))}
            {/* Досье в банке: ассистент возвращается в разговор с ответом банка */}
            {sent && <Relay app={draft!} />}
            {busy && (
              <div className="bubble from-assistant typing">
                <Mascot pose="think" height={72} className="typing-cat" />
                <StepProgress quiet cat={false} title="Ход работы" steps={['Читаю сообщение', 'Проверяю досье', 'Считаю условия']} active={step} />
              </div>
            )}
          </div>

          {sent ? (
            <div className="ai-agent-sent">
              <p>Досье передано в банк — заявка {draft!.number}. Ответ банка я принесу сюда и в «Заявки через ИИ-ассистента».</p>
              <button type="button" className="btn-soft" onClick={startOver}>Собрать новое досье</button>
            </div>
          ) : (
            <form className="ai-agent-input" onSubmit={(e) => { e.preventDefault(); void say(input); }}>
              <input ref={fileRef} type="file" hidden accept=".txt,.csv,.pdf,.jpg,.jpeg,.png" onChange={(e) => { setFile(e.target.files?.[0]); e.target.value = ''; }} />
              <button type="button" className="icon-btn" onClick={() => fileRef.current?.click()} aria-label="Приложить файл" title="Приложить выписку или документ">📎</button>
              {file && (
                <span className="ai-agent-chip">
                  {file.name}
                  <button type="button" aria-label="Убрать файл" onClick={() => setFile(undefined)}>×</button>
                </span>
              )}
              <input value={input} onChange={(e) => setInput(e.target.value)} placeholder={file ? 'Можно добавить комментарий…' : 'Например: нужно 1,5 млн на ремонт цеха на 18 месяцев'}
                aria-label="Сообщение ИИ-ассистенту" aria-invalid={tooLong} aria-describedby="ai-agent-count" />
              {length > MAX_MESSAGE * 0.8 && (
                <span id="ai-agent-count" className={`ai-agent-count${tooLong ? ' over' : ''}`} aria-live="polite">{length}/{MAX_MESSAGE}</span>
              )}
              <button type="submit" disabled={busy || tooLong || (!input.trim() && !file)} aria-label="Отправить"><SendIcon size={18} /></button>
            </form>
          )}
          {tooLong && !sent && (
            <p role="alert" className="small ai-agent-limit">Сообщение — до {MAX_MESSAGE} символов, сейчас {length}. Сократите его или напишите в несколько сообщений.</p>
          )}
          {error && <p role="alert" className="small">{error}</p>}
        </section>

        <aside className="card ai-agent-dossier" aria-label="Досье">
          <div className="row between">
            <h2>Досье</h2>
            {dossier.length > 0 && (
              <span className={`ai-agent-badge ${missing ? 'warn' : 'ok'}`}>{missing ? `не хватает: ${missing}` : 'полное'}</span>
            )}
          </div>
          <dl className="ai-agent-fields">
            {dossier.map((f) => <Field key={f.key} f={f} />)}
          </dl>
          {cashback != null && cashback > 0 && (
            <p className="ai-agent-cashback">
              Возврат после выдачи: <b>{formatRub(cashback)}</b>
              <small>{percent(draft?.cashbackRate ?? reply?.cashback?.rate ?? 0)} суммы — то, что банк заплатил бы агенту</small>
            </p>
          )}
          {reply?.questions && reply.questions.length > 0 && !sent && (
            <ul className="ai-agent-questions" aria-label="Чего не хватает">
              {reply.questions.map((q) => <li key={q}>{q}</li>)}
            </ul>
          )}
        </aside>
      </div>

      {/* Досье полное — то же подтверждение, что у своего черновика: проверки, согласия, «Отправить в банк» */}
      {reply?.ready && draft && draft.status === 'DRAFT' && <OwnDraftPanel app={draft} />}

      <AiApplications apps={aiApps} overview={overview} />
    </main>
  );
}

/** Что ассистент говорит клиенту о заявке после отправки: ход рассмотрения, вопрос или решение банка и следующий шаг */
function relayOf(a: LoanApplication, accrued = 0): { text: string; action?: string } | null {
  const offer = a.decision?.offer;
  const terms = offer
    ? `${formatRub(offer.amount)} на ${offer.termMonths} мес. под ${percent(offer.rate)} годовых${offer.monthlyPayment ? `, платёж ${formatRub(offer.monthlyPayment)} в месяц` : ''}`
    : '';
  const cashback = a.cashbackExpected ? ` После выдачи верну вам ${formatRub(a.cashbackExpected)}.` : '';
  switch (a.status) {
    case 'SUBMITTED': case 'VALIDATION': case 'ENRICHMENT': case 'SCORING':
      return { text: 'Передал досье в банк. Банк проверяет данные и считает условия — как только будет ответ, напишу здесь.' };
    case 'MANUAL_REVIEW':
      return { text: 'Заявку смотрит кредитный специалист банка. Ответ принесу сюда.' };
    case 'NEED_INFO':
      return a.infoRequest ? { text: `Банк спрашивает: «${a.infoRequest.what}».`, action: 'Ответить и приложить документ' } : null;
    case 'APPROVED':
      return { text: `Банк одобрил заявку${terms ? `: ${terms}` : ''}.${cashback} Осталось принять условия.`, action: 'Посмотреть и принять условия' };
    case 'COUNTER_OFFER':
      return { text: `Банк предлагает другие условия${terms ? `: ${terms}` : ''}. Решать вам.`, action: 'Сравнить и решить' };
    case 'OFFER_ACCEPTED': case 'SIGNING':
      return { text: 'Условия приняты — осталось подписать договор.', action: 'Перейти к подписанию' };
    case 'DISBURSED':
      return { text: `Деньги на счёте.${accrued > 0 ? ` Возврат ${formatRub(accrued)} начислен.` : ''}` };
    case 'REJECTED':
      return { text: 'Банк отказал по этой заявке. Причины и что можно сделать — в заявке.', action: 'Посмотреть причины' };
    default:
      return null;
  }
}

function Relay({ app, accrued, size = 32 }: { app: LoanApplication; accrued?: number; size?: number }) {
  const relay = relayOf(app, accrued);
  if (!relay) return null;
  const at = app.status === 'NEED_INFO' && app.infoRequest ? app.infoRequest.at : app.updatedAt;
  return (
    <div className="turn from-assistant ai-agent-relay">
      <MascotFace size={size} />
      <div className="bubble from-assistant">
        <p>
          {relay.text}
          {relay.action && <> <Link to={`/app/applications/${app.id}`}>{relay.action} →</Link></>}
        </p>
        <small>{app.number} · {formatDate(new Date(at).toISOString())}</small>
      </div>
    </div>
  );
}

function Field({ f }: { f: DossierField }) {
  return (
    <div className={f.missing ? 'missing' : ''}>
      <dt>{f.label}</dt>
      <dd>
        {f.value ?? <span className="ai-agent-need">нужно</span>}
        {f.source && <small>{f.source}</small>}
      </dd>
    </div>
  );
}

/** Заявки, поданные через ИИ-ассистента: статус, ответ банка (ассистент передаёт его клиенту) и возврат */
function AiApplications({ apps, overview }: { apps: LoanApplication[]; overview?: AiAgentOverview }) {
  if (apps.length === 0 && !overview?.cashbacks.length) return null;
  const accrued = (id: string) => (overview?.cashbacks ?? []).filter((c) => c.applicationId === id).reduce((s, c) => s + c.amount, 0);
  return (
    <section className="card ai-agent-apps" aria-label="Заявки через ИИ-ассистента">
      <div className="row between">
        <h2>Заявки через ИИ-ассистента</h2>
        {(overview?.cashbackTotal ?? 0) > 0 && <span className="ai-agent-badge ok">возвращено {formatRub(overview!.cashbackTotal)}</span>}
      </div>
      <ul>
        {apps.map((a) => (
          <li key={a.id}>
            <div className="row between">
              <Link to={`/app/applications/${a.id}`}><b>{a.number}</b> · {formatRub(a.amount)} на {a.termMonths} мес.</Link>
              <span className="small">{STATUS_LABEL[a.status]}</span>
            </div>
            <Relay app={a} accrued={accrued(a.id)} size={28} />
            {a.cashbackExpected != null && (
              <p className="small muted">
                {accrued(a.id) > 0 ? `Возврат начислен: ${formatRub(accrued(a.id))}` : `Возврат после выдачи: ${formatRub(a.cashbackExpected)}`}
              </p>
            )}
          </li>
        ))}
      </ul>
    </section>
  );
}
