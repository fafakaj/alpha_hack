import { AlfaBankLogoMIcon } from '@alfalab/icons-logotype/AlfaBankLogoMIcon';
import { useEffect, useState } from 'react';
import '../intro.css';

// Сцены вступления: логотип → баланс уходит в минус → овердрафт закрывает разрыв → заголовок и кнопка
const BALANCE_KEYS: Array<[number, number]> = [
  [1900, 520_000],
  [3300, -373_000],
  [4300, -373_000],
  [5000, 77_000],
];

function balanceAt(t: number): number {
  if (t <= BALANCE_KEYS[0][0]) return BALANCE_KEYS[0][1];
  for (let i = 1; i < BALANCE_KEYS.length; i++) {
    const [t1, v1] = BALANCE_KEYS[i];
    const [t0, v0] = BALANCE_KEYS[i - 1];
    if (t <= t1) {
      const k = (t - t0) / (t1 - t0);
      const ease = k < 0.5 ? 2 * k * k : 1 - Math.pow(-2 * k + 2, 2) / 2;
      return v0 + (v1 - v0) * ease;
    }
  }
  return BALANCE_KEYS[BALANCE_KEYS.length - 1][1];
}

const rub = (v: number) => `${v < 0 ? '−' : ''}${Math.abs(Math.round(v / 1000) * 1000).toLocaleString('ru-RU')} ₽`;

/** Полноэкранное вступление в духе промо-ролика. Кнопка «Перейти» открывает лендинг */
export function Intro({ onDone }: { onDone: () => void }) {
  const reduced = typeof window !== 'undefined' && window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
  const [balance, setBalance] = useState(reduced ? 77_000 : 520_000);
  const [leaving, setLeaving] = useState(false);

  useEffect(() => {
    if (reduced) return;
    const start = performance.now();
    let frame = 0;
    const tick = (now: number) => {
      const t = now - start;
      setBalance(balanceAt(t));
      if (t < 5100) frame = requestAnimationFrame(tick);
    };
    frame = requestAnimationFrame(tick);
    // rAF засыпает в фоновой вкладке — финальное значение гарантируем таймером
    const done = window.setTimeout(() => setBalance(77_000), 5300);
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

  const leave = () => {
    if (leaving) return;
    setLeaving(true);
    window.setTimeout(onDone, reduced ? 0 : 900);
  };

  return (
    <div className={`intro ${leaving ? 'leaving' : ''} ${reduced ? 'static' : ''}`} role="dialog" aria-label="Альфа Вовремя — вступление">
      <div className="intro-glow" aria-hidden="true" />
      <div className="intro-grid" aria-hidden="true" />

      <button className="intro-skip" onClick={leave}>
        Пропустить
      </button>

      <div className="intro-logo" aria-hidden="true">
        <AlfaBankLogoMIcon width={96} height={96} />
        <span>Альфа Вовремя</span>
      </div>

      <div className="intro-chart" aria-hidden="true">
        <div className="intro-balance">
          <span>Остаток на счёте</span>
          <b className={balance < 0 ? 'neg' : ''}>{rub(balance)}</b>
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
          Через 16 дней не хватит 373 тыс. ₽ на зарплату
        </div>
        <div className="intro-tag fix">
          <i />
          Овердрафт на 450 тыс. ₽ уже рассчитан — разрыв закрыт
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
