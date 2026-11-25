import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { api, type AssistantAction, type AssistantReply } from '../api/client';
import { usePersona } from '../state/usePersona';
import { useStore } from '../state/store';
import { CloseIcon, SendIcon } from './Icons';
import { Mascot, MascotFace } from './Mascot';

interface Message {
  role: 'user' | 'assistant';
  content: string;
  reply?: AssistantReply;
}

const SUGGESTIONS = ['Хватит ли денег на зарплату в ближайший месяц?', 'Сколько дадут на 2 млн на оборудование?', 'Где моя заявка?'];
/** Подсказка про отказ — только тому, кому отказали */
const WHY_REJECTED = 'Почему мне отказали?';

/** Плавающий ИИ-ассистент кабинета — Альфакот, отвечает от первого лица. Предлагает действия кнопками — сам ничего не отправляет */
export function AssistantPanel() {
  const { persona } = usePersona();
  const { aiModel, applications } = useStore();
  const rejected = applications.some((a) => a.personaId === persona.id && a.status === 'REJECTED');
  const suggestions = rejected ? [...SUGGESTIONS, WHY_REJECTED] : SUGGESTIONS;
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const [messages, setMessages] = useState<Message[]>([]);
  const [input, setInput] = useState('');
  const [busy, setBusy] = useState(false);
  const listRef = useRef<HTMLDivElement>(null);
  const panelRef = useRef<HTMLElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const fabRef = useRef<HTMLButtonElement>(null);
  const wasOpen = useRef(false);

  // Новая компания — новый разговор
  useEffect(() => setMessages([]), [persona.id]);
  // Закрытая панель не ловит Tab и не читается скринридером: inert (React 18 не знает этот атрибут — ставим вручную).
  // Открыли — фокус в поле вопроса, закрыли — обратно на кнопку ассистента
  useEffect(() => {
    panelRef.current?.toggleAttribute('inert', !open);
    if (open) inputRef.current?.focus();
    else if (wasOpen.current) fabRef.current?.focus();
    wasOpen.current = open;
  }, [open]);
  useEffect(() => {
    listRef.current?.scrollTo({ top: listRef.current.scrollHeight, behavior: 'smooth' });
  }, [messages, busy]);

  const ask = async (text: string) => {
    const question = text.trim();
    if (!question || busy) return;
    const history = messages.slice(-8).map((m) => ({ role: m.role, content: m.content }));
    setMessages((m) => [...m, { role: 'user', content: question }]);
    setInput('');
    setBusy(true);
    try {
      const reply = await api.ask(persona.company.inn, question, history);
      setMessages((m) => [...m, { role: 'assistant', content: reply.text, reply }]);
    } catch (e) {
      setMessages((m) => [...m, { role: 'assistant', content: `Не получилось ответить: ${(e as Error).message}` }]);
    } finally {
      setBusy(false);
    }
  };

  const act = (a: AssistantAction) => {
    const p = new URLSearchParams(a.params);
    if (a.kind === 'apply') navigate(`/app/apply/${a.params.product}?${p}`);
    else if (a.kind === 'simulator') navigate(`/app/simulator?${p}`);
    else if (a.kind === 'offers') navigate('/app/offers');
    else if (a.kind === 'application') navigate(`/app/applications/${a.params.id}`);
    setOpen(false);
  };

  return (
    <>
      <button ref={fabRef} className={`assistant-fab ${open ? 'hidden' : ''}`} onClick={() => setOpen(true)} aria-label="Спросить Альфакота, ИИ-ассистента" aria-expanded={open} tabIndex={open ? -1 : 0}>
        <MascotFace size={36} />
        <span>Спросить Альфакота</span>
      </button>
      <aside ref={panelRef} className={`assistant ${open ? 'open' : ''}`} aria-label="Альфакот, ИИ-ассистент" onKeyDown={(e) => e.key === 'Escape' && setOpen(false)}>
        <header>
          <div className="assistant-who">
            <MascotFace size={44} />
            <div>
              <b>Альфакот</b>
              <span className={`ai-mode ${aiModel ? 'llm' : ''}`}>ИИ-ассистент · {aiModel ? `${aiModel}, локально` : 'режим правил'}</span>
            </div>
          </div>
          <button className="icon-btn" onClick={() => setOpen(false)} aria-label="Закрыть">
            <CloseIcon size={20} />
          </button>
        </header>
        {/* role=log: новые сообщения скринридер читает сам, не забирая фокус из поля вопроса */}
        <div className="assistant-body" ref={listRef} role="log" aria-live="polite" aria-relevant="additions" aria-label="Диалог с Альфакотом">
          {messages.length === 0 && (
            <div className="assistant-hello">
              {/* Анимация грузится, только когда панель открыли */}
              {open && <Mascot pose="hello" height={130} className="assistant-cat" />}
              <p>
                Я Альфакот. Помогу разобраться с деньгами бизнеса: проверю прогноз по счёту, посчитаю условия кредита и объясню решение банка. Ничего не
                отправляю без вас.
              </p>
              <div className="suggestions">
                {suggestions.map((s) => (
                  <button key={s} onClick={() => ask(s)}>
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
                {m.reply && m.reply.steps.length > 0 && (
                  <div className="steps">
                    {m.reply.steps.map((s, k) => (
                      <span key={k}>✓ {s.label}</span>
                    ))}
                  </div>
                )}
                <p>{m.content}</p>
                {m.reply && m.reply.actions.length > 0 && (
                  <div className="bubble-actions">
                    {m.reply.actions.map((a) => (
                      <button key={a.label} onClick={() => act(a)}>
                        {a.label} →
                      </button>
                    ))}
                  </div>
                )}
              </div>
            </div>
          ))}
          {busy && (
            <div className="bubble from-assistant typing">
              <Mascot pose="wait" height={84} className="typing-cat" />
              <span />
              <span />
              <span />
              <em>{aiModel ? 'Думаю — это может занять до 30 секунд' : 'Смотрю данные…'}</em>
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
          <input ref={inputRef} value={input} onChange={(e) => setInput(e.target.value)} placeholder="Спросите о деньгах бизнеса…" aria-label="Вопрос Альфакоту" maxLength={1000} />
          <button type="submit" disabled={busy || !input.trim()} aria-label="Отправить">
            <SendIcon size={18} />
          </button>
        </form>
      </aside>
    </>
  );
}
