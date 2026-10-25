import { AlfaBankLogoMIcon } from '@alfalab/icons-logotype/AlfaBankLogoMIcon';
import { useEffect, useRef, useState } from 'react';
import { gapText, limitText, useStory, type Story } from '../domain/story';
import '../intro.css';

// Сцены вступления: логотип → баланс уходит в минус → овердрафт закрывает разрыв → заголовок и кнопка.
// Цифры — кофейни из API, как в её кабинете: остаток сегодня → худший минус → минус, закрытый лимитом
function balanceKeys(s: Story): Array<[number, number]> {
  return [
    [1900, s.balanceToday],
    [3300, -s.gap],
    [4300, -s.gap],
    [5000, s.limit - s.gap],
  ];
}

function balanceAt(t: number, keys: Array<[number, number]>): number {
  if (t <= keys[0][0]) return keys[0][1];
  for (let i = 1; i < keys.length; i++) {
    const [t1, v1] = keys[i];
    const [t0, v0] = keys[i - 1];
    if (t <= t1) {
      const k = (t - t0) / (t1 - t0);
      const ease = k < 0.5 ? 2 * k * k : 1 - Math.pow(-2 * k + 2, 2) / 2;
      return v0 + (v1 - v0) * ease;
    }
  }
  return keys[keys.length - 1][1];
}

const rub = (v: number) => `${v < 0 ? '−' : ''}${Math.abs(Math.round(v / 1000) * 1000).toLocaleString('ru-RU')} ₽`;

/** Полноэкранное вступление в духе промо-ролика. Кнопка «Перейти» открывает лендинг */
export function Intro({ onDone }: { onDone: () => void }) {
  const reduced = typeof window !== 'undefined' && window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
  const story = useStory();
  const storyRef = useRef(story);
  storyRef.current = story;
  // null — анимация закончилась: показываем итог по актуальным цифрам
  const [balance, setBalance] = useState<number | null>(reduced ? null : story.balanceToday);
  const [leaving, setLeaving] = useState(false);

  useEffect(() => {
    if (reduced) return;
    const start = performance.now();
    let frame = 0;
    const tick = (now: number) => {
      const t = now - start;
      setBalance(balanceAt(t, balanceKeys(storyRef.current)));
      if (t < 5100) frame = requestAnimationFrame(tick);
    };
    frame = requestAnimationFrame(tick);
    // rAF засыпает в фоновой вкладке — финальное значение гарантируем таймером
    const done = window.setTimeout(() => setBalance(null), 5300);
    return () => {
      cancelAnimationFrame(frame);
      window.clearTimeout(done);
    };
  }, [reduced]);

  // Пока идёт вступление, страница под ним не прокручивается
  useEffect(() => {
    const prev = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => {
      document.body.style.overflow = prev;
    };
  }, []);

  const shown = balance ?? story.limit - story.gap;

  const leave = () => {
    if (leaving) return;
    setLeaving(true);
    window.setTimeout(onDone, reduced ? 0 : 900);
  };

  // Модальное окно: фокус сразу на «Пропустить», Tab не уходит на страницу под вступлением, Escape закрывает
  const rootRef = useRef<HTMLDivElement>(null);
  const skipRef = useRef<HTMLButtonElement>(null);
  useEffect(() => skipRef.current?.focus(), []);
  const onKeyDown = (e: React.KeyboardEvent) => {
    if (e.key === 'Escape') {
      e.preventDefault();
      leave();
      return;
    }
    if (e.key !== 'Tab') return;
    const buttons = [...(rootRef.current?.querySelectorAll('button') ?? [])];
    if (buttons.length === 0) return;
    const first = buttons[0];
    const last = buttons[buttons.length - 1];
    if (e.shiftKey && document.activeElement === first) {
      e.preventDefault();
      last.focus();
    } else if (!e.shiftKey && document.activeElement === last) {
      e.preventDefault();
      first.focus();
    }
  };

  return (
    <div
      ref={rootRef}
      className={`intro ${leaving ? 'leaving' : ''} ${reduced ? 'static' : ''}`}
      role="dialog"
      aria-modal="true"
      aria-label="Альфа Вовремя — вступление"
      onKeyDown={onKeyDown}
    >
      <div className="intro-glow" aria-hidden="true" />
      <div className="intro-grid" aria-hidden="true" />

      <button ref={skipRef} className="intro-skip" onClick={leave}>
        Пропустить
      </button>

      <div className="intro-logo" aria-hidden="true">
        <AlfaBankLogoMIcon width={96} height={96} />
        <span>Альфа Вовремя</span>
      </div>

      <div className="intro-chart" aria-hidden="true">
        <div className="intro-balance">
          <span>Остаток на счёте</span>
          <b className={shown < 0 ? 'neg' : ''}>{rub(shown)}</b>
        </div>
        <svg viewBox="0 0 1200 420">
          <defs>
            <linearGradient id="introBelow" x1="0" x2="0" y1="0" y2="1">
              <stop offset="0" stopColor="#ef3124" stopOpacity="0.55" />
              <stop offset="1" stopColor="#ef3124" stopOpacity="0" />
            </linearGradient>
            <linearGradient id="introLine" x1="0" x2="1" y1="0" y2="0">
              <stop offset="0" stopColor="#ffffff" stopOpacity="0.35" />
              <stop offset="0.5" stopColor="#ffffff" />
              <stop offset="1" stopColor="#ffffff" />
            </linearGradient>
          </defs>
          <line className="i-zero" x1="0" x2="1200" y1="250" y2="250" />
          <path className="i-below" d="M640 250 L690 318 L740 352 L800 336 L850 290 L878 250 Z" fill="url(#introBelow)" />
          <path
            className="i-line"
            d="M0 150 L80 128 L160 168 L240 112 L320 140 L400 96 L480 150 L560 190 L640 250 L690 318 L740 352 L800 336 L850 290 L920 220 L1000 190 L1080 150 L1200 120"
            stroke="url(#introLine)"
          />
          <path className="i-bridge" d="M560 190 Q690 214 740 206 T920 196" />
          <circle className="i-dot" cx="740" cy="352" r="9" />
        </svg>
        <div className="intro-tag gap">
          <i />
          {gapText(story)}
        </div>
        <div className="intro-tag fix">
          <i />
          {limitText(story)} — разрыв закрыт
        </div>
      </div>

      <div className="intro-final">
        <h1>
          <span style={{ animationDelay: '5.2s' }}>Кредит,</span> <span style={{ animationDelay: '5.35s' }}>который</span>{' '}
          <span style={{ animationDelay: '5.5s' }}>приходит</span> <em style={{ animationDelay: '5.7s' }}>вовремя</em>
        </h1>
        <p>Банк видит кассовый разрыв раньше вас и предлагает решение заранее</p>
        <button className="intro-go" onClick={leave}>
          Перейти
          <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
            <path d="M5 12h14M13 6l6 6-6 6" />
          </svg>
        </button>
      </div>
    </div>
  );
}
