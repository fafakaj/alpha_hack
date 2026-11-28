import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { allProducts, useProducts } from '../../shared/domain/products';
import { formatRub } from '../../shared/domain/money';
import { CloseIcon, SendIcon } from '../../shared/ui/Icons';
import { Mascot, MascotFace } from '../../shared/ui/Mascot';
import { StepProgress, useTickingStep } from '../../shared/ui/Loading';
import { appUrl, call, clientName, type Application } from './api';
import { answer, preparable, type ChatAction } from './chatAnswers';
import type { Portfolio } from './main';

interface Proposal {
  id: string;
  product: string;
  amount: number;
  termMonths: number;
  purpose: string;
  explanation: string;
  modelVersion?: string;
}
interface Message {
  role: 'user' | 'assistant';
  content: string;
  steps?: string[];
  actions?: ChatAction[];
  /** Предложение ИИ-сервиса агента: подтвердить — создать черновик, отклонить — забыть */
  proposal?: { inn: string; item: Proposal; done?: 'confirmed' | 'rejected' };
  source?: string;
}

/**
 * Чат с Альфакотом в кабинете агента — та же панель, что у клиента (классы .assistant*).
 * Открывается кнопкой в меню («Альфакот на связи») и круглой кнопкой справа внизу.
 * Сам ничего не отправляет: черновик создаётся только по кнопке агента, клиенту его отправляет агент.
 */
export function AgentChat({ data, open, setOpen, refresh }: { data: Portfolio; open: boolean; setOpen(open: boolean): void; refresh(): void }) {
  const navigate = useNavigate();
  // Каталог продуктов — чтобы в ответе было «Экспресс-кредит», а не код продукта
  useProducts();
  const [messages, setMessages] = useState<Message[]>([]);
  const [input, setInput] = useState('');
  const [busy, setBusy] = useState(false);
  const listRef = useRef<HTMLDivElement>(null);
  const panelRef = useRef<HTMLElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const opener = useRef<HTMLElement | null>(null);
  const aiStep = useTickingStep(3, 1500, busy);
  const firstNumber = [...data.tasks.map((t) => t.application), ...data.applications][0]?.number;
  const ready = preparable(data.clients);
  const suggestions = [
    'С чего начать сегодня?',
    firstNumber && `Где заявка ${firstNumber}?`,
    ready.length > 0 && `Подбери условия: ${clientName(data.clients, ready[0].companyInn)}, нужно 2 млн на оборудование на 24 месяца`,
    'Сколько мне начислено?',
  ].filter((s): s is string => !!s);

  // Закрытая панель не ловит Tab: inert. Открыли — фокус в поле, закрыли — туда, откуда открывали
  useEffect(() => {
    panelRef.current?.toggleAttribute('inert', !open);
    if (open) {
      opener.current = document.activeElement as HTMLElement | null;
      inputRef.current?.focus();
    } else if (opener.current) {
      opener.current.focus();
      opener.current = null;
    }
  }, [open]);
  useEffect(() => {
    listRef.current?.scrollTo({ top: listRef.current.scrollHeight, behavior: 'smooth' });
  }, [messages, busy]);

  const say = (m: Message) => setMessages((list) => [...list, m]);

  async function ask(question: string, inn?: string) {
    const text = question.trim();
    if (!text || busy) return;
    say({ role: 'user', content: text });
    setInput('');
    const reply = answer(text, data, inn);
    if (!reply.propose) {
      say({ role: 'assistant', content: reply.text, steps: reply.steps, actions: reply.actions, source: 'По данным кабинета' });
      return;
    }
    const target = reply.propose;
    setBusy(true);
    try {
      const item = await call<Proposal>(`/clients/${encodeURIComponent(target.inn)}/proposals`, 'POST', { text: target.text });
      const product = allProducts().find((p) => p.id.toUpperCase() === item.product)?.name ?? item.product;
      say({
        role: 'assistant',
        content: `Для клиента ${clientName(data.clients, target.inn)} подойдёт ${product}: ${formatRub(item.amount)} на ${item.termMonths} мес., цель — ${item.purpose.toLowerCase()}. ${item.explanation}`,
        steps: ['Разобрал запрос', 'Рассчитал условия по правилам банка'],
        proposal: { inn: target.inn, item },
        source: !item.modelVersion || item.modelVersion === 'rules' ? 'Подбор по правилам банка' : `Запрос разобрала модель ${item.modelVersion}, условия рассчитал банк`,
      });
    } catch (e) {
      say({ role: 'assistant', content: `Не получилось подобрать условия: ${(e as Error).message}` });
    } finally {
      setBusy(false);
    }
  }

  async function decide(index: number, how: 'confirm' | 'reject') {
    const m = messages[index];
    if (!m.proposal || busy) return;
    const path = `/clients/${encodeURIComponent(m.proposal.inn)}/proposals/${encodeURIComponent(m.proposal.item.id)}/${how}`;
    setBusy(true);
    try {
      if (how === 'confirm') {
        const draft = await call<Application>(path, 'POST');
        refresh();
        setMessages((list) => list.map((x, i) => (i === index && x.proposal ? { ...x, proposal: { ...x.proposal, done: 'confirmed' } } : x)));
        setOpen(false);
        navigate(appUrl(draft));
      } else {
        await call(path, 'POST');
        setMessages((list) => list.map((x, i) => (i === index && x.proposal ? { ...x, proposal: { ...x.proposal, done: 'rejected' } } : x)));
        say({ role: 'assistant', content: 'Отклонил. Опишите задачу клиента иначе — подберу другие условия.' });
      }
    } catch (e) {
      say({ role: 'assistant', content: `Не получилось: ${(e as Error).message}` });
    } finally {
      setBusy(false);
    }
  }

  function act(a: ChatAction) {
    if (a.ask) {
      void ask(a.ask.text, a.ask.inn);
      return;
    }
    if (a.to) {
      setOpen(false);
      navigate(a.to);
    }
  }

  return (
    <>
      <button className={`assistant-fab ${open ? 'hidden' : ''}`} onClick={() => setOpen(true)} aria-label="Спросить Альфакота, ассистента агента" aria-expanded={open} tabIndex={open ? -1 : 0}>
        <MascotFace size={36} />
        <span>Спросить Альфакота</span>
      </button>
      <aside id="agent-chat" ref={panelRef} className={`assistant ${open ? 'open' : ''}`} aria-label="Альфакот, ассистент агента" onKeyDown={(e) => e.key === 'Escape' && setOpen(false)}>
        <header>
          <div className="assistant-who">
            <MascotFace size={44} />
            <div>
              <b>Альфакот</b>
              <span className="ai-mode">Ассистент агента · по данным кабинета</span>
            </div>
          </div>
          <button className="icon-btn" onClick={() => setOpen(false)} aria-label="Закрыть">
            <CloseIcon size={20} />
          </button>
        </header>
        <div className="assistant-body" ref={listRef} role="log" aria-live="polite" aria-relevant="additions" aria-label="Диалог с Альфакотом">
          {messages.length === 0 && (
            <div className="assistant-hello">
              {open && <Mascot pose="hello" height={130} className="assistant-cat" />}
              <p>
                Я Альфакот. Подскажу, какие заявки ждут вас, найду заявку по номеру и подберу условия клиенту по его задаче. Черновик создаю только по
                вашей кнопке, клиенту его отправляете вы.
              </p>
              <div className="suggestions">
                {suggestions.map((s) => (
                  <button key={s} onClick={() => void ask(s)}>
                    {s}
                  </button>
                ))}
              </div>
            </div>
          )}
          {messages.map((m, i) => (
            <div key={i} className={`turn from-${m.role}`}>
              {m.role === 'assistant' && <MascotFace size={32} />}
              <div className={`bubble from-${m.role}`}>
                {m.steps && m.steps.length > 0 && (
                  <div className="steps">
                    {m.steps.map((s) => (
                      <span key={s}>✓ {s}</span>
                    ))}
                  </div>
                )}
                <p>{m.content}</p>
                {m.source && <small>{m.source}</small>}
                {m.actions && m.actions.length > 0 && (
                  <div className="bubble-actions">
                    {m.actions.map((a) => (
                      <button key={a.label} disabled={busy} onClick={() => act(a)}>
                        {a.label} →
                      </button>
                    ))}
                  </div>
                )}
                {m.proposal && !m.proposal.done && (
                  <div className="bubble-actions">
                    <button disabled={busy} onClick={() => void decide(i, 'confirm')}>
                      Создать черновик →
                    </button>
                    <button disabled={busy} onClick={() => void decide(i, 'reject')}>
                      Не подходит
                    </button>
                  </div>
                )}
                {m.proposal?.done && <small>{m.proposal.done === 'confirmed' ? 'Черновик создан' : 'Предложение отклонено'}</small>}
              </div>
            </div>
          ))}
          {busy && (
            <div className="bubble from-assistant typing">
              <Mascot pose="wait" height={84} className="typing-cat" />
              <span />
              <span />
              <span />
              <em>Подбираю условия…</em>
              <StepProgress quiet cat={false} title="Ход ответа" steps={['Вопрос принят', 'Разбираю задачу клиента', 'Считаю условия']} active={aiStep} />
            </div>
          )}
        </div>
        <form
          className="assistant-input"
          onSubmit={(e) => {
            e.preventDefault();
            void ask(input);
          }}
        >
          <input ref={inputRef} value={input} onChange={(e) => setInput(e.target.value)} placeholder="Спросите о заявках и клиентах…" aria-label="Вопрос Альфакоту" maxLength={500} />
          <button type="submit" disabled={busy || !input.trim()} aria-label="Отправить">
            <SendIcon size={18} />
          </button>
        </form>
      </aside>
    </>
  );
}
