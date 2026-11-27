import { useEffect, useState } from 'react';
import '../../mascot.css';
import '../../loading.css';

const PHRASES = ['Считаю лапками…', 'Сверяю остатки…', 'Почти вовремя…'];
/** Короткая загрузка не мигает котом: показываем его, только если ждём дольше */
const DELAY_MS = 250;

/**
 * Экран загрузки с маскотом — Альфакотом. Остальные позы — в Mascot.tsx.
 * title — что происходит на самом деле, его читает скринридер; реплики под ним чисто визуальные.
 * Кот — зацикленный WebP с прозрачностью (public/mascot); при prefers-reduced-motion — неподвижный кадр.
 */
export function MascotLoader({ title }: { title: string }) {
  const [shown, setShown] = useState(false);
  const [phrase, setPhrase] = useState(0);
  useEffect(() => {
    const show = window.setTimeout(() => setShown(true), DELAY_MS);
    const next = window.setInterval(() => setPhrase((i) => i + 1), 2200);
    return () => {
      window.clearTimeout(show);
      window.clearInterval(next);
    };
  }, []);
  return (
    <div className={`mascot-loader ${shown ? 'shown' : ''}`} role="status">
      <span className="ml-stage" aria-hidden="true">
        <span className="ml-ring" />
        <picture className="mascot">
          <source media="(prefers-reduced-motion: reduce)" srcSet="/mascot/alfakot.webp" />
          <img src="/mascot/alfakot-wave.webp" alt="" width={152} height={200} draggable={false} />
        </picture>
        <span className="ml-shadow" />
      </span>
      <span className="ml-text">
        <b>{title}</b>
        <span className="ml-phrase" key={phrase} aria-hidden="true">
          {PHRASES[phrase % PHRASES.length]}
        </span>
        <span className="pbar indeterminate" aria-hidden="true">
          <span className="pbar-fill" />
        </span>
      </span>
    </div>
  );
}
